#!/usr/bin/env bash
set -euo pipefail
umask 077

[[ $# -eq 0 || ( $# -eq 1 && $1 == --include-master-key ) ]]
: "${R2_BUCKET:?Missing R2_BUCKET}"
: "${DATABASE_RECIPIENT:?Missing DATABASE_RECIPIENT}"

config_directory=${TIMETRACE_CONFIG_DIRECTORY:-/etc/timetrace}
key_reference="$config_directory/r2-key-object"
config="$config_directory/r2.conf"
if [[ $# -eq 1 ]]; then
    : "${MASTER_KEY_RECIPIENT:?Missing MASTER_KEY_RECIPIENT}"
    [[ $DATABASE_RECIPIENT != "$MASTER_KEY_RECIPIENT" ]] || { printf 'Use distinct age recipients.\n' >&2; exit 1; }
elif [[ -n ${CREDENTIALS_DIRECTORY:-} ]]; then
    key_reference="$CREDENTIALS_DIRECTORY/r2-key-object"
    config="$CREDENTIALS_DIRECTORY/r2.conf"
fi

work=$(mktemp -d "${RUNTIME_DIRECTORY:-/run}/timetrace-export.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
stamp="$(date -u +%Y%m%dT%H%M%SZ)-${work##*.}"
remote="tt-r2:$R2_BUCKET"
database_object="database/$stamp.age"
if [[ $# -eq 1 ]]; then
    key_object="keys/$stamp.age"
else
    key_object=$(< "$key_reference")
    [[ $key_object =~ ^keys/[[:alnum:]-]+\.age$ ]] || { printf 'Invalid verified key reference.\n' >&2; exit 1; }
fi

upload_verified() {
    local file=$1 object=$2 expected actual
    expected=$(sha256sum < "$file")
    rclone --config "$config" copyto --immutable --s3-no-check-bucket "$file" "$remote/$object"
    actual=$(rclone --config "$config" cat "$remote/$object" | sha256sum)
    if [[ $actual != "$expected" ]]; then
        printf 'R2 checksum verification failed: %s\n' "$object" >&2
        return 1
    fi
    printf 'Verified encrypted R2 object: %s\n' "$object"
}

node --input-type=module - "${DATABASE:-/var/lib/timetrace/history.sqlite}" "$work/history.sqlite" <<'JS'
import { DatabaseSync, backup } from 'node:sqlite'
const source = new DatabaseSync(process.argv[2], {readOnly: true})
try { await backup(source, process.argv[3]) } finally { source.close() }
const snapshot = new DatabaseSync(process.argv[3], {readOnly: true})
try {
  if (snapshot.prepare('PRAGMA integrity_check').get().integrity_check !== 'ok')
    throw Error('SQLite snapshot failed integrity check')
} finally { snapshot.close() }
JS

if [[ $# -eq 1 ]]; then
    test "$(wc -c < "$config_directory/backup-master.key")" = 32
    age -r "$MASTER_KEY_RECIPIENT" -o "$work/master-key.age" "$config_directory/backup-master.key"
    upload_verified "$work/master-key.age" "$key_object"
fi

age -r "$DATABASE_RECIPIENT" -o "$work/database.age" "$work/history.sqlite"
upload_verified "$work/database.age" "$database_object"
printf '{"database":"%s","key":"%s"}\n' "$database_object" "$key_object" > "$work/manifest.json"
upload_verified "$work/manifest.json" "manifests/$stamp.json"

if [[ $# -eq 1 ]]; then
    reference_tmp=$(mktemp "$config_directory/.r2-key-object.XXXXXXXX")
    printf '%s\n' "$key_object" > "$reference_tmp"
    mv -f -- "$reference_tmp" "$key_reference"
fi
