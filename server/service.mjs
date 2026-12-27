import { DatabaseSync } from 'node:sqlite'
import { createServer } from 'node:http'
import { isIP } from 'node:net'
import { finished } from 'node:stream/promises'
import { setTimeout as delay } from 'node:timers/promises'
import { Worker } from 'node:worker_threads'
import { randomUUID, randomBytes, randomInt, createHash, scrypt, timingSafeEqual } from 'node:crypto'
import { promisify } from 'node:util'

const derive = (password, salt) => promisify(scrypt)(password, salt, 32, {N:131072, maxmem:256*1024**2})
const digest = value => createHash('sha256').update(value).digest('hex')
const fail = status => { throw Object.assign(Error('Request failed'), {status}) }
const codeCooldownMs = 120_000
const limitWindow = 600_000
const backupLimit = 256 * 1024 ** 2
const backupRoutes = ['/upload','/download','/delete-backup']
const authRoutes = ['/login','/register','/reset']

async function writeWhenReady(action) {
  const until = performance.now() + 3000
  for (;;) {
    try { return action() }
    catch (error) {
      if (error.errcode !== 5 || performance.now() >= until) throw error
      await delay(25)
    }
  }
}

async function readBody(req, limit) {
  const length = req.headers['content-length'] === undefined ? null : Number(req.headers['content-length'])
  if (length !== null && (!Number.isSafeInteger(length) || length < 0 || length > limit)) fail(413)
  const buffer = Buffer.allocUnsafeSlow(length ?? limit)
  let offset = 0
  req.setTimeout(15_000, () => req.destroy())
  try {
    for await (const part of req.iterator({destroyOnReturn:false})) {
      if (offset + part.length > buffer.length) fail(413)
      part.copy(buffer,offset)
      offset += part.length
    }
  } finally { req.setTimeout(0) }
  if (length !== null && offset !== length) fail(400)
  return buffer.subarray(0,offset)
}

function runBackup(data) {
  return new Promise((resolve,reject) => {
    const worker = new Worker(new URL('./backup-worker.mjs',import.meta.url),{
      workerData:data, transferList:data.body ? [data.body.buffer] : []
    })
    let result
    worker.on('message', message => { result = message })
    worker.once('error',reject)
    worker.once('exit',code => code === 0 && result ? resolve(result) : reject(Error('Backup worker stopped')))
  })
}

export function service(path, mail, keys, now = Date.now, {trustProxy = false, derivePassword = derive} = {}) {
  const db = new DatabaseSync(path)
  db.exec(`PRAGMA journal_mode=WAL;
    PRAGMA secure_delete=ON;
    CREATE TABLE IF NOT EXISTS users(id TEXT PRIMARY KEY,email TEXT UNIQUE,salt TEXT,hash BLOB,wrapped BLOB);
    CREATE TABLE IF NOT EXISTS backups(id TEXT PRIMARY KEY,iv BLOB,tag BLOB,data BLOB);
    CREATE TABLE IF NOT EXISTS backup_chunks(id TEXT NOT NULL,offset INTEGER NOT NULL,data BLOB NOT NULL,PRIMARY KEY(id,offset));
    CREATE TABLE IF NOT EXISTS sessions(token_hash TEXT PRIMARY KEY,user_id TEXT NOT NULL,salt TEXT NOT NULL);
    CREATE INDEX IF NOT EXISTS sessions_by_user ON sessions(user_id);
    CREATE TABLE IF NOT EXISTS code_cooldowns(email TEXT PRIMARY KEY,until_ms INTEGER NOT NULL)`)
  const codes = new Map(), limits = new Map(), mailing = new Set()
  const findSession = db.prepare(`SELECT u.id,u.email,u.salt FROM sessions s
    JOIN users u ON u.id=s.user_id AND u.salt=s.salt WHERE s.token_hash=?`)
  const deleteSession = db.prepare('DELETE FROM sessions WHERE token_hash=?')
  function limit(key, max, res) {
    const time = now()
    let slot = limits.get(key)
    if (slot?.until <= time) slot = undefined
    if (!slot && limits.size >= 20_000) {
      res.setHeader('Retry-After','30')
      fail(503)
    }
    slot ??= {until:time + limitWindow,count:0}
    if (slot.count >= max) {
      res.setHeader('Retry-After',Math.ceil((slot.until-time)/1000))
      fail(429)
    }
    slot.count++
    limits.set(key,slot)
  }
  const timer = setInterval(() => {
    try { db.prepare('DELETE FROM code_cooldowns WHERE until_ms<=?').run(now()) }
    catch (error) { if (error.errcode !== 5) throw error }
    for (const map of [codes,limits])
      for (const [key,item] of map) if (item.until <= now()) map.delete(key)
  }, 30000).unref()

  const capacity = {backup:1, mail:2, auth:2, session:32}
  const active = {backup:0, mail:0, auth:0, session:0}
  let closing = false
  let idle
  const server = createServer({requestTimeout:120_000,headersTimeout:10_000,connectionsCheckingInterval:1000}, async (req,res) => {
    res.setHeader('Cache-Control','no-store')
    let group
    let admitted = false
    try {
      const route = req.url
      if (req.method !== 'POST') fail(405)
      const backup = backupRoutes.includes(route)
      if (backup) group = 'backup'
      else if (route === '/code') group = 'mail'
      else if (authRoutes.includes(route)) group = 'auth'
      else if (route === '/session' || route === '/logout') group = 'session'
      else fail(404)

      const direct = req.socket.remoteAddress
      const forwarded = req.headers['x-timetrace-client-ip']
      const source = trustProxy && direct === '127.0.0.1' && typeof forwarded === 'string' && isIP(forwarded)
        ? forwarded : direct
      if (closing || active[group] >= capacity[group]) {
        res.setHeader('Retry-After','3')
        fail(503)
      }
      active[group]++
      admitted = true
      limit('source:'+group+':'+source,group === 'session' ? 240 : group === 'backup' ? 60 : 120,res)

      const tokenHash = digest(req.headers.authorization ?? '')
      if (route === '/logout') {
        await writeWhenReady(() => deleteSession.run(tokenHash))
        return res.writeHead(204).end()
      }
      const session = backup || route === '/session' ? findSession.get(tokenHash) : null
      if (route === '/session')
        return session ? res.end(session.email) : res.writeHead(401).end()

      if (backup) {
        if (!session) fail(401)
        limit('backup:'+session.id,60,res)
        const body = route === '/upload' ? await readBody(req,backupLimit) : undefined
        if (body && body.subarray(0,16).toString() !== 'SQLite format 3\0') fail(400)
        if (!findSession.get(tokenHash)) fail(401)
        const user = db.prepare('SELECT wrapped FROM users WHERE id=?').get(session.id)
        const key = route === '/delete-backup' ? undefined : await keys.open(session.id,user.wrapped)
        try {
          if (res.destroyed) return
          const result = await runBackup({path,route,id:session.id,tokenHash,key,body})
          if (route === '/download' && result.status === 200 && !findSession.get(tokenHash)) fail(401)
          if (route === '/download' && result.status === 200) {
            res.setHeader('Content-Length',result.body.length)
            res.setTimeout(30_000, () => res.destroy())
          }
          res.writeHead(result.status).end(result.body)
          await finished(res,{cleanup:true})
          return
        } finally { key?.fill(0) }
      }

      const {email,password,code,purpose} = JSON.parse(await readBody(req,4096))
      if (typeof email !== 'string' || !/^[a-z0-9._+-]+@[a-z0-9.-]+\.[a-z]{2,}$/.test(email) || email.length>254) fail(400)
      const user = db.prepare('SELECT * FROM users WHERE email=?').get(email)
      if (route === '/code') {
        if (!['register','reset'].includes(purpose)) fail(400)
        const requestedAt = now()
        const previous = db.prepare('SELECT until_ms FROM code_cooldowns WHERE email=?').get(email)
        if (previous?.until_ms > requestedAt || mailing.has(email)) {
          res.setHeader('Retry-After',String(Math.max(1,Math.ceil(((previous?.until_ms ?? 0)-requestedAt)/1000))))
          fail(429)
        }
        limit('mail:'+email,3,res)
        const cooldown = await writeWhenReady(() => db.prepare(`INSERT INTO code_cooldowns VALUES(?,?)
          ON CONFLICT(email) DO UPDATE SET until_ms=excluded.until_ms WHERE code_cooldowns.until_ms<=?`)
          .run(email,requestedAt+codeCooldownMs,requestedAt))
        if (!cooldown.changes) {
          const until = db.prepare('SELECT until_ms FROM code_cooldowns WHERE email=?').get(email)?.until_ms
          res.setHeader('Retry-After',String(Math.max(1,Math.ceil(((until ?? 0)-now())/1000))))
          fail(429)
        }
        if (Boolean(user) === (purpose==='reset')) {
          const pin = String(randomInt(10000000,100000000))
          mailing.add(email)
          try {
            await mail(email,pin,purpose)
            codes.set(email,{pin,purpose,until:now()+limitWindow,tries:0})
          } catch { fail(503) }
          finally { mailing.delete(email) }
        }
        return res.end('OK')
      }
      if (typeof password !== 'string' || password.length < 6 || password.length > 256) fail(400)
      if (route === '/login') {
        limit('login:'+email,20,res)
        const hash = await derivePassword(password,user?.salt ?? randomUUID())
        if (!user || !timingSafeEqual(hash,user.hash)) fail(400)
        const token = randomBytes(32).toString('hex')
        const result = await writeWhenReady(() => db.prepare('INSERT INTO sessions SELECT ?,id,salt FROM users WHERE id=? AND salt=?')
          .run(digest('Bearer '+token),user.id,user.salt))
        if (!result.changes) fail(400)
        return res.end(token)
      }
      const item = codes.get(email)
      if (!item || item.until <= now() || ++item.tries > 5 || item.pin !== code || route !== '/'+item.purpose) fail(400)
      const salt = randomUUID(), hash = await derivePassword(password,salt)
      const id = route === '/register' ? randomUUID() : user?.id
      const wrapped = route === '/register' ? await keys.create(id) : undefined
      await writeWhenReady(() => {
        if (codes.get(email) !== item || item.until <= now() || !id) fail(400)
        if (route === '/register') db.prepare('INSERT INTO users VALUES(?,?,?,?,?)').run(id,email,salt,hash,wrapped)
        else {
          db.exec('BEGIN IMMEDIATE')
          try {
            const changed = db.prepare('UPDATE users SET salt=?,hash=? WHERE id=? AND salt=?').run(salt,hash,id,user.salt)
            if (!changed.changes) fail(400)
            db.prepare('DELETE FROM sessions WHERE user_id=? AND salt<>?').run(id,salt)
            db.exec('COMMIT')
          } catch (error) {
            db.exec('ROLLBACK')
            throw error
          }
        }
        codes.delete(email)
      })
      res.end('OK')
    } catch (error) {
      if (!res.headersSent && !res.destroyed) {
        const status = error.status ?? (error.errcode === 5 ? 503 : 400)
        if (!req.complete) res.setHeader('Connection','close')
        if (status === 503 && !res.hasHeader('Retry-After')) res.setHeader('Retry-After','3')
        res.writeHead(status).end('Request failed')
      }
    } finally {
      if (admitted) active[group]--
      if (closing && Object.values(active).every(count => count === 0)) idle?.()
    }
  })
  server.maxConnections = 256
  let shutdown
  server.shutdown = () => shutdown ??= new Promise((resolve,reject) => {
    closing = true
    const drained = new Promise(done => {
      idle = done
      if (Object.values(active).every(count => count === 0)) done()
    })
    server.close(async error => {
      await drained
      if (error) reject(error)
      else resolve()
    })
  })
  server.on('close',async () => {
    clearInterval(timer)
    if (Object.values(active).some(count => count > 0)) {
      closing = true
      const previous = idle
      await new Promise(done => { idle = () => { done(); previous?.() } })
    }
    db.close()
  })
  return server
}
