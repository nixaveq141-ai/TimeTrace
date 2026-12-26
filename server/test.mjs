import {service} from './service.mjs'
import assert from 'node:assert/strict'
import {randomBytes} from 'node:crypto'
import {mkdtempSync,rmSync} from 'node:fs'
import {tmpdir} from 'node:os'
import {join} from 'node:path'
import {localKeys} from './local-keys.mjs'
let code,token=''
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
async function start() {
  const server=service(join(folder,'test.sqlite'),(_,pin)=>{code=pin},keys)
  server.listen(0,'127.0.0.1')
  await new Promise(resolve=>server.once('listening',resolve))
  return server
}
const stop = app => new Promise((resolve,reject)=>app.close(error=>error ? reject(error) : resolve()))
let app=await start()
const email='test@example.org'
let password='five5'
async function post(route,body,expected=200){
  const r=await fetch('http://127.0.0.1:'+app.address().port+'/'+route,{method:'POST',headers:{Authorization:'Bearer '+token},
    body:body??JSON.stringify({email,password,code})})
  assert.equal(r.status,expected,route)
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
  await post('code',JSON.stringify({email,purpose:'reset'}))
  password='new-test-password'
  await post('reset')
  await post('session','',401)
  await post('download','',401)
  token=await post('login')
  assert.equal(await post('download',''),snapshot)
  console.log('account recovery passed')
} finally {
  await stop(app)
  rmSync(folder,{recursive:true,force:true})
}
