import { DatabaseSync } from 'node:sqlite'
import { createServer } from 'node:http'
import { randomUUID, randomBytes, randomInt, createHash, scrypt, timingSafeEqual, createCipheriv, createDecipheriv } from 'node:crypto'
import { promisify } from 'node:util'

const derive = (password, salt) => promisify(scrypt)(password, salt, 32, {N:131072, maxmem:256*1024**2})
const digest = value => createHash('sha256').update(value).digest('hex')
const deny = () => { throw Error('denied') }

export function service(path, mail, keys) {
  const db = new DatabaseSync(path)
  db.exec(`CREATE TABLE IF NOT EXISTS users(id TEXT PRIMARY KEY,email TEXT UNIQUE,salt TEXT,hash BLOB,wrapped BLOB);
    CREATE TABLE IF NOT EXISTS backups(id TEXT PRIMARY KEY,iv BLOB,tag BLOB,data BLOB)`)
  const codes = new Map(), sessions = new Map(), limits = new Map()
  function limit(key, max) {
    const slot = limits.get(key) ?? {until: Date.now()+600000, count:0}
    if (++slot.count > max) deny()
    limits.set(key, slot)
  }
  const timer = setInterval(() => {
    for (const map of [codes,sessions,limits])
      for (const [key,item] of map) if (item.until <= Date.now()) map.delete(key)
  }, 30000).unref()
  let active = 0
  const server = createServer(async (req,res) => {
    res.setHeader('Cache-Control','no-store')
    if (active >= 3) return res.writeHead(503).end()
    active++
    try {
      if (req.method !== 'POST') deny()
      const route = req.url
      limit(req.socket.remoteAddress, 120)
      const session = sessions.get(digest(req.headers.authorization ?? ''))
      const backup = ['/upload','/download'].includes(route)
      if (backup && (!session || session.until <= Date.now())) deny()
      const parts = []
      let total = 0
      for await (const part of req) {
        total += part.length
        if (total > (route === '/upload' ? 256*1024**2 : 4096)) deny()
        parts.push(part)
      }
      const body = Buffer.concat(parts)
      if (backup) {
        const {id} = session
        const user = db.prepare('SELECT wrapped,salt FROM users WHERE id=?').get(id)
        const key = await keys.open(id,user.wrapped)
        try {
          if (user.salt !== session.salt || session.until <= Date.now()) deny()
          if (route === '/upload') {
            if (body.subarray(0,16).toString() !== 'SQLite format 3\0') deny()
            const iv = randomBytes(12)
            const c = createCipheriv('aes-256-gcm',key,iv)
            c.setAAD(Buffer.from(id))
            const data = Buffer.concat([c.update(body),c.final()])
            db.prepare('INSERT OR REPLACE INTO backups VALUES(?,?,?,?)').run(id,iv,c.getAuthTag(),data)
            return res.end('OK')
          }
          const row = db.prepare('SELECT * FROM backups WHERE id=?').get(id)
          const c = createDecipheriv('aes-256-gcm',key,row.iv)
          c.setAAD(Buffer.from(id))
          c.setAuthTag(row.tag)
          return res.end(Buffer.concat([c.update(row.data),c.final()]))
        } finally { key.fill(0) }
      }
      const {email,password,code,purpose} = JSON.parse(body)
      if (typeof email !== 'string' || !/^[a-z0-9._+-]+@[a-z0-9.-]+\.[a-z]{2,}$/.test(email) || email.length>254) deny()
      limit(email,20)
      const user = db.prepare('SELECT * FROM users WHERE email=?').get(email)
      if (route === '/code') {
        if (!['register','reset'].includes(purpose)) deny()
        limit('mail:'+email,3)
        if (Boolean(user) === (purpose==='reset')) {
          const pin = String(randomInt(10000000,100000000))
          codes.set(email,{pin,purpose,until:Date.now()+600000,tries:0})
          await mail(email,pin,purpose)
        }
        return res.end('OK')
      }
      if (typeof password !== 'string' || password.length<12 || password.length>256) deny()
      if (route === '/login') {
        const hash = await derive(password,user?.salt ?? randomUUID())
        if (!user || !timingSafeEqual(hash,user.hash)) deny()
        const token = randomBytes(32).toString('hex')
        sessions.set(digest('Bearer '+token),{id:user.id,salt:user.salt,until:Date.now()+3600000})
        return res.end(token)
      }
      const item = codes.get(email)
      if (!item || item.until<=Date.now() || ++item.tries>5 || item.pin!==code || route!=='/'+item.purpose) deny()
      codes.delete(email)
      const salt = randomUUID(), hash = await derive(password,salt)
      if (route==='/register') {
        const id=randomUUID()
        db.prepare('INSERT INTO users VALUES(?,?,?,?,?)').run(id,email,salt,hash,await keys.create(id))
      } else {
        db.prepare('UPDATE users SET salt=?,hash=? WHERE id=?').run(salt,hash,user.id)
      }
      res.end('OK')
    } catch { res.writeHead(400).end('Request failed') }
    finally { active-- }
  })
  server.on('close',()=>{ clearInterval(timer); db.close() })
  return server
}
