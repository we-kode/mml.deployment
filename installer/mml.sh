#!/bin/sh
# Starts the installer of My Media Lib. Run it on the server: ./mml.sh, or ./mml.sh ui for the guide in the browser.
# MML_INSTALLER_IMAGE selects another image, --dir the folder of a new installation.
set -eu

image="${MML_INSTALLER_IMAGE:-w3kod3/wekode.mml.installer:latest}"
folder=""
if [ "${1:-}" = "--dir" ]; then
  folder="${2:?--dir needs a folder}"
  shift 2
fi

fail() {
  echo "$1" >&2
  exit 1
}

[ "$(uname -s)" = "Linux" ] || fail "My Media Lib is installed on a Linux server. Run this script there."

as_root() {
  if [ "$(id -u)" = 0 ]; then "$@"; else sudo "$@"; fi
}

install_docker() {
  [ -r /etc/os-release ] || fail "Docker is missing. Install it first: https://docs.docker.com/engine/install/"
  . /etc/os-release
  case "$ID" in
    ubuntu | debian) ;;
    *) fail "Docker is missing. Install it first: https://docs.docker.com/engine/install/" ;;
  esac
  [ -t 0 ] || [ "${MML_INSTALL_DOCKER:-}" = "yes" ] || fail "Docker is missing. Set MML_INSTALL_DOCKER=yes to install it from the official repository."
  if [ "${MML_INSTALL_DOCKER:-}" != "yes" ]; then
    printf "Docker is missing. Install it from the official repository of Docker? [y/N] "
    read -r answer
    case "$answer" in y* | Y* | j* | J*) ;; *) exit 1 ;; esac
  fi
  as_root apt-get update
  as_root apt-get install -y ca-certificates curl
  as_root install -m 0755 -d /etc/apt/keyrings
  as_root curl -fsSL "https://download.docker.com/linux/$ID/gpg" -o /etc/apt/keyrings/docker.asc
  as_root chmod a+r /etc/apt/keyrings/docker.asc
  echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/$ID $VERSION_CODENAME stable" | as_root tee /etc/apt/sources.list.d/docker.list > /dev/null
  as_root apt-get update
  as_root apt-get install -y docker-ce docker-ce-cli containerd.io docker-compose-plugin
}

command -v docker > /dev/null 2>&1 || install_docker
as_root docker info > /dev/null 2>&1 || fail "Docker is not running. Start it with: sudo systemctl start docker"

[ -f /etc/localtime ] || fail "The time zone of this server is not set (/etc/localtime). Set it with: sudo timedatectl set-timezone Europe/Berlin"

# Paths are separated by line breaks only, they may contain spaces.
IFS='
'

# Folder and files of an existing installation, also if it is stopped.
containers="$(as_root docker ps -aq --filter name=wekode.mml)"
sources=""
if [ -n "$containers" ]; then
  # shellcheck disable=SC2086
  found="$(as_root docker inspect --format '{{index .Config.Labels "com.docker.compose.project.working_dir"}}' $containers | grep '^/' | sort | uniq -c | sort -rn | head -n 1 | sed 's/^ *[0-9]* //')"
  [ -n "$folder" ] || folder="$found"
  # shellcheck disable=SC2086
  sources="$(as_root docker inspect --format '{{range .Mounts}}{{if eq .Type "bind"}}{{.Source}}{{"\n"}}{{end}}{{end}}' $containers | grep '^/' | sort -u || true)"
fi

if [ -z "$folder" ]; then
  home="$HOME"
  [ -z "${SUDO_USER:-}" ] || home="$(getent passwd "$SUDO_USER" | cut -d: -f6)"
  folder="$home/medialib"
fi
[ -d "$folder" ] || mkdir -p "$folder" 2> /dev/null || as_root mkdir -p "$folder"
folder="$(cd "$folder" && pwd -P)"
[ "$folder" != "/" ] || fail "The root folder can not be used."

# All folders are available to the installer at the same path as on the server.
mounts="$folder"
for source in $sources; do
  case "$source" in /etc/localtime | /dev/* | /run/* | /var/run/*) continue ;; esac
  if [ -d "$source" ]; then path="$source"; else path="$(dirname "$source")"; fi
  case "$path" in / | /etc | /usr | /var | /home | /root) continue ;; esac
  covered=""
  for mount in $mounts; do
    case "$path/" in "$mount"/*) covered=yes ;; esac
  done
  [ -n "$covered" ] || mounts="$mounts
$path"
done

# Certificates certbot already manages on this server can be used.
[ ! -d /etc/letsencrypt/live ] || mounts="$mounts
/etc/letsencrypt"

if [ -z "${MML_INSTALLER_IMAGE:-}" ]; then
  as_root docker pull --quiet "$image" > /dev/null || echo "The installer could not be updated, the version on this server is used." >&2
fi

set -- "$image" "$@"
for mount in $mounts; do
  set -- -v "$mount:$mount" "$@"
done
[ ! -f /etc/ssl/certs/ca-certificates.crt ] || set -- -v /etc/ssl/certs/ca-certificates.crt:/host-certs/ca-certificates.crt:ro "$@"
if [ -t 0 ] && [ -t 1 ]; then set -- -t "$@"; fi

as_root docker run --rm -i --init --network host \
  -v /var/run/docker.sock:/var/run/docker.sock \
  -e "MML_DIR=$folder" -e "MML_MOUNTS=$mounts" -e "MML_INSTALLER_IMAGE=$image" -e "LANG=${LANG:-}" "$@"
