import {service} from './service.mjs'
import assert from 'node:assert/strict'
import {createCipheriv,randomBytes} from 'node:crypto'
import {backup,DatabaseSync} from 'node:sqlite'
import {copyFileSync,mkdtempSync,readFileSync,rmSync,writeFileSync} from 'node:fs'
import {tmpdir} from 'node:os'
import {join} from 'node:path'
import {localKeys} from './local-keys.mjs'
import {resetRestoredCredentials} from './prepare-restored-database.mjs'
let code,token='',sent=0,time=Date.now()
let failMail = false
const key=randomBytes(32)
const keys=localKeys(key)
const wrapped=keys.create('account-a')
assert.deepEqual(keys.open('account-a',wrapped),localKeys(Buffer.from(key)).open('account-a',wrapped))
assert.throws(()=>keys.open('account-b',wrapped))
assert.throws(()=>localKeys(randomBytes(32)).open('account-a',wrapped))
const modified=Buffer.from(wrapped)
modified[modified.length-1]^=1
assert.throws(()=>keys.open('account-a',modified))
const folder=mkdtempSync(join(tmpdir(),'timetrace-session-'))
const originalDatabase=join(folder,'test.sqlite')
async function start(database=originalDatabase, activeKeys=keys) {
  const server=service(database,(_,pin)=>{
    if (failMail) throw Error('SMTP unavailable')
    code=pin; sent++
  },activeKeys,()=>time)
  server.listen(0,'127.0.0.1')
  await new Promise(resolve=>server.once('listening',resolve))
  return server
}
const stop = app => app.shutdown()
let app=await start()
let email='test@example.org'
let password='five5'
async function post(route,body,expected=200){
  const r=await fetch('http://127.0.0.1:'+app.address().port+'/'+route,{method:'POST',headers:{Authorization:'Bearer '+token},
    body:body??JSON.stringify({email,password,code}),signal:AbortSignal.timeout(15000)})
  assert.equal(r.status,expected,route)
  if (expected===429) assert.equal(r.headers.get('retry-after'),'1')
  return route === 'download' && expected === 200 ? Buffer.from(await r.arrayBuffer()) : r.text()
}
function fixture(name) {
  const path = join(folder,name+'.sqlite')
  const db = new DatabaseSync(path)
  try { db.exec('CREATE TABLE activity(summary TEXT)'); db.prepare('INSERT INTO activity VALUES(?)').run(name) }
  finally { db.close() }
  return readFileSync(path)
}
try {
  await post('code',JSON.stringify({email,purpose:'register'}))
  await post('register',undefined,400)
  password='six123'
  await post('register')
  token=await post('login')
  const snapshot=fixture('owner')
  const legacyDatabase=new DatabaseSync(originalDatabase)
  try {
    const {id,wrapped}=legacyDatabase.prepare('SELECT id,wrapped FROM users WHERE email=?').get(email)
    const accountKey=keys.open(id,wrapped)
    try {
      const iv=randomBytes(12)
      const cipher=createCipheriv('aes-256-gcm',accountKey,iv)
      cipher.setAAD(Buffer.from(id))
      const data=Buffer.concat([cipher.update(snapshot),cipher.final()])
      legacyDatabase.prepare('INSERT INTO backups VALUES(?,?,?,?)').run(id,iv,cipher.getAuthTag(),data)
    } finally { accountKey.fill(0) }
  } finally { legacyDatabase.close() }
  assert.deepEqual(await post('download',''),snapshot)
  await post('upload',snapshot)
  await stop(app)
  app=await start()
  assert.equal(await post('session',''),email)
  assert.deepEqual(await post('download',''),snapshot)
  await post('logout','',204)
  await post('session','',401)
  token=await post('login')
  time+=119_000
  await post('code',JSON.stringify({email,purpose:'reset'}),429)
  assert.equal(sent,1)
  time+=1000
  await post('code',JSON.stringify({email,purpose:'reset'}))
  assert.equal(sent,2)
  time+=120_000
  failMail=true
  await post('code',JSON.stringify({email,purpose:'reset'}),503)
  failMail=false
  password='new-test-password'
  await post('reset')
  await post('session','',401)
  await post('download','',401)
  token=await post('login')
  assert.deepEqual(await post('download',''),snapshot)
  const ownerEmail=email, ownerPassword=password, ownerToken=token
  await post('delete-backup','',204)
  await post('download','',404)
  assert.equal(await post('session',''),ownerEmail)
  await post('delete-backup','',204)
  await post('upload',snapshot)

  email='other@example.org'
  await post('code',JSON.stringify({email,purpose:'register'}))
  await post('register')
  token=await post('login')
  await post('download','',404)
  const otherSnapshot=fixture('other')
  await post('upload',otherSnapshot)
  assert.deepEqual(await post('download',''),otherSnapshot)
  await post('delete-backup','',204)
  await post('download','',404)
  email=ownerEmail
  password=ownerPassword
  token=ownerToken
  assert.deepEqual(await post('download',''),snapshot)

  const archivedDatabase=join(folder,'archived.sqlite')
  const archivedKey=join(folder,'archived.key')
  const source=new DatabaseSync(originalDatabase,{readOnly:true})
  try { await backup(source,archivedDatabase) }
  finally { source.close() }
  const archivedPassword=password
  time+=120_000
  await post('code',JSON.stringify({email,purpose:'reset'}))
  password='password-after-archive'
  await post('reset')
  writeFileSync(archivedKey,key,{flag:'wx',mode:0o600})
  await stop(app)
  app=null
  const restoredDatabase=join(folder,'restored.sqlite')
  const restoredKey=join(folder,'restored.key')
  copyFileSync(archivedDatabase,restoredDatabase)
  copyFileSync(archivedKey,restoredKey)
  rmSync(originalDatabase)

  resetRestoredCredentials(restoredDatabase)

  app=await start(restoredDatabase,localKeys(randomBytes(32)))
  token=ownerToken
  await post('session','',401)
  await post('download','',401)
  password=archivedPassword
  await post('login',undefined,400)
  await post('code',JSON.stringify({email,purpose:'reset'}))
  password='password-after-recovery'
  await post('reset')
  token=await post('login')
  await post('download','',400)
  await stop(app)
  app=null
  app=await start(restoredDatabase,localKeys(readFileSync(restoredKey)))
  token=await post('login')
  const downloaded=await post('download','')
  assert.deepEqual(downloaded,snapshot)
  const verifiedPath=join(folder,'downloaded.sqlite')
  writeFileSync(verifiedPath,downloaded)
  const verified=new DatabaseSync(verifiedPath,{readOnly:true})
  try {
    assert.equal(verified.prepare('PRAGMA integrity_check').get().integrity_check,'ok')
    assert.equal(verified.prepare('SELECT summary FROM activity').get().summary,'owner')
  } finally { verified.close() }
  console.log('account recovery, backup deletion and database/key restore passed')
} finally {
  if (app) await stop(app)
  rmSync(folder,{recursive:true,force:true})
}
