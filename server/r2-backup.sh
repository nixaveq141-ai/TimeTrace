#!/usr/bin/env bash
set -euo pipefail
umask 077

[[ $# -eq 0 || ( $# -eq 1 && $1 == --include-master-key ) ]]
: "${R2_BUCKET:?Missing R2_BUCKET}"
: "${DATABASE_RECIPIENT:?Missing DATABASE_RECIPIENT}"

work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
stamp=$(date -u +%Y%m%dT%H%M%SZ)
remote="tt-r2:$R2_BUCKET"
config=/etc/timetrace/r2.conf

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

/usr/local/bin/node --input-type=module - "$work/history.sqlite" <<'JS'
import { DatabaseSync, backup } from 'node:sqlite'
const source = new DatabaseSync('/var/lib/timetrace/history.sqlite', {readOnly: true})
try { await backup(source, process.argv[2]) } finally { source.close() }
const snapshot = new DatabaseSync(process.argv[2], {readOnly: true})
try {
  if (snapshot.prepare('PRAGMA integrity_check').get().integrity_check !== 'ok')
    throw Error('SQLite snapshot failed integrity check')
} finally { snapshot.close() }
JS

if [[ $# -eq 1 ]]; then
    : "${MASTER_KEY_RECIPIENT:?Missing MASTER_KEY_RECIPIENT}"
    test "$(wc -c < /etc/timetrace/backup-master.key)" = 32
    age -r "$MASTER_KEY_RECIPIENT" -o "$work/master-key.age" /etc/timetrace/backup-master.key
    upload_verified "$work/master-key.age" "keys/$stamp.age"
fi

age -r "$DATABASE_RECIPIENT" -o "$work/database.age" "$work/history.sqlite"
upload_verified "$work/database.age" "database/$stamp.age"
