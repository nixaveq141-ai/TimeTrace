#!/usr/bin/env bash
set -euo pipefail
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
export DATABASE="$work/source.sqlite" RUNTIME_DIRECTORY="$work/runtime" R2_BUCKET=synthetic
export TIMETRACE_CONFIG_DIRECTORY="$work/config" MOCK_R2="$work/remote"
mkdir -p "$RUNTIME_DIRECTORY" "$TIMETRACE_CONFIG_DIRECTORY" "$MOCK_R2" "$work/bin"
export PATH="$work/bin:$PATH"
export DATABASE_RECIPIENT=database-test MASTER_KEY_RECIPIENT=key-test
node --input-type=module - "$DATABASE" "$TIMETRACE_CONFIG_DIRECTORY/backup-master.key" <<'JS'
import { DatabaseSync } from 'node:sqlite'
import { writeFileSync } from 'node:fs'
const db = new DatabaseSync(process.argv[2])
db.exec('CREATE TABLE activity(id INTEGER); INSERT INTO activity VALUES(1)')
db.close()
writeFileSync(process.argv[3],Buffer.alloc(32))
JS
cat > "$work/bin/age" <<'SH'
#!/usr/bin/env bash
cp -- "$5" "$4"
SH
cat > "$work/bin/rclone" <<'SH'
#!/usr/bin/env bash
set -euo pipefail
if [[ $3 == cat ]]; then
    cat -- "$MOCK_R2/${4#*/}"
else
    object=${7#*/}
    [[ ${FAIL_DATABASE:-0} != 1 || $object != database/* ]] || exit 1
    mkdir -p -- "$MOCK_R2/${object%/*}"
    cp -- "$6" "$MOCK_R2/$object"
fi
SH
chmod +x "$work/bin/age" "$work/bin/rclone"
if DATABASE_RECIPIENT=key-test bash server/r2-backup.sh --include-master-key; then exit 1; fi
[[ -z $(find "$MOCK_R2" -type f) ]]
if FAIL_DATABASE=1 bash server/r2-backup.sh --include-master-key; then exit 1; fi
[[ ! -d "$MOCK_R2/manifests" && ! -e "$TIMETRACE_CONFIG_DIRECTORY/r2-key-object" ]]
[[ -z $(find "$RUNTIME_DIRECTORY" -mindepth 1) ]]
bash server/r2-backup.sh --include-master-key
bash server/r2-backup.sh
node --input-type=module - "$MOCK_R2" "$TIMETRACE_CONFIG_DIRECTORY/r2-key-object" <<'JS'
import assert from 'node:assert/strict'
import { existsSync, readdirSync, readFileSync } from 'node:fs'
import { join } from 'node:path'
const remote = process.argv[2]
const key = readFileSync(process.argv[3],'utf8').trim()
const manifests = readdirSync(join(remote,'manifests'))
assert.equal(manifests.length,2)
for (const name of manifests) {
  const manifest = JSON.parse(readFileSync(join(remote,'manifests',name),'utf8'))
  assert.equal(manifest.key,key)
  assert.ok(existsSync(join(remote,manifest.key)))
  assert.ok(existsSync(join(remote,manifest.database)))
}
JS
[[ -z $(find "$RUNTIME_DIRECTORY" -mindepth 1) ]]
printf 'R2 manifest pairing, simulated upload failure and temporary cleanup passed\n'
