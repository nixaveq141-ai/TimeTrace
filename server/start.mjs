import {service} from './service.mjs'
import {readFileSync} from 'node:fs'
import {join} from 'node:path'
import {localKeys} from './local-keys.mjs'
import nodemailer from 'nodemailer'
const env=process.env
for (const name of ['CREDENTIALS_DIRECTORY','SMTP_HOST','SMTP_USER','SMTP_PASS','MAIL_FROM','DATABASE'])
  if (!env[name]) throw Error('Missing '+name)
process.umask(0o077)
const keys=localKeys(readFileSync(join(env.CREDENTIALS_DIRECTORY,'backup-master.key')))
const smtp=nodemailer.createTransport({host:env.SMTP_HOST,port:465,secure:true,
  connectionTimeout:8000,greetingTimeout:8000,socketTimeout:15000,dnsTimeout:5000,
  auth:{user:env.SMTP_USER,pass:env.SMTP_PASS}})
const app=service(env.DATABASE,(to,pin,purpose)=>smtp.sendMail({from:env.MAIL_FROM,to,
  subject:'TimeTrace '+(purpose==='reset'?'重置密码':'注册验证'),text:'验证码 '+pin+'，10 分钟有效。请勿转发。'})
  .catch(()=>{
    console.warn('SMTP delivery failed.')
    throw Error('SMTP unavailable')
  }),keys,
  Date.now,{trustProxy:env.TRUST_LOCAL_PROXY==='1'})
app.listen(8787,'127.0.0.1')

let stopping = false
async function stop() {
  if (stopping) return
  stopping = true
  const deadline = setTimeout(()=>process.exit(1),35_000).unref()
  try { await app.shutdown() }
  catch { process.exitCode = 1 }
  finally {
    smtp.close()
    clearTimeout(deadline)
  }
}
process.on('SIGTERM',stop)
process.on('SIGINT',stop)
