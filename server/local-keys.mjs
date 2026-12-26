import { createCipheriv, createDecipheriv, randomBytes } from 'node:crypto'

export function localKeys(masterKey) {
  if (!Buffer.isBuffer(masterKey) || masterKey.length !== 32)
    throw Error('Backup master key must contain exactly 32 binary bytes')

  const context = id => Buffer.from('TimeTrace backup key v1:' + id)
  return {
    create(id) {
      const key = randomBytes(32)
      try {
        const iv = randomBytes(12)
        const cipher = createCipheriv('aes-256-gcm', masterKey, iv)
        cipher.setAAD(context(id))
        const data = Buffer.concat([cipher.update(key), cipher.final()])
        return Buffer.concat([Buffer.from([1]), iv, cipher.getAuthTag(), data])
      } finally {
        key.fill(0)
      }
    },
    open(id, wrappedKey) {
      const wrapped = Buffer.from(wrappedKey)
      if (wrapped.length !== 61 || wrapped[0] !== 1)
        throw Error('Unsupported wrapped backup key')
      const cipher = createDecipheriv('aes-256-gcm', masterKey, wrapped.subarray(1, 13))
      cipher.setAAD(context(id))
      cipher.setAuthTag(wrapped.subarray(13, 29))
      const key = cipher.update(wrapped.subarray(29))
      try {
        cipher.final()
        return key
      } catch (error) {
        key.fill(0)
        throw error
      }
    }
  }
}
