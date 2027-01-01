#!/bin/sh
# Generates the listen configuration of the MML reverse proxy and writes the global error log to a file instead of the console.
# PROXY_TLS=true terminates TLS with the certificate CERT_NAME.
# PROXY_TLS=false listens on http behind an external proxy, which terminates TLS. The client ip is taken from
# X-Forwarded-For of the proxies in TRUSTED_PROXY (space separated ips or CIDRs, default private networks).
# PROXY_TLS=both does both at the same time: TLS on INTERN_SSL_PORT and http for an external proxy on INTERN_HTTP_PORT.
# ACME_DOMAIN requests and renews the certificate of this domain automatically, e.g. at Let's Encrypt, instead of using CERT_NAME.
# The authority checks the domain on its public port 80, which has to reach INTERN_HTTP_PORT.
# LIVESTREAM_TCP_PORT shares INTERN_SSL_PORT with the ICE TCP listener of the media server (PROXY_TLS=true only): TLS connections
# reach the https server, all others the media server. The client address reaches the https server with the PROXY protocol.
set -eu

target=/etc/nginx/conf.d/mml-listen.inc
stream_target=/etc/nginx/mml-stream.conf
acme_target=/etc/nginx/conf.d/mml-acme.conf
acme_state=/var/lib/mml-acme
port="${INTERN_SSL_PORT:-5050}"
http_port="${INTERN_HTTP_PORT:-5080}"
tls_port=5443
media_port=5444

fail() {
  echo "$0: $1" >&2
  exit 1
}

# Failed requests of certificates are warnings.
sed -i "s#^error_log .*#error_log /var/log/nginx/mml/error.log $([ -n "${ACME_DOMAIN:-}" ] && echo warn || echo error);#" /etc/nginx/nginx.conf

acme() {
  rm -f "$acme_target"
  [ -n "${ACME_DOMAIN:-}" ] && [ "${PROXY_TLS:-true}" != false ] || return 0
  case "$ACME_DOMAIN" in *[!A-Za-z0-9.-]*) fail "ACME_DOMAIN must be a domain without port." ;; esac
  case "${ACME_EMAIL:-}" in *[!A-Za-z0-9.@_+-]*) fail "ACME_EMAIL is not valid." ;; esac
  directory="${ACME_DIRECTORY:-https://acme-v02.api.letsencrypt.org/directory}"
  case "$directory" in https://*[!A-Za-z0-9.:/_-]* | [!h]*) fail "ACME_DIRECTORY must be a https url." ;; esac
  module=/usr/lib/nginx/modules/ngx_http_acme_module.so
  [ -f "$module" ] || fail "ACME_DOMAIN requires an image of nginx with the module acme, see NGINX_VERSION."
  grep -q "$module" /etc/nginx/nginx.conf || sed -i "1i load_module ${module};" /etc/nginx/nginx.conf
  # Own trusted certificates, e.g. of an internal authority, are part of the bundle in the folder of the certificates.
  trusted=/etc/nginx/certs/ca-certificates.crt
  [ -f "$trusted" ] || trusted=/etc/ssl/certs/ca-certificates.crt
  mkdir -p "$acme_state"
  chown nginx "$acme_state"
  chmod 700 "$acme_state"
  {
    cat <<EOF
acme_issuer mml {
    uri ${directory};
    ${ACME_EMAIL:+contact ${ACME_EMAIL};}
    ssl_trusted_certificate ${trusted};
    state_path ${acme_state};
    accept_terms_of_service;
}
resolver 127.0.0.11 valid=30s;
EOF
    # With both the http port already belongs to the external proxy.
    if [ "${PROXY_TLS:-true}" = true ]; then
      cat <<EOF
server {
    listen ${http_port} default_server;
    server_tokens off;
    access_log off;
    location / { return 404; }
}
EOF
    fi
  } > "$acme_target"
}

certificate() {
  if [ -n "${ACME_DOMAIN:-}" ]; then
    cat <<EOF
acme_certificate mml ${ACME_DOMAIN};
ssl_certificate \$acme_certificate;
ssl_certificate_key \$acme_certificate_key;
ssl_certificate_cache max=2;
EOF
  else
    echo "ssl_certificate /etc/nginx/certs/${CERT_NAME}.crt;"
    echo "ssl_certificate_key /etc/nginx/certs/${CERT_NAME}.key;"
  fi
}

tls() {
  [ -n "${CERT_NAME:-}${ACME_DOMAIN:-}" ] || fail "CERT_NAME or ACME_DOMAIN is required when PROXY_TLS=${PROXY_TLS:-true}."
  if [ -n "${LIVESTREAM_TCP_PORT:-}" ]; then
    cat <<EOF
listen 127.0.0.1:${tls_port} ssl default_server proxy_protocol;
set_real_ip_from 127.0.0.1;
real_ip_header proxy_protocol;
EOF
  else
    echo "listen ${port} ssl default_server;"
  fi
  certificate
  cat <<EOF
ssl_protocols TLSv1.3;
ssl_prefer_server_ciphers on;
ssl_ciphers "EECDH+ECDSA+AESGCM EECDH+aRSA+AESGCM EECDH+ECDSA+SHA384 EECDH+ECDSA+SHA256 EECDH+aRSA+SHA384 EECDH+aRSA+SHA256 EECDH+aRSA+RC4 EECDH EDH+aRSA HIGH !RC4 !aNULL !eNULL !LOW !3DES !MD5 !EXP !PSK !SRP !DSS";
EOF
}

real_ip() {
  networks="${TRUSTED_PROXY:-10.0.0.0/8 172.16.0.0/12 192.168.0.0/16}"
  for network in $networks; do
    case "$network" in
      *:*) case "$network" in *[!0-9a-fA-F:./]*) fail "Invalid TRUSTED_PROXY entry '$network'. Use ips or CIDRs separated by spaces." ;; esac ;;
      *[!0-9./]*) fail "Invalid TRUSTED_PROXY entry '$network'. Use ips or CIDRs separated by spaces." ;;
    esac
  done
  for network in $networks; do
    echo "set_real_ip_from ${network};"
  done
  echo "real_ip_header X-Forwarded-For;"
  echo "real_ip_recursive on;"
}

stream_mux() {
  if [ -z "${LIVESTREAM_TCP_PORT:-}" ]; then
    : > "$stream_target"
    return
  fi
  [ "${PROXY_TLS:-true}" = true ] || fail "LIVESTREAM_TCP_PORT requires PROXY_TLS=true."
  case "$LIVESTREAM_TCP_PORT" in
    *[!0-9]*) fail "LIVESTREAM_TCP_PORT must be a port number." ;;
  esac
  cat > "$stream_target" <<EOF
resolver 127.0.0.11 valid=30s;
limit_conn_zone \$binary_remote_addr zone=mml_stream:1m;
map \$ssl_preread_protocol \$mml_stream_upstream {
    ""      127.0.0.1:${media_port};
    default 127.0.0.1:${tls_port};
}
server {
    listen ${port};
    ssl_preread on;
    preread_timeout 5s;
    limit_conn mml_stream 20;
    proxy_connect_timeout 5s;
    proxy_protocol on;
    proxy_pass \$mml_stream_upstream;
}
server {
    listen 127.0.0.1:${media_port} proxy_protocol;
    set \$mml_media_server ${MEDIAMTX_ADDRESS:-wekode.mml.mediamtx}:${LIVESTREAM_TCP_PORT};
    proxy_connect_timeout 5s;
    proxy_timeout 60s;
    proxy_pass \$mml_media_server;
}
EOF
}

grep -q "$stream_target" /etc/nginx/nginx.conf || printf '\nstream {\n    include %s;\n}\n' "$stream_target" >> /etc/nginx/nginx.conf
stream_mux
acme

case "${PROXY_TLS:-true}" in
  true)
    {
      tls
      echo 'set $mml_forwarded_proto $scheme;'
    } > "$target"
    ;;
  false)
    {
      echo "listen ${port} default_server;"
      real_ip
      echo 'set $mml_forwarded_proto $http_x_forwarded_proto;'
      echo 'if ($mml_forwarded_proto = "") { set $mml_forwarded_proto $scheme; }'
    } > "$target"
    ;;
  both)
    [ "$http_port" != "$port" ] || fail "INTERN_HTTP_PORT must differ from INTERN_SSL_PORT when PROXY_TLS=both."
    {
      tls
      echo "listen ${http_port} default_server;"
      real_ip
      # The tls port keeps its scheme, only the external proxy on the http port sends the original one.
      echo 'set $mml_forwarded_proto $scheme;'
      echo 'if ($scheme = http) { set $mml_forwarded_proto $http_x_forwarded_proto; }'
      echo 'if ($mml_forwarded_proto = "") { set $mml_forwarded_proto $scheme; }'
    } > "$target"
    ;;
  *)
    fail "PROXY_TLS must be 'true', 'false' or 'both'."
    ;;
esac
