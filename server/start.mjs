import {service} from './service.mjs'
import {KMSClient,GenerateDataKeyWithoutPlaintextCommand,DecryptCommand} from '@aws-sdk/client-kms'
import nodemailer from 'nodemailer'
const env=process.env
for (const name of ['KMS_KEY','AWS_REGION','SMTP_HOST','SMTP_USER','SMTP_PASS','MAIL_FROM','DATABASE'])
  if (!env[name]) throw Error('Missing '+name)
process.umask(0o077)
const kms=new KMSClient({})
const options=id=>({KeyId:env.KMS_KEY,EncryptionContext:{TimeTrace:id}})
const smtp=nodemailer.createTransport({host:env.SMTP_HOST,port:465,secure:true,auth:{user:env.SMTP_USER,pass:env.SMTP_PASS}})
await smtp.verify()
service(env.DATABASE,(to,pin,purpose)=>smtp.sendMail({from:env.MAIL_FROM,to,
  subject:'TimeTrace '+(purpose==='reset'?'重置密码':'注册验证'),text:'验证码 '+pin+'，10 分钟有效。请勿转发。'}),{
  async create(id) {return (await kms.send(new GenerateDataKeyWithoutPlaintextCommand({...options(id),KeySpec:'AES_256'}))).CiphertextBlob},
  async open(id,CiphertextBlob) {return (await kms.send(new DecryptCommand({...options(id),CiphertextBlob}))).Plaintext}
}).listen(8787,'127.0.0.1')
