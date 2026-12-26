import {service} from './service.mjs'
import assert from 'node:assert/strict'
import {randomBytes} from 'node:crypto'
import {backup,DatabaseSync} from 'node:sqlite'
import {copyFileSync,mkdtempSync,readFileSync,rmSync,writeFileSync} from 'node:fs'
import {tmpdir} from 'node:os'
import {join} from 'node:path'
import {localKeys} from './local-keys.mjs'
let code,token='',sent=0,time=Date.now()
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
  const server=service(database,(_,pin)=>{code=pin; sent++},activeKeys,()=>time)
  server.listen(0,'127.0.0.1')
  await new Promise(resolve=>server.once('listening',resolve))
  return server
}
const stop = app => new Promise((resolve,reject)=>app.close(error=>error ? reject(error) : resolve()))
let app=await start()
let email='test@example.org'
let password='five5'
async function post(route,body,expected=200){
  const r=await fetch('http://127.0.0.1:'+app.address().port+'/'+route,{method:'POST',headers:{Authorization:'Bearer '+token},
    body:body??JSON.stringify({email,password,code})})
  assert.equal(r.status,expected,route)
  if (expected===429) assert.equal(r.headers.get('retry-after'),'1')
  return r.text()
}
try {
  await post('code',JSON.stringify({email,purpose:'register'}))
  await post('register',undefined,400)
  password='six123'
  await post('register')
  token=await post('login')
  const snapshot='SQLite format 3\0test'
  await post('upload',snapshot)
  await stop(app)
  app=await start()
  assert.equal(await post('session',''),email)
  assert.equal(await post('download',''),snapshot)
  await post('logout','',204)
  await post('session','',401)
  token=await post('login')
  time+=119_000
  await post('code',JSON.stringify({email,purpose:'reset'}),429)
  assert.equal(sent,1)
  time+=1000
  await post('code',JSON.stringify({email,purpose:'reset'}))
  assert.equal(sent,2)
  password='new-test-password'
  await post('reset')
  await post('session','',401)
  await post('download','',401)
  token=await post('login')
  assert.equal(await post('download',''),snapshot)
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
  await post('delete-backup','',204)
  await post('download','',404)
  email=ownerEmail
  password=ownerPassword
  token=ownerToken
  assert.equal(await post('download',''),snapshot)

  const archivedDatabase=join(folder,'archived.sqlite')
  const archivedKey=join(folder,'archived.key')
  const source=new DatabaseSync(originalDatabase,{readOnly:true})
  try { await backup(source,archivedDatabase) }
  finally { source.close() }
  writeFileSync(archivedKey,key,{flag:'wx',mode:0o600})
  await stop(app)
  app=null
  const restoredDatabase=join(folder,'restored.sqlite')
  const restoredKey=join(folder,'restored.key')
  copyFileSync(archivedDatabase,restoredDatabase)
  copyFileSync(archivedKey,restoredKey)
  rmSync(originalDatabase)

  const restored=new DatabaseSync(restoredDatabase)
  try {
    assert.equal(restored.prepare('PRAGMA integrity_check').get().integrity_check,'ok')
    restored.exec('DELETE FROM sessions')
  } finally { restored.close() }

  app=await start(restoredDatabase,localKeys(randomBytes(32)))
  token=await post('login')
  await post('download','',400)
  await stop(app)
  app=null
  app=await start(restoredDatabase,localKeys(readFileSync(restoredKey)))
  token=await post('login')
  assert.equal(await post('download',''),snapshot)
  console.log('account recovery, backup deletion and database/key restore passed')
} finally {
  if (app) await stop(app)
  rmSync(folder,{recursive:true,force:true})
}
