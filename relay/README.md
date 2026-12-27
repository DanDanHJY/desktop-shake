# Heelo relay

From `relay` with Node.js 24 and npm:

```powershell
npm ci
npm test
npm run start:v2
```

`npm start` still launches V1 (`/poke`, port 8765). V2 is a separate process and protocol, default `ws://127.0.0.1:8766/v2`. Tests use ephemeral loopback listeners and isolated SQLite databases, never `DATABASE_URL`. A `node:sqlite` experimental warning is normal on some Node 24 versions.

## Render preview

Create a **new** free web service from `heelo-v2-public` using Blueprint path `relay/render-v2.yaml`. Do not sync the V1 Blueprint. Supply `DATABASE_URL` privately in Render, never in Git. For manual deployment use root `relay`, Node 24, `npm ci`, `npm run start:v2`, `HOST=0.0.0.0`, and the platform-provided `PORT`. `GET /health` is a liveness check, not a database probe. The Windows preview expects `wss://<service-host>/v2`. A SQLite account does not automatically transfer to PostgreSQL. Registration is public, capped at 10 successful registrations per rolling minute for the entire process. This is not a storage quota. Monitor free-plan usage.

## Storage and deployment

Supabase pooler and direct database connections trust the [official public Supabase Root 2021 CA](https://supabase-downloads.s3-ap-southeast-1.amazonaws.com/prod/ssl/prod-ca-2021.crt) bundled as `supabase-ca.pem` alongside Node's standard roots. Certificate and hostname verification stay enabled. An explicit `PG_CA_FILE` overrides this bundle. Review the certificate and test fingerprint on rotation (current expiry April 2021–April 2031).

- Without `DATABASE_URL`, V2 creates `.data/relay-v2.sqlite` via built-in SQLite. Only literal `HOST=127.0.0.1` (default) or `HOST=::1` is accepted. Do not tunnel or proxy local SQLite. Protect the directory and backups. `PORT` defaults to 8766.
- For PostgreSQL, supply `DATABASE_URL` through your secret manager: `postgresql://USER:PASSWORD@HOST:5432/postgres?sslmode=verify-full`. Percent-encode credentials. Use the Supabase direct DNS endpoint or **session** pooler (use the dashboard's host, role and port, typically 5432). Only optional `sslmode=verify-full` or `sslmode=require` is accepted; both and the default enforce certificate and hostname verification. For a private CA set `PG_CA_FILE` to the trusted CA bundle PEM path. No plaintext fallback. Never commit credentials.
- Use a dedicated role with database CONNECT and CREATE for initialization, or pre-create `heelo_private` owned by that role. Tables and indexes initialize automatically; schema access is revoked from PUBLIC. Keep this schema out of Supabase exposed schemas; do not grant access to `anon` or `authenticated`. The relay uses one pooled DB connection, 5 s connect and 10 s statement timeouts.
- Run **one V2 instance per database**: active sockets, presence, throttling and online friend lists are process-local. PostgreSQL mode allows an explicit nonloopback `HOST`. For remote clients terminate TLS (`wss://`) at a trusted proxy, firewall the backend, restrict connection and registration rates per IP at the edge, and never log message bodies. No browser Origin headers. Use a proxy idle timeout above 60 s.

## V2 protocol

One UTF-8 JSON object per text message. IDs are opaque strings (generated UUIDs); `avatar` is a built-in integer index 0–5. Public profiles are `{id,name,avatar}` only.

| Client message | Result |
| --- | --- |
| `{"type":"register","name":"小何","avatar":0}` | Create an account. Nonblank name, 1–16 Unicode code points, no controls; outer whitespace trimmed. |
| `{"type":"recover","code":"…"}` | Reusable private recovery code creates a new independent session. |
| `{"type":"login","token":"…"}` | Resume the same session; no expiry extension. |
| `{"type":"logout"}` | Revoke this token and send `{"type":"logout"}` to every socket using it. Other tokens remain valid. Disconnect alone does not revoke. |
| `{"type":"invite"}` | Receive `{"type":"invite","code":"…"}`. Share only this code. |
| `{"type":"add","code":"…"}` | Accept an invite once within 10 minutes, creating a mutual friendship. No self or duplicate adds. |
| `{"type":"remove","id":"…"}` | Remove both sides of the friendship. |
| `{"type":"poke","id":"…"}` | Only the online friend's active sockets receive `{"type":"poke","from":{"id":"…","name":"小何","avatar":0}}`. No echo, success acknowledgement, broadcast or history. |

Successful authentication sends `{"type":"auth","token":"…","recovery":"…"}` **then** `{"type":"state","me":{"id":"…","name":"小何","avatar":0},"friends":[{"id":"…","name":"小林","avatar":1,"online":true}]}`. `recovery` appears **only on registration**; save privately. Both tokens and recovery codes are 256 random bits, invitations 128 bits, base64url without padding. Only SHA-256 digests are persisted. Tokens expire after 30 days. Full state replaces previous state on friendship or presence changes; online means at least one active socket. Logout before switching accounts.

Failures return `{"type":"error","message":"中文提示"}` with `"invalidSession":true` for invalid/expired login tokens or active session expiry. Unauthenticated clients can retry on the same socket. No application-level heartbeat messages: answer standard WebSocket ping with pong.

## Limits

100 friends per account; outgoing JSON strictly below 64 KiB. 256 simultaneous sockets. 4 KiB incoming messages; 30 messages and 10 authentication attempts per socket per fixed 10 s window. One successful poke and one invite per second per online account. Transport violations, excessive traffic, queue saturation (512 operations) or slow consumers (over 256 KiB buffered) can disconnect the socket. Ping every 30 s, terminate on a missed pong at the next tick. Expired sessions and invitations are pruned periodically.
