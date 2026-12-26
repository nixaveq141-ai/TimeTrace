import {service} from './service.mjs'
import assert from 'node:assert/strict'
import {randomBytes} from 'node:crypto'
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
const app=service(':memory:',(_,pin)=>{code=pin},keys)
app.listen(0,'127.0.0.1')
await new Promise(resolve=>app.once('listening',resolve))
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
  await post('code',JSON.stringify({email,purpose:'reset'}))
  password='new-test-password'
  await post('reset')
  await post('download','',400)
  token=await post('login')
  assert.equal(await post('download',''),snapshot)
  console.log('account recovery passed')
} finally {app.close()}
