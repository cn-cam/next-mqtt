// Mixed routing benchmark: many subscribers on one wildcard filter and several
// publishers, so every publish fans out to every subscriber.
// Usage: node bench-mixed.mjs [subscribers] [publishers] [messages] [url]
import mqtt from 'mqtt'

const subscribers = Number(process.argv[2] ?? 20)
const publishers = Number(process.argv[3] ?? 5)
const messages = Number(process.argv[4] ?? 300)
const url = process.argv[5] ?? 'mqtt://127.0.0.1:11884'
const topic = 'mix/#'
const expected = subscribers * publishers * messages

const clients = []
let delivered = 0
let finished = false
let resolveFinished
const finishedPromise = new Promise((resolve) => { resolveFinished = resolve })

function finish() {
  if (finished) return
  finished = true
  resolveFinished()
}

function connect(options) {
  return new Promise((resolve, reject) => {
    const client = mqtt.connect(url, { reconnectPeriod: 0, connectTimeout: 10000, ...options })
    clients.push(client)
    client.once('connect', () => resolve(client))
    client.once('error', reject)
  })
}

function subscribe(client) {
  return new Promise((resolve, reject) => {
    client.subscribe(topic, { qos: 0 }, (error) => error ? reject(error) : resolve())
  })
}

async function main() {
  for (let i = 0; i < subscribers; i++) {
    const client = await connect({ clientId: `mix-sub-${i}`, clean: true })
    client.on('message', () => {
      delivered++
      if (delivered >= expected) finish()
    })
    await subscribe(client)
  }

  const started = Date.now()
  const pubs = []

  for (let i = 0; i < publishers; i++) {
    pubs.push(await connect({ clientId: `mix-pub-${i}`, clean: true }))
  }

  await Promise.all(pubs.map((client, index) => new Promise((resolve) => {
    let sent = 0
    for (let i = 0; i < messages; i++) {
      client.publish(`mix/p${index}`, 'x'.repeat(64), { qos: 0 }, () => {
        if (++sent === messages) resolve()
      })
    }
  })))

  const timeout = setTimeout(finish, 30000)
  await finishedPromise
  clearTimeout(timeout)
  const seconds = (Date.now() - started) / 1000

  console.log(JSON.stringify({
    subscribers,
    publishers,
    messages,
    delivered,
    expected,
    seconds,
    deliveryRate: Math.round(delivered / Math.max(seconds, 0.001)),
  }))

  for (const client of clients) client.end(true)
  process.exit(delivered >= expected ? 0 : 1)
}

main().catch((error) => {
  console.error(error)
  process.exit(1)
})
