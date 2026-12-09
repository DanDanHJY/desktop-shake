const http = require('node:http');
const fs = require('node:fs');
const path = require('node:path');
const { WebSocket, WebSocketServer } = require('ws');

function createRelay({ isPaused = () => false } = {}) {
  const server = http.createServer((req, res) => {
    if (req.method === 'GET' && req.url === '/health') {
      res.writeHead(200, { 'Content-Type': 'text/plain' }).end('ok');
    } else {
      res.writeHead(404).end();
    }
  });
  const sockets = new WebSocketServer({ noServer: true, maxPayload: 32, perMessageDeflate: false });
  server.on('upgrade', (req, socket, head) => {
    if (req.url !== '/poke' || req.headers.origin || sockets.clients.size >= 500) {
      socket.end('HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n');
      return;
    }
    sockets.handleUpgrade(req, socket, head, peer => sockets.emit('connection', peer));
  });
  sockets.on('connection', peer => {
    peer.alive = true;
    peer.on('pong', () => { peer.alive = true; });
    peer.on('error', error => console.warn(`WebSocket: ${error.message}`));
    peer.on('message', (body, binary) => {
      if (binary || body.toString() !== 'poke') {
        peer.close(1008, 'Unsupported message');
        return;
      }
      if (isPaused()) {
        send(peer, 'paused');
        return;
      }
      for (const client of sockets.clients) send(client, 'poke');
    });
  });
  const heartbeat = setInterval(() => {
    for (const peer of sockets.clients) {
      if (peer.readyState !== WebSocket.OPEN) continue;
      if (!peer.alive) {
        peer.terminate();
      } else {
        peer.alive = false;
        peer.ping();
      }
    }
  }, 30000);
  heartbeat.unref();

  return {
    server,
    close() {
      clearInterval(heartbeat);
      for (const peer of sockets.clients) peer.terminate();
      sockets.close();
      return new Promise((resolve, reject) => {
        server.close(error => error ? reject(error) : resolve());
      });
    }
  };
}

function send(peer, message) {
  if (peer.readyState !== WebSocket.OPEN) return;
  if (peer.bufferedAmount > 65536) {
    peer.terminate();
    return;
  }
  peer.send(message);
}

if (require.main === module) {
  const pauseFile = process.env.HEELO_PAUSE_FILE || path.join(__dirname, '.paused');
  const relay = createRelay({
    isPaused: () => process.env.HEELO_BROADCAST === 'off' || fs.existsSync(pauseFile)
  });
  const port = Number(process.env.PORT || 8765);
  const host = process.env.HOST || '127.0.0.1';
  relay.server.listen(port, host, () => console.log(`Heelo relay listening on ${host}:${port}`));
}

module.exports = { createRelay };
