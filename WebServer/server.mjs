import http from 'node:http';
import { readFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const root = new URL('./public/', import.meta.url);
const staticFiles = new Map([
  ['/', ['index.html', 'text/html; charset=utf-8']],
  ['/app.js', ['app.js', 'text/javascript; charset=utf-8']],
  ['/styles.css', ['styles.css', 'text/css; charset=utf-8']],
]);
const kinds = new Set(['object', 'null', 'reference', 'string', 'enum', 'scalar', 'unsupported', 'list', 'dictionary', 'entry', 'error', 'truncated']);
const MAX_BYTES = 1048576;
const MAX_SESSIONS = 32;
const MAX_CLIENTS = 16;
const SESSION_TTL_MS = 30 * 60 * 1000;
// Matches MonitorSnapshot.MaximumNodeDepth: a Dictionary adds an entry container
// for each of the Unity reader's maximum 64 logical traversal levels.
const MAX_NODE_DEPTH = 128;

const text = (value, max) => typeof value === 'string' && value.length <= max;

export function validSnapshot(snapshot) {
  if (!snapshot || snapshot.protocolVersion !== 1 || !text(snapshot.project, 2048) ||
      !text(snapshot.session, 64) || !/^[a-zA-Z0-9_-]{1,64}$/.test(snapshot.session) ||
      !Number.isSafeInteger(snapshot.sequence) || snapshot.sequence < 1 ||
      !text(snapshot.capturedAt, 64) || !Number.isFinite(Date.parse(snapshot.capturedAt)) ||
      !Number.isFinite(snapshot.elapsedSeconds) || snapshot.elapsedSeconds < 0 ||
      !text(snapshot.status, 4096) || !Array.isArray(snapshot.objects) || snapshot.objects.length > 1024) return false;
  let count = 0;
  function node(value, depth) {
    if (++count > 22000 || depth > MAX_NODE_DEPTH || !value || !text(value.id, 2048) ||
        !text(value.label, 16416) || !text(value.type, 2048) || !kinds.has(value.kind) ||
        !text(value.value, 32832) || !Array.isArray(value.children) || value.children.length > 20001) return false;
    return value.children.every(child => node(child, depth + 1));
  }
  const ids = new Set();
  for (const object of snapshot.objects) {
    if (!object || !text(object.id, 64) || !text(object.gameObjectId, 64) || ids.has(object.id) || !text(object.scene, 2048) ||
        !text(object.path, 16384) || !text(object.type, 2048) || typeof object.active !== 'boolean' ||
        !Array.isArray(object.members) || !object.members.every(member => node(member, 0))) return false;
    ids.add(object.id);
  }
  return true;
}

// Store only the validated protocol fields, never arbitrary unvalidated extension objects.
// This also prevents hidden, deeply nested JSON properties from reaching SSE serialization.
function canonicalSnapshot(snapshot) {
  const node = value => ({
    id: value.id, label: value.label, type: value.type, kind: value.kind, value: value.value,
    children: value.children.map(node),
  });
  return {
    protocolVersion: 1, project: snapshot.project, session: snapshot.session, sequence: snapshot.sequence,
    capturedAt: snapshot.capturedAt, elapsedSeconds: snapshot.elapsedSeconds, status: snapshot.status,
    objects: snapshot.objects.map(object => ({
      id: object.id, gameObjectId: object.gameObjectId, scene: object.scene, path: object.path,
      type: object.type, active: object.active, members: object.members.map(node),
    })),
  };
}

function receiveJson(req) {
  return new Promise((resolve, reject) => {
    let bytes = 0;
    const chunks = [];
    let failed = false;
    const fail = (status, message) => {
      if (failed) return;
      failed = true;
      chunks.length = 0;
      reject(Object.assign(new Error(message), { status }));
    };
    req.on('data', chunk => {
      if (failed) return;
      bytes += chunk.length;
      if (bytes > MAX_BYTES) fail(413, 'Snapshot exceeds 1 MiB');
      else chunks.push(chunk);
    });
    req.on('end', () => {
      if (failed) return;
      try { resolve(JSON.parse(Buffer.concat(chunks).toString('utf8'))); }
      catch { fail(400, 'Invalid JSON'); }
    });
    req.on('aborted', () => fail(400, 'Upload aborted'));
    req.on('error', () => fail(400, 'Upload failed'));
  });
}

export function createMonitorServer() {
  const sessions = new Map();
  const clients = new Set();
  let uploads = 0;

  function sendEvent(client, event, data) {
    if (client.destroyed || client.writableLength > 2 * MAX_BYTES) {
      clients.delete(client);
      client.destroy();
      return;
    }
    client.write(`event: ${event}\ndata: ${JSON.stringify(data)}\n\n`);
  }

  function broadcast(event, data) {
    for (const client of clients) sendEvent(client, event, data);
  }

  function removeSession(id) {
    sessions.delete(id);
    broadcast('remove', { session: id });
  }

  const server = http.createServer(async (req, res) => {
    res.setHeader('X-Content-Type-Options', 'nosniff');
    res.setHeader('Cache-Control', 'no-store');
    res.setHeader('Content-Security-Policy', "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'none'");
    res.setHeader('Cross-Origin-Resource-Policy', 'same-origin');
    const reply = (status, body) => {
      if (!res.destroyed && !res.writableEnded) {
        res.writeHead(status, { 'Content-Type': 'application/json; charset=utf-8' });
        res.end(JSON.stringify(body));
      }
    };
    const expectedHost = `127.0.0.1:${server.address()?.port}`;
    if (req.headers.host !== expectedHost ||
        (req.headers.origin && req.headers.origin !== `http://${expectedHost}`) ||
        req.headers['sec-fetch-site'] === 'cross-site') {
      req.resume();
      return reply(403, { error: 'Use the loopback viewer URL; cross-origin requests are not allowed.' });
    }
    const route = req.url;
    if (route === '/api/snapshots' && req.method === 'POST') {
      if (req.headers['content-type']?.split(';')[0].trim().toLowerCase() !== 'application/json') {
        req.resume();
        return reply(415, { error: 'Content-Type must be application/json' });
      }
      if (Number(req.headers['content-length']) > MAX_BYTES) {
        req.resume();
        return reply(413, { error: 'Snapshot exceeds 1 MiB' });
      }
      if (uploads >= 8) { req.resume(); return reply(429, { error: 'Too many uploads' }); }
      uploads++;
      try {
        const snapshot = await receiveJson(req);
        if (!validSnapshot(snapshot)) return reply(400, { error: 'Invalid snapshot or unsupported protocol version' });
        const previous = sessions.get(snapshot.session);
        if (previous && snapshot.sequence <= previous.snapshot.sequence) return reply(409, { error: 'Out-of-order sequence' });
        if (!previous && sessions.size >= MAX_SESSIONS) removeSession(sessions.keys().next().value);
        const entry = { snapshot: canonicalSnapshot(snapshot), receivedAt: Date.now() };
        // Insertion order doubles as last-received order for bounded eviction.
        sessions.delete(snapshot.session);
        sessions.set(snapshot.session, entry);
        broadcast('snapshot', entry);
        reply(202, { ok: true });
      } catch (error) {
        reply(error.status ?? 500, { error: error.status ? error.message : 'Server error' });
      } finally { uploads--; }
      return;
    }
    if (route === '/api/events' && req.method === 'GET') {
      if (clients.size >= MAX_CLIENTS) return reply(503, { error: 'Too many viewer connections' });
      res.writeHead(200, { 'Content-Type': 'text/event-stream; charset=utf-8', Connection: 'keep-alive' });
      res.flushHeaders();
      clients.add(res);
      sendEvent(res, 'state', { sessions: [...sessions.values()] });
      res.on('close', () => clients.delete(res));
      return;
    }
    if (route === '/api/health' && req.method === 'GET') return reply(200, { ok: true, protocolVersion: 1, sessions: sessions.size });
    if (staticFiles.has(route) && req.method === 'GET') {
      const [name, contentType] = staticFiles.get(route);
      try {
        const content = await readFile(new URL(name, root));
        res.writeHead(200, { 'Content-Type': contentType });
        res.end(content);
      } catch { reply(500, { error: 'Viewer files unavailable' }); }
      return;
    }
    req.resume();
    reply(404, { error: 'Not found' });
  });
  server.requestTimeout = 10000;
  server.headersTimeout = 10000;
  server.maxConnections = 32;
  server.on('clientError', (_error, socket) => socket.destroy());
  const timer = setInterval(() => {
    const now = Date.now();
    for (const [id, entry] of sessions) if (now - entry.receivedAt > SESSION_TTL_MS) removeSession(id);
    for (const client of clients) {
      if (client.writableLength > 2 * MAX_BYTES) { clients.delete(client); client.destroy(); }
      else client.write(': keepalive\n\n');
    }
  }, 15000);
  timer.unref();
  // close() alone waits for SSE clients; closeViewers is also used for graceful shutdown/tests.
  server.closeViewers = () => { for (const client of clients) client.end(); clients.clear(); };
  server.on('close', () => clearInterval(timer));
  return server;
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const port = Number(process.env.PORT ?? 8787);
  if (!Number.isInteger(port) || port < 1 || port > 65535) throw new Error('PORT must be an integer from 1 to 65535');
  const server = createMonitorServer();
  server.on('error', error => { console.error(`Variable Monitor: ${error.message}`); process.exitCode = 1; });
  server.listen(port, '127.0.0.1', () => console.log(`Variable Monitor: http://127.0.0.1:${port}`));
  for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => { server.closeViewers(); server.close(); });
}
