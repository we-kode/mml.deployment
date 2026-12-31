#!/bin/sh
# Prints the SHA-256 hashes of the deployment files of all released versions as JSON.
set -eu
cd "$(dirname "$0")/.."
echo "{"
separator=""
for file in $(grep -o '"source": "[^"]*"' installer/data/files.json | cut -d'"' -f4); do
  hashes=$(for tag in $(git tag --list '[0-9]*.[0-9]*.[0-9]*'); do
    if git cat-file -e "$tag:$file" 2>/dev/null; then git show "$tag:$file" | tr -d '\r' | sha256sum | cut -d' ' -f1; fi
  done | sort -u | sed 's/.*/"&"/' | paste -sd, -)
  printf '%s  "%s": [%s]' "$separator" "$file" "$hashes"
  separator=",
"
done
printf '\n}\n'
