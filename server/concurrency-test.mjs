import assert from 'node:assert/strict'
import {createHash, randomBytes, scryptSync} from 'node:crypto'
import {request} from 'node:http'
import {mkdtempSync, rmSync} from 'node:fs'
import {tmpdir} from 'node:os'
import {join} from 'node:path'
import {DatabaseSync} from 'node:sqlite'
import {setTimeout as delay} from 'node:timers/promises'
import {localKeys} from './local-keys.mjs'
import {service} from './service.mjs'

const dir = mkdtempSync(join(tmpdir(),'timetrace-concurrency-'))
const path = join(dir,'test.sqlite')
const keys = localKeys(randomBytes(32))
const pinEntered = Promise.withResolvers()
const sendMail = Promise.withResolvers()
const oldLogin = Promise.withResolvers()
const finishLogin = Promise.withResolvers()
const authorization = 'Bearer owner-token'
const secondary = 'Bearer other-token'
let pin
const passwordHash = (password,salt) => scryptSync(password,salt,32)
const app = service(path,async (_,code)=>{
  pin = code
  pinEntered.resolve()
  await sendMail.promise
},keys,Date.now,{trustProxy:true,derivePassword:async (password,salt)=>{
  if (password === 'old-password') {
    oldLogin.resolve()
    await finishLogin.promise
  }
  return passwordHash(password,salt)
}})
const db = new DatabaseSync(path)
for (const [id, auth] of [['owner',authorization],['other',secondary]]) {
  db.prepare('INSERT INTO users VALUES(?,?,?,?,?)').run(id,id+'@example.org','original',
    passwordHash('old-password','original'),keys.create(id))
  db.prepare('INSERT INTO sessions VALUES(?,?,?)').run(createHash('sha256').update(auth).digest('hex'),id,'original')
}
db.close()
await new Promise(resolve=>app.listen(0,'127.0.0.1',resolve))
const base = 'http://127.0.0.1:'+app.address().port
const post = (route,body,auth=authorization,ip='192.0.2.1')=>fetch(base+'/'+route,{
  method:'POST',headers:{Authorization:auth,'X-TimeTrace-Client-IP':ip},
  body: typeof body === 'object' && !Buffer.isBuffer(body) ? JSON.stringify(body) : body,
  signal:AbortSignal.timeout(10_000)
})
const email='owner@example.org'
const snapshot=Buffer.from('SQLite format 3\0synthetic')
let incomplete
try {
  assert.equal((await post('upload',snapshot)).status,200)
  incomplete = request(base+'/upload',{method:'POST',headers:{Authorization:authorization,
    'Content-Length':snapshot.length * 2}})
  incomplete.on('error',()=>{})
  incomplete.write(snapshot)
  let blocked
  for (let attempt=0; attempt<10; attempt++) {
    blocked = await post('download','',secondary)
    await blocked.arrayBuffer()
    if (blocked.status === 503) break
    await delay(20)
  }
  assert.equal(blocked.status,503)
  assert.equal(blocked.headers.get('retry-after'),'3')

  const mail = post('code',{email,purpose:'reset'})
  await pinEntered.promise
  assert.equal((await post('session','',secondary)).status,200)
  assert.equal((await post('logout','',secondary)).status,204)
  assert.equal((await post('session','',secondary)).status,401)
  sendMail.resolve()
  assert.equal((await mail).status,200)
  for (let i=0; i<25; i++)
    assert.equal((await post('code',{email,purpose:'reset'})).status,429)

  const login = post('login',{email,password:'old-password'})
  await oldLogin.promise
  assert.equal((await post('reset',{email,password:'new-password',code:pin})).status,200)
  finishLogin.resolve()
  assert.equal((await login).status,400)
  assert.equal((await post('session','')).status,401)
  const next = await post('login',{email,password:'new-password'})
  assert.equal(next.status,200)
  const nextAuth = 'Bearer '+await next.text()

  incomplete.destroy()
  let restored
  for (let attempt=0; attempt<10; attempt++) {
    restored = await post('download','',nextAuth)
    if (restored.status !== 503) break
    await restored.text()
    await delay(20)
  }
  assert.equal(restored.status,200)
  assert.deepEqual(Buffer.from(await restored.arrayBuffer()),snapshot)

  // Filling one trusted source's session quota does not affect another source.
  for (let i=0; i<240; i++) assert.equal((await post('session','',nextAuth,'192.0.2.10')).status,200)
  const limited = await post('session','',nextAuth,'192.0.2.10')
  assert.equal(limited.status,429)
  assert.ok(Number(limited.headers.get('retry-after'))>0)
  assert.equal((await post('session','',nextAuth,'192.0.2.11')).status,200)
  console.log('backup admission, mail isolation, reset/login ordering and trusted-source limits passed')
} finally {
  incomplete?.destroy()
  sendMail.resolve()
  finishLogin.resolve()
  await app.shutdown()
  rmSync(dir,{recursive:true,force:true})
}
