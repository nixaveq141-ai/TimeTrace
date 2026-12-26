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
const smtp=nodemailer.createTransport({host:env.SMTP_HOST,port:465,secure:true,auth:{user:env.SMTP_USER,pass:env.SMTP_PASS}})
await smtp.verify()
service(env.DATABASE,(to,pin,purpose)=>smtp.sendMail({from:env.MAIL_FROM,to,
  subject:'TimeTrace '+(purpose==='reset'?'重置密码':'注册验证'),text:'验证码 '+pin+'，10 分钟有效。请勿转发。'}),keys)
  .listen(8787,'127.0.0.1')
