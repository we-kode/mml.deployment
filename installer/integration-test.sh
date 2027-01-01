#!/bin/sh
# Installs the backend on this computer and checks backup, settings and restore. Only for test servers without an installation.
# Needs the images of the latest version and an image of the installer in MML_INSTALLER_IMAGE.
set -eu
here="$(cd "$(dirname "$0")" && pwd)"
: "${MML_INSTALLER_IMAGE:?}"
export MML_INSTALLER_IMAGE LANG=en_US.UTF-8
[ -z "$(docker ps -aq --filter name=wekode.mml)" ] || { echo "There is already an installation." >&2; exit 1; }
folder="$(mktemp -d)/media lib"
address="$(ip -4 route get 1.1.1.1 | sed -n 's/.* src \([0-9.]*\).*/\1/p')"

mkdir -p "$folder/certs"
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -keyout "$folder/certs/test.key" -out "$folder/certs/test.crt" -subj "/CN=$address" -addext "subjectAltName=IP:$address" 2> /dev/null
cat /etc/ssl/certs/ca-certificates.crt "$folder/certs/test.crt" > "$folder/certs/ca-certificates.crt"

echo "== new installation"
printf '{"instance":"test","tls":"true","address":"%s:5050","adminUser":"admin","adminPassword":"integration test"}' "$address" | sh "$here/mml.sh" --dir "$folder" install --answers - --yes

echo "== backup"
sh "$here/mml.sh" backup --yes
backup="$(sh "$here/mml.sh" backups | awk '/Databases/ { print $2; exit }')"

echo "== settings"
sh "$here/mml.sh" settings --set FILE_UPLOAD_LIMIT=3g --yes
docker exec wekode.mml.reverseproxy grep -q "client_max_body_size 3g" /etc/nginx/conf.d/default.conf

echo "== restore"
sh "$here/mml.sh" restore "$backup" --yes
docker exec wekode.mml.reverseproxy grep -q "client_max_body_size 2g" /etc/nginx/conf.d/default.conf

echo "== export"
sh "$here/mml.sh" export --yes
sh "$here/mml.sh" logs --yes
sh "$here/mml.sh" status
echo "All checks passed."
