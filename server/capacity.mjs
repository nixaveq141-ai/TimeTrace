import {service} from './service.mjs'
import {localKeys} from './local-keys.mjs'
import {createHash, randomBytes} from 'node:crypto'
import {DatabaseSync} from 'node:sqlite'
import {mkdtempSync, rmSync} from 'node:fs'
import {tmpdir} from 'node:os'
import {join} from 'node:path'
import {monitorEventLoopDelay, performance} from 'node:perf_hooks'
import assert from 'node:assert/strict'

const folder = mkdtempSync(join(tmpdir(), 'timetrace-capacity-'))
const path = join(folder, 'server.sqlite')
const keys = localKeys(randomBytes(32))
const app = service(path, () => {}, keys)
const authorization = 'Bearer capacity-test'
const id = 'capacity'
const db = new DatabaseSync(path)
db.prepare('INSERT INTO users VALUES(?,?,?,?,?)').run(id, 'capacity@example.org', 'salt', Buffer.alloc(32), keys.create(id))
db.prepare('INSERT INTO sessions VALUES(?,?,?)').run(createHash('sha256').update(authorization).digest('hex'), id, 'salt')
db.close()
const snapshot = Buffer.alloc(256 * 1024 ** 2)
snapshot.write('SQLite format 3\0')
await new Promise(resolve => app.listen(0, '127.0.0.1', resolve))
const base = 'http://127.0.0.1:' + app.address().port
const delays = monitorEventLoopDelay({resolution: 10})
const latency = []
let probe = Promise.resolve()
let timer
const post = (route, body) => fetch(base + route, {method: 'POST', headers: {authorization}, body,
  signal: AbortSignal.timeout(120_000)})
try {
  delays.enable()
  timer = setInterval(() => {
    const started = performance.now()
    probe = probe.then(async () => {
      const response = await post('/session')
      assert.equal(response.status, 200)
      await response.text()
      latency.push(performance.now() - started)
    })
  }, 50)
  const started = performance.now()
  const upload = await post('/upload', snapshot)
  assert.equal(upload.status, 200)
  await upload.text()
  const uploaded = performance.now()
  const download = await post('/download')
  assert.equal(download.status, 200)
  let downloaded = 0
  for await (const chunk of download.body) downloaded += chunk.length
  assert.equal(downloaded, snapshot.length)
  clearInterval(timer)
  await probe
  console.log(JSON.stringify({
    sizeMiB: snapshot.length / 1024 ** 2,
    peakRssMiB: Math.round(process.resourceUsage().maxRSS / 1024),
    uploadMs: Math.round(uploaded - started),
    downloadMs: Math.round(performance.now() - uploaded),
    maxEventLoopDelayMs: Math.round(delays.max / 1e6),
    maxSessionMs: Math.round(Math.max(0, ...latency)),
    sessionProbes: latency.length
  }))
} finally {
  clearInterval(timer)
  delays.disable()
  await new Promise(resolve => app.close(resolve))
  rmSync(folder, {recursive: true, force: true})
}
