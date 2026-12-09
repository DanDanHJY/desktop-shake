const assert = require('node:assert/strict');
const { once } = require('node:events');
const { test } = require('node:test');
const { WebSocket } = require('ws');
const { createRelay } = require('./server');

async function withRelay(t, options) {
  const relay = createRelay(options);
  t.after(() => relay.close());
  relay.server.listen(0, '127.0.0.1');
  await once(relay.server, 'listening');
  return `ws://127.0.0.1:${relay.server.address().port}/poke`;
}

async function connect(url) {
  const peer = new WebSocket(url);
  await once(peer, 'open');
  return peer;
}

async function beforePong(peer, act) {
  const received = [];
  function record(body) { received.push(body.toString()); }
  peer.on('message', record);
  try {
    const pong = once(peer, 'pong');
    await act();
    peer.ping();
    await pong;
    return received;
  } finally {
    peer.off('message', record);
  }
}

function messages(peer, count) {
  return new Promise(resolve => {
    const received = [];
    peer.on('message', function onMessage(body) {
      received.push(body.toString());
      if (received.length === count) {
        peer.off('message', onMessage);
        resolve(received);
      }
    });
  });
}

test('broadcasts consecutive pokes to every online peer, including the sender', { timeout: 3000 }, async t => {
  const url = await withRelay(t);
  const first = await connect(url);
  const second = await connect(url);
  const deliveries = [messages(first, 3), messages(second, 3)];
  first.send('poke');
  second.send('poke');
  first.send('poke');
  assert.deepEqual(await Promise.all(deliveries), [['poke', 'poke', 'poke'], ['poke', 'poke', 'poke']]);
});

test('pause blocks broadcast, and a reconnecting peer receives no history', { timeout: 3000 }, async t => {
  let paused = true;
  const url = await withRelay(t, { isPaused: () => paused });
  const first = await connect(url);
  const second = await connect(url);
  const pausedDeliveries = await beforePong(second, async () => {
    const rejected = messages(first, 1);
    first.send('poke');
    assert.deepEqual(await rejected, ['paused']);
  });
  assert.deepEqual(pausedDeliveries, []);
  const stopping = once(second, 'close');
  second.close();
  await stopping;

  paused = false;
  const beforeReconnect = messages(first, 1);
  first.send('poke');
  assert.deepEqual(await beforeReconnect, ['poke']);

  const reconnected = new WebSocket(url);
  const opened = once(reconnected, 'open');
  assert.deepEqual(await beforePong(reconnected, () => opened), []);
  const received = messages(reconnected, 1);
  const sent = messages(first, 1);
  first.send('poke');
  assert.deepEqual(await sent, ['poke']);
  assert.deepEqual(await received, ['poke']);
});

test('closes peers sending non-protocol messages and rejects browser origins', { timeout: 3000 }, async t => {
  const url = await withRelay(t);
  const peer = await connect(url);
  const closed = once(peer, 'close');
  peer.send('unknown');
  assert.equal((await closed)[0], 1008);
  const browser = new WebSocket(url, { origin: 'https://example.invalid' });
  assert.match((await once(browser, 'error'))[0].message, /403/);
});
