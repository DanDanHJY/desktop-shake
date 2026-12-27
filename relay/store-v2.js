const { createHash, randomBytes, randomUUID } = require('node:crypto');
const { mkdirSync, readFileSync } = require('node:fs');
const { dirname, join } = require('node:path');

const SESSION_MS = 30 * 86400000;
const INVITE_MS = 600000;
const MAX_FRIENDS = 100;
const secret = () => randomBytes(32).toString('base64url');
const hash = value => createHash('sha256').update(value).digest('hex');

class RequestError extends Error {
  constructor(message, invalidSession = false) {
    super(message);
    this.invalidSession = invalidSession;
  }
}

function postgresOptions(url, ca) {
  let uri;
  try { uri = new URL(url); }
  catch { throw Object.assign(new Error('Invalid DATABASE_URL'), { code: 'HEELO_DB_URL' }); }
  if (!['postgres:', 'postgresql:'].includes(uri.protocol) || !uri.hostname ||
      !uri.username || !uri.password || uri.pathname.length < 2 || uri.hash) {
    throw Object.assign(new Error('Invalid DATABASE_URL'), { code: 'HEELO_DB_URL' });
  }
  for (const [key, value] of uri.searchParams) {
    if (key !== 'sslmode' || !['require', 'verify-full'].includes(value)) {
      throw Object.assign(new Error('Unsupported DATABASE_URL parameter'), { code: 'HEELO_DB_OPTIONS' });
    }
  }
  if (ca === undefined && /\.(pooler\.supabase\.com|supabase\.co)$/i.test(uri.hostname)) {
    ca = [...require('node:tls').rootCertificates, readFileSync(join(__dirname, 'supabase-ca.pem'), 'utf8')];
  }
  // Do not pass connectionString: pg can replace the ssl object with URL options.
  return {
    host: uri.hostname.replace(/^\[|\]$/g, ''), port: Number(uri.port || 5432),
    user: decodeURIComponent(uri.username), password: decodeURIComponent(uri.password),
    database: decodeURIComponent(uri.pathname.slice(1)),
    ssl: { rejectUnauthorized: true, ...(ca && { ca }) },
    max: 1, connectionTimeoutMillis: 5000, statement_timeout: 10000,
  };
}

async function openStore({ databaseUrl, ca, filename = join(__dirname, '.data', 'relay-v2.sqlite') }) {
  let query, close, pool, pinned;
  const schema = databaseUrl ? 'heelo_private.' : '';
  if (databaseUrl) {
    const { Pool } = require('pg');
    pool = new Pool(postgresOptions(databaseUrl, ca));
    const onError = () => console.error('V2 database connection lost');
    pool.on('error', onError);
    pool.on('connect', client => client.on('error', onError));
    query = async (sql, ...args) => {
      let index = 0;
      return (await (pinned || pool).query(sql.replaceAll('?', () => `$${++index}`), args)).rows;
    };
    close = () => pool.end();
  } else {
    const { DatabaseSync } = require('node:sqlite');
    if (filename !== ':memory:') mkdirSync(dirname(filename), { recursive: true, mode: 0o700 });
    const db = new DatabaseSync(filename);
    query = async (sql, ...args) => db.prepare(sql).all(...args);
    close = () => db.close();
  }

  const users = `${schema}accounts`, sessions = `${schema}sessions`;
  const invites = `${schema}invites`, friends = `${schema}friendships`;
  try {
    if (databaseUrl) {
      await query('CREATE SCHEMA IF NOT EXISTS heelo_private');
      await query('REVOKE ALL ON SCHEMA heelo_private FROM PUBLIC');
    }
    await query(`CREATE TABLE IF NOT EXISTS ${users} (
      id TEXT PRIMARY KEY, name TEXT NOT NULL, avatar INTEGER NOT NULL CHECK (avatar BETWEEN 0 AND 5),
      recovery_hash TEXT UNIQUE NOT NULL)`);
    for (const table of [sessions, invites]) {
      await query(`CREATE TABLE IF NOT EXISTS ${table} (
        digest TEXT PRIMARY KEY, owner_id TEXT NOT NULL REFERENCES ${users}(id), expires BIGINT NOT NULL)`);
    }
    await query(`CREATE TABLE IF NOT EXISTS ${friends} (
      a TEXT NOT NULL REFERENCES ${users}(id), b TEXT NOT NULL REFERENCES ${users}(id),
      PRIMARY KEY (a,b), CHECK (a <> b))`);
    await query(`CREATE INDEX IF NOT EXISTS friendships_b ON ${friends}(b)`);
  } catch (error) {
    await close();
    throw error;
  }

  // The relay serializes all operations. Pin a PostgreSQL client across BEGIN/COMMIT.
  async function transaction(work) {
    if (pool) pinned = await pool.connect();
    let discard = false;
    try {
      await query(pool ? 'BEGIN ISOLATION LEVEL SERIALIZABLE' : 'BEGIN IMMEDIATE');
      const result = await work();
      await query('COMMIT');
      return result;
    } catch (error) {
      try { await query('ROLLBACK'); } catch { discard = true; }
      throw error;
    } finally {
      pinned?.release(discard);
      pinned = undefined;
    }
  }

  const list = id => query(`SELECT id,name,avatar FROM ${users} WHERE id IN (
    SELECT b FROM ${friends} WHERE a=? UNION ALL SELECT a FROM ${friends} WHERE b=?) ORDER BY id`, id, id);
  return {
    close, list,
    async authenticate({ type, name, avatar, code, token }, now) {
      if (type === 'login') {
        const digest = hash(token);
        const [row] = await query(`SELECT id,name,avatar,expires FROM ${users} JOIN ${sessions}
          ON owner_id=id WHERE digest=? AND expires>?`, digest, now);
        if (!row) throw new RequestError('登录已失效，请重新登录', true);
        return { me: { id: row.id, name: row.name, avatar: row.avatar }, digest, expires: Number(row.expires), token };
      }
      return transaction(async () => {
        let me, recovery;
        if (type === 'register') {
          me = { id: randomUUID(), name, avatar };
          recovery = secret();
          await query(`INSERT INTO ${users} (id,name,avatar,recovery_hash) VALUES (?,?,?,?)`, me.id, name, avatar, hash(recovery));
        } else {
          [me] = await query(`SELECT id,name,avatar FROM ${users} WHERE recovery_hash=?`, hash(code));
          if (!me) throw new RequestError('恢复码无效');
        }
        token = secret();
        const digest = hash(token), expires = now + SESSION_MS;
        await query(`INSERT INTO ${sessions} (digest,owner_id,expires) VALUES (?,?,?)`, digest, me.id, expires);
        return { me, digest, expires, token, recovery };
      });
    },
    revoke: digest => query(`DELETE FROM ${sessions} WHERE digest=?`, digest),
    async prune(now) {
      for (const table of [sessions, invites]) await query(`DELETE FROM ${table} WHERE expires<=?`, now);
    },
    async invite(id, now) {
      const code = randomBytes(16).toString('base64url');
      await query(`INSERT INTO ${invites} (digest,owner_id,expires) VALUES (?,?,?)`, hash(code), id, now + INVITE_MS);
      return code;
    },
    add(id, code, now) {
      return transaction(async () => {
        const [invite] = await query(`DELETE FROM ${invites} WHERE digest=? AND expires>? RETURNING owner_id`, hash(code), now);
        if (!invite) throw new RequestError('邀请码无效或已过期');
        const other = invite.owner_id;
        if (other === id) throw new RequestError('不能添加自己');
        const current = await list(id);
        if (current.some(f => f.id === other)) throw new RequestError('已经是好友');
        if (current.length >= MAX_FRIENDS || (await list(other)).length >= MAX_FRIENDS) {
          throw new RequestError('好友数量已达上限');
        }
        await query(`INSERT INTO ${friends} (a,b) VALUES (?,?)`, ...[id, other].sort());
        const [profile] = await query(`SELECT id,name,avatar FROM ${users} WHERE id=?`, other);
        return profile;
      });
    },
    async remove(id, other) {
      const [row] = await query(`DELETE FROM ${friends} WHERE a=? AND b=? RETURNING a`, ...[id, other].sort());
      if (!row) throw new RequestError('对方不是好友');
    },
  };
}

module.exports = { openStore, RequestError, postgresOptions };
