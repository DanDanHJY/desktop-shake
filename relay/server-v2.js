const { once } = require('node:events');
const { readFileSync } = require('node:fs');
const { WebSocket, WebSocketServer } = require('ws');
const { openStore, RequestError } = require('./store-v2');

function parse(data, binary) {
  let msg;
  try { if (!binary) msg = JSON.parse(data.toString()); } catch {}
  if (!msg || typeof msg.type !== 'string') throw new RequestError('消息格式错误');
  const validCode = value => typeof value === 'string' && /^[A-Za-z0-9_-]{43}$/.test(value);
  switch (msg.type) {
    case 'register':
      if (typeof msg.name !== 'string' || !msg.name.trim() || [...msg.name].length > 16 ||
          /[\p{Cc}\p{Cs}]/u.test(msg.name) || !Number.isInteger(msg.avatar) || msg.avatar < 0 || msg.avatar > 5) {
        throw new RequestError('昵称或头像无效');
      }
      msg.name = msg.name.trim();
      break;
    case 'recover':
      if (!validCode(msg.code)) throw new RequestError('恢复码无效');
      break;
    case 'login':
      if (!validCode(msg.token)) throw new RequestError('登录已失效，请重新登录', true);
      break;
    case 'add':
      if (typeof msg.code !== 'string' || !/^[A-Za-z0-9_-]{22}$/.test(msg.code)) throw new RequestError('邀请码无效');
      break;
    case 'poke': case 'remove':
      if (typeof msg.id !== 'string' || msg.id.length !== 36) throw new RequestError('好友编号无效');
      break;
    case 'invite': case 'logout': break;
    default: throw new RequestError('未知消息类型');
  }
  return msg;
}

function send(ws, event) {
  if (ws.readyState !== WebSocket.OPEN) return;
  const text = JSON.stringify(event);
  if (ws.bufferedAmount > 262144 || Buffer.byteLength(text) >= 65536) return ws.terminate();
  ws.send(text);
}

async function startV2({ host = '127.0.0.1', port = 8766, databaseUrl, filename, ca,
  now = Date.now, heartbeatMs = 30000 } = {}) {
  if (!databaseUrl && !['127.0.0.1', '::1'].includes(host)) throw new Error('SQLite requires a loopback host');
  const store = await openStore({ databaseUrl, filename, ca });
  const online = new Map();
  const server = require('node:http').createServer((req, res) => {
    const healthy = req.method === 'GET' && req.url === '/health';
    res.writeHead(healthy ? 200 : 404, { 'Content-Type': 'text/plain', 'Cache-Control': 'no-store' });
    res.end(healthy ? 'ok' : '');
  });
  const wss = new WebSocketServer({ server, path: '/v2', maxPayload: 4096,
    verifyClient: ({ origin }) => !origin && wss.clients.size < 256 });
  try {
    server.listen(port, host);
    await once(server, 'listening');
  } catch (error) { await store.close(); throw error; }
  const registrations = [];

  function active(user) {
    return user ? [...user.sockets].filter(ws => ws.expires > now() && ws.readyState === WebSocket.OPEN) : [];
  }
  function state(user, peers = active(user)) {
    if (!peers.length) return;
    const friends = [...user.friends.values()].map(f => ({ ...f, online: active(online.get(f.id)).length > 0 }));
    for (const ws of peers) send(ws, { type: 'state', me: user.me, friends });
  }
  function presence(user) {
    for (const id of user.friends.keys()) state(online.get(id));
  }
  function detach(ws) {
    const user = ws.user;
    if (!user) return;
    ws.user = ws.digest = ws.expires = undefined;
    user.sockets.delete(ws);
    if (!user.sockets.size) {
      online.delete(user.me.id);
      presence(user);
    }
  }
  function expire(ws) {
    if (ws.user && ws.expires <= now()) {
      detach(ws);
      send(ws, { type: 'error', message: '登录已过期', invalidSession: true });
      return true;
    }
    return false;
  }
  async function handle(ws, data, binary) {
    if (ws.readyState !== WebSocket.OPEN || expire(ws)) return;
    const msg = parse(data, binary);
    let user = ws.user;
    if (!user) {
      if (!['register', 'login', 'recover'].includes(msg.type)) throw new RequestError('请先登录');
      if (++ws.attempts > 10) throw new RequestError('登录尝试过多，请稍后重试');
      if (msg.type === 'register') {
        while (registrations.length && registrations[0] <= now() - 60000) registrations.shift();
        if (registrations.length >= 10) throw new RequestError('注册人数较多，请稍后重试');
      }
      const { token, recovery, digest, me, expires } = await store.authenticate(msg, now());
      if (msg.type === 'register') registrations.push(now());
      user = online.get(me.id);
      const first = !active(user).length;
      if (!user) {
        const friends = new Map((await store.list(me.id)).map(f => [f.id, f]));
        user = { me, friends, sockets: new Set(), nextPoke: 0, nextInvite: 0 };
      }
      if (ws.readyState !== WebSocket.OPEN) return;
      online.set(me.id, user);
      user.sockets.add(ws);
      Object.assign(ws, { user, digest, expires });
      send(ws, { type: 'auth', token, recovery });
      state(user, [ws]);
      if (first) presence(user);
      return;
    }
    const id = user.me.id;
    switch (msg.type) {
      case 'logout': {
        const digest = ws.digest;
        await store.revoke(digest);
        for (const peer of user.sockets) {
          if (peer.digest === digest) {
            detach(peer);
            send(peer, { type: 'logout' });
          }
        }
        break;
      }
      case 'invite':
        if (now() < user.nextInvite) throw new RequestError('邀请码生成过于频繁');
        user.nextInvite = now() + 1000;
        send(ws, { type: 'invite', code: await store.invite(id, now()) });
        break;
      case 'add': {
        const profile = await store.add(id, msg.code, now());
        const friend = online.get(profile.id);
        user.friends.set(profile.id, profile);
        friend?.friends.set(id, user.me);
        state(user);
        state(friend);
        break;
      }
      case 'remove': {
        if (!user.friends.has(msg.id)) throw new RequestError('对方不是好友');
        await store.remove(id, msg.id);
        const friend = online.get(msg.id);
        user.friends.delete(msg.id);
        friend?.friends.delete(id);
        state(user);
        state(friend);
        break;
      }
      case 'poke': {
        if (id === msg.id || !user.friends.has(msg.id)) throw new RequestError('只能戳好友');
        const peers = active(online.get(msg.id));
        if (!peers.length) throw new RequestError('好友不在线');
        if (now() < user.nextPoke) throw new RequestError('操作过于频繁');
        user.nextPoke = now() + 1000;
        for (const peer of peers) send(peer, { type: 'poke', from: user.me });
        break;
      }
      default: throw new RequestError('请先退出当前账号');
    }
  }

  // Serialize database writes with presence changes and deliveries, including disconnects.
  let queue = Promise.resolve(), pending = 0;
  function enqueue(work, ws) {
    pending++;
    queue = queue.then(work).catch(error => {
      const known = error instanceof RequestError;
      if (!known) console.error('V2 operation failed');
      if (ws) send(ws, { type: 'error', message: known ? error.message : '服务暂不可用',
        ...(known && error.invalidSession && { invalidSession: true }) });
    }).finally(() => pending--);
  }
  wss.on('connection', ws => {
    ws.alive = true;
    ws.attempts = 0;
    let start = now(), count = 0;
    ws.on('error', () => ws.terminate());
    ws.on('pong', () => { ws.alive = true; });
    ws.on('close', () => enqueue(() => detach(ws)));
    ws.on('message', (data, binary) => {
      if (now() - start >= 10000) { start = now(); count = ws.attempts = 0; }
      if (++count > 30 || pending >= 512) return ws.terminate();
      enqueue(() => handle(ws, data, binary), ws);
    });
  });
  let pruneAt = 0;
  const heartbeat = setInterval(() => {
    for (const ws of wss.clients) {
      if (!ws.alive) ws.terminate();
      else { ws.alive = false; ws.ping(); }
    }
    enqueue(async () => {
      for (const ws of wss.clients) expire(ws);
      if (now() >= pruneAt) {
        pruneAt = now() + 600000;
        await store.prune(now());
      }
    });
  }, heartbeatMs);
  return {
    port: wss.address().port,
    async close() {
      clearInterval(heartbeat);
      for (const ws of wss.clients) ws.terminate();
      await new Promise(resolve => wss.close(resolve));
      await new Promise(resolve => server.close(resolve));
      await queue;
      await store.close();
    },
  };
}

function startupHint(error) {
  switch (error && error.code) {
    case 'HEELO_DB_MISSING': return '缺少 DATABASE_URL，请在 Render Environment 中配置。';
    case 'HEELO_DB_URL': case 'ERR_INVALID_URL':
      return 'DATABASE_URL 格式无效，请检查 Session pooler URI 和密码编码。';
    case 'HEELO_DB_OPTIONS': return 'DATABASE_URL 包含不支持的参数，仅支持 sslmode=require 或 verify-full。';
    case '28P01': case '28000': return '数据库认证失败，请检查 Session pooler 用户名及数据库密码。';
    case '42501': return '数据库角色权限不足，无法初始化私有架构。';
    case 'ENOTFOUND': case 'EAI_AGAIN': case 'ENETUNREACH': case 'ECONNREFUSED': case 'ETIMEDOUT':
      return '无法连接数据库，请确认项目可用且使用 Session pooler（端口 5432）。';
    case 'SELF_SIGNED_CERT_IN_CHAIN': case 'DEPTH_ZERO_SELF_SIGNED_CERT':
    case 'UNABLE_TO_GET_ISSUER_CERT_LOCALLY': case 'UNABLE_TO_VERIFY_LEAF_SIGNATURE':
    case 'ERR_TLS_CERT_ALTNAME_INVALID': case 'CERT_HAS_EXPIRED':
      return '数据库 TLS 验证失败，请检查连接域名及受信任的 CA 配置。';
    case 'EADDRINUSE': return '监听端口已被占用。';
    case 'ERR_SOCKET_BAD_PORT': return '监听端口无效。';
    case 'ENOENT': return '无法读取启动所需文件，请检查 PG_CA_FILE 或本地数据库路径。';
    default:
      if (error instanceof URIError) return 'DATABASE_URL 中的用户名、密码或库名编码无效。';
      return '请检查数据库项目状态、Session pooler 和端口配置。';
  }
}

if (require.main === module) {
  const { DATABASE_URL, PG_CA_FILE, HOST, PORT } = process.env;
  Promise.resolve().then(() => {
    const databaseUrl = DATABASE_URL?.trim();
    if (!databaseUrl && HOST && !['127.0.0.1', '::1'].includes(HOST)) {
      throw Object.assign(new Error('Missing DATABASE_URL'), { code: 'HEELO_DB_MISSING' });
    }
    return startV2({ databaseUrl, host: HOST, port: Number(PORT || 8766),
      ca: databaseUrl && PG_CA_FILE ? readFileSync(PG_CA_FILE, 'utf8') : undefined });
  }).then(({ port }) => console.log(`V2 listening on ${HOST || '127.0.0.1'}:${port}/v2`))
    .catch(error => { console.error('V2 启动失败：' + startupHint(error)); process.exitCode = 1; });
}

module.exports = { startV2 };
