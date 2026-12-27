const assert = require('node:assert/strict');
const { once } = require('node:events');
const { randomUUID } = require('node:crypto');
const { join } = require('node:path');
const { readFileSync, rmSync } = require('node:fs');
const { test } = require('node:test');
const { WebSocket } = require('ws');
const { startV2 } = require('./server-v2');
const { postgresOptions, openStore } = require('./store-v2');

async function fixture(t, options = {}) {
  let time = Date.now();
  const start = () => startV2({ port: 0, filename: ':memory:', now: () => time, ...options });
  let relay = await start();
  t.after(() => relay.close());
  async function connect(config) {
    const ws = new WebSocket(`ws://127.0.0.1:${relay.port}/v2`, config);
    const messages = [];
    ws.on('message', data => messages.push(JSON.parse(data)));
    await once(ws, 'open');
    const send = msg => ws.send(JSON.stringify(msg));
    async function next(type) {
      if (!messages.length) await once(ws, 'message', { signal: AbortSignal.timeout(2000) });
      const msg = messages.shift();
      assert.equal(msg.type, type);
      if (type === 'error') assert.match(msg.message, /[\u4e00-\u9fff]/);
      return msg;
    }
    async function auth(msg) {
      send(msg);
      const credentials = await next('auth');
      const state = await next('state');
      return { ...credentials, me: state.me, friends: state.friends };
    }
    return { ws, send, next, auth, register: name => auth({ type: 'register', name, avatar: 5 }) };
  }
  return { connect, advance(ms) { time += ms; }, async restart() { await relay.close(); relay = await start(); } };
}

test('health is available without exposing account data', async t => {
  const relay = await startV2({ port: 0, filename: ':memory:' });
  t.after(() => relay.close());
  const base = `http://127.0.0.1:${relay.port}`;
  const health = await fetch(base + '/health');
  assert.equal(health.status, 200);
  assert.equal(await health.text(), 'ok');
  assert.equal((await fetch(base + '/v2')).status, 404);
});

test('registration budget is shared across sockets and resets after one minute', async t => {
  const { connect, advance } = await fixture(t);
  for (let i = 0; i < 10; i++) await (await connect()).register('测试');
  const peer = await connect();
  peer.send({ type: 'register', name: '新用户', avatar: 1 });
  assert.match((await peer.next('error')).message, /注册/);
  advance(60000);
  await peer.register('新用户');
});

test('Supabase uses its public root without disabling TLS checks or changing other providers', () => {
  const url = 'postgresql://user:example@aws-0-test.pooler.supabase.com:5432/postgres';
  const { ssl } = postgresOptions(url);
  assert.equal(ssl.rejectUnauthorized, true);
  const cert = new (require('node:crypto').X509Certificate)(ssl.ca.at(-1));
  assert.equal(cert.ca, true);
  assert.equal(cert.fingerprint256, '80:70:25:AD:50:D4:ED:21:9D:2C:9C:7D:29:9C:00:4F:82:4E:B0:0C:F7:F6:5A:FE:F6:07:D0:7B:72:E6:CA:FA');
  assert.equal(postgresOptions(url, 'custom').ssl.ca, 'custom');
  assert.equal(postgresOptions(url.replace('.com', '.com.example.org')).ssl.ca, undefined);
});

test('SQLite is loopback-only; PG URL cannot weaken certificate validation', async () => {
  for (const host of ['0.0.0.0', '::', 'example.org']) await assert.rejects(startV2({ host, port: 0 }), /loopback/);
  const url = 'postgresql://role:p%40ss@db.example.org:5432/postgres';
  const options = postgresOptions(url + '?sslmode=require', 'root');
  assert.deepEqual(options.ssl, { rejectUnauthorized: true, ca: 'root' });
  assert.equal(options.password, 'p@ss');
  assert.throws(() => postgresOptions(url + '?sslmode=no-verify'));
});

test('invalid requests and authentication can be retried; reusable recovery and scoped logout', async t => {
  const { connect, advance } = await fixture(t);
  const a = await connect(), b = await connect(), c = await connect();
  for (const request of ['{', Buffer.from('hello'), ...[
    { type: 'register', name: ' ', avatar: 0 }, { type: 'register', name: 'a'.repeat(17), avatar: 1 },
    { type: 'register', name: 'A', avatar: 6 }, { type: 'register', name: 'A', avatar: 1.1 },
    { type: 'invite' }, { type: 'recover', code: 'x'.repeat(43) },
  ].map(value => JSON.stringify(value))]) {
    a.ws.send(request);
    await a.next('error');
  }
  a.send({ type: 'login', token: 'bad' });
  assert.equal((await a.next('error')).invalidSession, true);
  const user = await a.register('昵称');
  assert.equal(typeof user.me.id, 'string');
  assert.match(user.recovery, /^[\w-]{43}$/);
  assert.notEqual(user.recovery, user.token);
  const login = { type: 'login', token: user.token };
  const recover = { type: 'recover', code: user.recovery };
  const copy = await b.auth(login);
  assert.equal(copy.token, user.token);
  assert.ok(!('recovery' in copy));
  const newSession = await c.auth(recover);
  assert.ok(!('recovery' in newSession));
  assert.notEqual(newSession.token, user.token);
  a.send({ type: 'logout' });
  await a.next('logout');
  await b.next('logout');
  b.send(login);
  assert.equal((await b.next('error')).invalidSession, true);
  assert.deepEqual((await b.auth(recover)).me, user.me);
  c.send({ type: 'invite' });
  await c.next('invite');
  advance(30 * 86400000);
  c.send({ type: 'invite' });
  assert.equal((await c.next('error')).invalidSession, true);
  a.send({ type: 'login', token: newSession.token });
  assert.equal((await a.next('error')).invalidSession, true);
});

test('single-use invite, targeted delivery, last-device presence and mutual removal', async t => {
  const { connect, advance } = await fixture(t);
  const a = await connect(), b = await connect(), c = await connect(), device = await connect();
  const alice = await a.register('甲'), bob = await b.register('乙'), third = await c.register('丙');
  for (const id of [alice.me.id, third.me.id]) {
    a.send({ type: 'poke', id });
    await a.next('error');
  }
  a.send({ type: 'invite' });
  const add = { type: 'add', code: (await a.next('invite')).code };
  a.send(add);
  await a.next('error');
  b.send(add);
  assert.deepEqual((await b.next('state')).friends, [{ ...alice.me, online: true }]);
  assert.deepEqual((await a.next('state')).friends, [{ ...bob.me, online: true }]);
  c.send(add);
  await c.next('error');
  await device.auth({ type: 'recover', code: bob.recovery });
  const poke = { type: 'poke', id: bob.me.id };
  a.send(poke);
  for (const client of [b, device]) assert.deepEqual(await client.next('poke'), { type: 'poke', from: alice.me });
  a.send(poke);
  await a.next('error');
  c.send({ type: 'invite' });
  await c.next('invite');
  b.send({ type: 'logout' });
  await b.next('logout');
  advance(1000);
  a.send(poke);
  await device.next('poke');
  device.ws.close();
  assert.equal((await a.next('state')).friends[0].online, false);
  a.send(poke);
  await a.next('error');
  await b.auth({ type: 'recover', code: bob.recovery });
  assert.equal((await a.next('state')).friends[0].online, true);
  b.send({ type: 'remove', id: alice.me.id });
  for (const client of [a, b]) assert.deepEqual((await client.next('state')).friends, []);
  advance(1000);
  a.send(poke);
  await a.next('error');
});

test('restart preserves accounts, invites and friendships, not raw secrets; expiry at 10 minutes', async t => {
  const filename = join(__dirname, '.data', `${randomUUID()}.sqlite`);
  const { connect, restart, advance } = await fixture(t, { filename });
  t.after(() => rmSync(filename, { force: true }));
  let a = await connect();
  const alice = await a.register('甲');
  a.send({ type: 'invite' });
  const expired = (await a.next('invite')).code;
  advance(600000);
  a.send({ type: 'invite' });
  const code = (await a.next('invite')).code;
  await restart();
  const file = readFileSync(filename);
  for (const value of [alice.token, alice.recovery, code]) assert.ok(!file.includes(value));
  const b = await connect();
  const bob = await b.register('乙');
  b.send({ type: 'add', code: expired });
  await b.next('error');
  b.send({ type: 'add', code });
  assert.deepEqual((await b.next('state')).friends, [{ ...alice.me, online: false }]);
  await restart();
  a = await connect();
  const restored = await a.auth({ type: 'login', token: alice.token });
  assert.deepEqual(restored.me, alice.me);
  assert.deepEqual(restored.friends, [{ ...bob.me, online: false }]);
});

test('friend cap applies to both ends and bounds UTF-8 state', async t => {
  const store = await openStore({ filename: ':memory:' });
  t.after(() => store.close());
  const register = async () => (await store.authenticate({ type: 'register', name: '🐈'.repeat(16), avatar: 0 }, 1)).me;
  const me = await register();
  for (let i = 0; i < 100; i++) await store.add(me.id, await store.invite((await register()).id, 1), 1);
  const other = await register();
  for (const [a, b] of [[me, other], [other, me]]) await assert.rejects(store.add(a.id, await store.invite(b.id, 1), 1), /上限/);
  const friends = (await store.list(me.id)).map(f => ({ ...f, online: false }));
  assert.equal(friends.length, 100);
  assert.ok(Buffer.byteLength(JSON.stringify({ type: 'state', me, friends })) < 65536);
});

test('rejects browser origins and disconnects oversized or flooding peers', { timeout: 3000 }, async t => {
  const { connect } = await fixture(t);
  await assert.rejects(connect({ origin: 'https://example.invalid' }), /401/);
  const big = await connect(), flood = await connect();
  const closed = once(big.ws, 'close');
  big.ws.send('x'.repeat(4097));
  assert.equal((await closed)[0], 1009);
  const disconnected = once(flood.ws, 'close');
  for (let i = 0; i < 31; i++) flood.send({ type: 'invite' });
  await disconnected;
});

test('heartbeat terminates a peer missing pong', { timeout: 3000 }, async t => {
  const { connect } = await fixture(t, { heartbeatMs: 50 });
  const { ws } = await connect({ autoPong: false });
  await once(ws, 'close');
});
