import {DatabaseSync} from 'node:sqlite'
import {randomUUID, randomBytes} from 'node:crypto'
import {resolve} from 'node:path'
import {fileURLToPath} from 'node:url'
import {statSync} from 'node:fs'

export function resetRestoredCredentials(path) {
  if (!statSync(path).isFile()) throw Error('Expected an existing offline database')
  const db = new DatabaseSync(path)
  try {
    if (db.prepare('PRAGMA integrity_check').get().integrity_check !== 'ok')
      throw Error('Restored database failed integrity check')
    db.exec('BEGIN IMMEDIATE')
    const users = db.prepare('SELECT id FROM users').all()
    const reset = db.prepare('UPDATE users SET salt=?,hash=? WHERE id=?')
    for (const {id} of users) reset.run(randomUUID(),randomBytes(32),id)
    db.exec('DELETE FROM sessions; DELETE FROM code_cooldowns; COMMIT')
  } finally { db.close() }
}

if (process.argv[1] && fileURLToPath(import.meta.url) === resolve(process.argv[1])) {
  if (process.argv.length !== 4 || process.argv[2] !== '--invalidate-all-credentials')
    throw Error('Usage: node prepare-restored-database.mjs --invalidate-all-credentials <offline restored copy>')
  resetRestoredCredentials(process.argv[3])
}
