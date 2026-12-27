import {DatabaseSync} from 'node:sqlite'
import {parentPort, workerData} from 'node:worker_threads'
import {createCipheriv, createDecipheriv, randomBytes} from 'node:crypto'

const {path, route, id, tokenHash, key, body} = workerData
const db = new DatabaseSync(path, {timeout: 3000})
const chunkSize = 4 * 1024 ** 2
try {
  db.exec('PRAGMA secure_delete=ON')
  if (route !== '/download') db.exec('BEGIN IMMEDIATE')
  const authorized = db.prepare(`SELECT 1 FROM sessions s JOIN users u
    ON u.id=s.user_id AND u.salt=s.salt WHERE s.token_hash=? AND u.id=?`).get(tokenHash,id)
  if (!authorized) parentPort.postMessage({status:401})
  else if (route === '/delete-backup') {
    db.prepare('DELETE FROM backup_chunks WHERE id=?').run(id)
    db.prepare('DELETE FROM backups WHERE id=?').run(id)
    db.exec('COMMIT')
    parentPort.postMessage({status:204})
  } else if (route === '/upload') {
    const iv = randomBytes(12)
    const cipher = createCipheriv('aes-256-gcm',key,iv)
    cipher.setAAD(Buffer.from(id))
    db.prepare('DELETE FROM backup_chunks WHERE id=?').run(id)
    const insert = db.prepare('INSERT INTO backup_chunks VALUES(?,?,?)')
    for (let offset = 0; offset < body.length; offset += chunkSize)
      insert.run(id,offset,cipher.update(body.subarray(offset,offset + chunkSize)))
    cipher.final()
    db.prepare('INSERT OR REPLACE INTO backups VALUES(?,?,?,NULL)').run(id,iv,cipher.getAuthTag())
    db.exec('COMMIT')
    parentPort.postMessage({status:200,body:'OK'})
  } else {
    const metadata = db.prepare('SELECT iv,tag,length(data) AS legacy FROM backups WHERE id=?').get(id)
    if (!metadata) parentPort.postMessage({status:404})
    else {
      const decipher = createDecipheriv('aes-256-gcm',key,metadata.iv)
      decipher.setAAD(Buffer.from(id))
      decipher.setAuthTag(metadata.tag)
      const size = metadata.legacy ?? db.prepare('SELECT sum(length(data)) AS size FROM backup_chunks WHERE id=?').get(id).size
      if (!Number.isSafeInteger(size) || size < 16 || size > 256 * 1024 ** 2) throw Error('Invalid snapshot size')
      const plaintext = Buffer.allocUnsafeSlow(size)
      if (metadata.legacy !== null) {
        const {data} = db.prepare('SELECT data FROM backups WHERE id=?').get(id)
        decipher.update(data).copy(plaintext)
      } else {
        let offset = 0
        const rows = db.prepare('SELECT offset,data FROM backup_chunks WHERE id=? ORDER BY offset').iterate(id)
        for (const row of rows) {
          if (row.offset !== offset || offset + row.data.length > size) throw Error('Invalid backup chunk layout')
          offset += decipher.update(row.data).copy(plaintext,offset)
        }
        if (offset !== size) throw Error('Incomplete backup')
      }
      decipher.final()
      parentPort.postMessage({status:200,body:plaintext},[plaintext.buffer])
    }
  }
} finally {
  key?.fill(0)
  db.close()
}
