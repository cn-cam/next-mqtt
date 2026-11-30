// Fan-out benchmark: one publisher, N subscribers, every message delivered to
// every subscriber. Usage: node bench-fanout.mjs [subscribers] [messages] [url]
import mqtt from 'mqtt'

const subscribers = Number(process.argv[2] ?? 50)
const messages = Number(process.argv[3] ?? 500)
const url = process.argv[4] ?? 'mqtt://127.0.0.1:11884'
const topic = 'fanout/bench'
const clients = []
let delivered = 0
let expected = subscribers * messages

function connectSubscriber(index) {
  return new Promise((resolve, reject) => {
    const client = mqtt.connect(url, {
      clientId: `fanout-sub-${index}`,
      clean: true,
      reconnectPeriod: 0,
      connectTimeout: 10000,
    })
    clients.push(client)
    client.on('error', reject)
    client.on('message', () => {
      delivered++
      if (delivered >= expected) finish()
    })
    client.on('connect', () => {
      client.subscribe(topic, { qos: 0 }, (error) => error ? reject(error) : resolve())
    })
  })
}

const started = Date.now()
let finished = false
let resolveFinished
const finishedPromise = new Promise(resolve => { resolveFinished = resolve })

function finish() {
  if (finished) return
  finished = true
  resolveFinished()
}

const publisher = await new Promise((resolve, reject) => {
  const client = mqtt.connect(url, {
    clientId: 'fanout-pub',
    clean: true,
    reconnectPeriod: 0,
    connectTimeout: 10000,
  })
  client.once('connect', () => resolve(client))
  client.once('error', reject)
})

await Promise.all(Array.from({ length: subscribers }, (_, i) => connectSubscriber(i)))

const publishStarted = Date.now()
for (let i = 0; i < messages; i++) {
  publisher.publish(topic, 'x'.repeat(64), { qos: 0 })
}
const publishDone = Date.now()

const timeout = setTimeout(() => finish(), 60000)
await finishedPromise
clearTimeout(timeout)

const elapsed = (Date.now() - started) / 1000
const deliveryElapsed = (Date.now() - publishStarted) / 1000
console.log(JSON.stringify({
  subscribers,
  messages,
  delivered,
  expected,
  publishSeconds: (publishDone - publishStarted) / 1000,
  publishRate: messages / Math.max((publishDone - publishStarted) / 1000, 0.001),
  deliverySeconds: deliveryElapsed,
  deliveryRate: delivered / Math.max(deliveryElapsed, 0.001),
}))

publisher.end(true)
for (const client of clients) client.end(true)
process.exit(delivered >= expected ? 0 : 1)
