import assert from 'node:assert/strict';
import { once } from 'node:events';
import http from 'node:http';
import { test } from 'node:test';
import { createMonitorServer, validSnapshot } from '../server.mjs';

function snapshot(sequence = 1, session = 'test-session') {
  return {
    protocolVersion: 1, project: 'Test Project', session, sequence,
    capturedAt: new Date().toISOString(), elapsedSeconds: 1.5, status: '',
    objects: [{
      id: '1', gameObjectId: '2', scene: 'SampleScene', path: 'Player', type: 'MonitorTestScript', active: true,
      members: [{ id: 'health', label: 'Health', type: 'System.Int32', kind: 'scalar', value: '100', children: [] }],
    }],
  };
}

async function setup(t) {
  const server = createMonitorServer();
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  const base = `http://127.0.0.1:${server.address().port}`;
  t.after(async () => {
    server.closeViewers();
    const closed = once(server, 'close');
    server.close();
    server.closeAllConnections();
    await closed;
  });
  const post = (body, headers = {}) => fetch(`${base}/api/snapshots`, {
    method: 'POST', headers: { 'Content-Type': 'application/json', ...headers },
    body: typeof body === 'string' ? body : JSON.stringify(body),
  });
  return { server, base, post };
}

test('validates full snapshots and rejects malformed protocol data', () => {
  assert.equal(validSnapshot(snapshot()), true);
  for (const patch of [{ protocolVersion: 9 }, { sequence: 0 }, { sequence: 1.5 }, { objects: null }, { session: '<script>' }, { elapsedSeconds: -1 }]) {
    assert.equal(validSnapshot({ ...snapshot(), ...patch }), false);
  }
  const duplicate = snapshot();
  duplicate.objects.push(duplicate.objects[0]);
  assert.equal(validSnapshot(duplicate), false);
});

test('serves the viewer, assets and health without exposing arbitrary files', async t => {
  const { base } = await setup(t);
  const page = await fetch(base);
  assert.equal(page.status, 200);
  assert.match(await page.text(), /Unity Variable Monitor/);
  assert.match(page.headers.get('content-security-policy'), /frame-ancestors 'none'/);
  for (const asset of ['/app.js', '/styles.css', '/api/health']) assert.equal((await fetch(base + asset)).status, 200);
  assert.equal((await fetch(base + '/server.mjs')).status, 404);
});

test('accepts snapshots and rejects stale sequence numbers', async t => {
  const { post } = await setup(t);
  assert.equal((await post(snapshot())).status, 202);
  assert.equal((await post(snapshot())).status, 409);
  assert.equal((await post(snapshot(2))).status, 202);
});

test('rejects invalid JSON, unsupported versions, content types and large bodies', async t => {
  const { post } = await setup(t);
  assert.equal((await post('{')).status, 400);
  assert.equal((await post({ ...snapshot(), protocolVersion: 2 })).status, 400);
  assert.equal((await post(snapshot(), { 'Content-Type': 'text/plain' })).status, 415);
  assert.equal((await post('x'.repeat(1048577))).status, 413);
});

test('rejects hostile browser origins and Host headers', async t => {
  const { server, post } = await setup(t);
  assert.equal((await post(snapshot(), { Origin: 'https://example.com' })).status, 403);
  const status = await new Promise((resolve, reject) => {
    const request = http.get({ host: '127.0.0.1', port: server.address().port, path: '/api/health', headers: { Host: 'attacker.example' } }, response => {
      response.resume();
      resolve(response.statusCode);
    });
    request.on('error', reject);
  });
  assert.equal(status, 403);
});

async function readEvent(reader, wanted) {
  let buffer = '';
  const decoder = new TextDecoder();
  for (;;) {
    const { value, done } = await reader.read();
    if (done) throw new Error('Stream ended before expected event');
    buffer += decoder.decode(value, { stream: true });
    let end;
    while ((end = buffer.indexOf('\n\n')) >= 0) {
      const event = buffer.slice(0, end);
      buffer = buffer.slice(end + 2);
      if (event.startsWith(`event: ${wanted}\n`)) return JSON.parse(event.slice(event.indexOf('data: ') + 6));
    }
  }
}

test('SSE provides current state on connect and pushes new samples', { timeout: 5000 }, async t => {
  const { base, post } = await setup(t);
  await post(snapshot());
  const controller = new AbortController();
  t.after(() => controller.abort());
  const response = await fetch(`${base}/api/events`, { signal: controller.signal });
  assert.equal(response.headers.get('content-type'), 'text/event-stream; charset=utf-8');
  const reader = response.body.getReader();
  const state = await readEvent(reader, 'state');
  assert.equal(state.sessions[0].snapshot.sequence, 1);
  await post(snapshot(2));
  const update = await readEvent(reader, 'snapshot');
  assert.equal(update.snapshot.sequence, 2);
  assert.ok(update.receivedAt > 0);
  await reader.cancel();
});

test('keeps sessions bounded', async t => {
  const { base, post } = await setup(t);
  for (let index = 0; index < 35; index++) assert.equal((await post(snapshot(1, `session-${index}`))).status, 202);
  const health = await (await fetch(`${base}/api/health`)).json();
  assert.equal(health.sessions, 32);
});

test('accepts tagged large integer strings and HTML as inert data', () => {
  const data = snapshot();
  data.objects[0].members[0].value = '18446744073709551615';
  data.objects[0].members[0].label = '<img src=x onerror=alert(1)>';
  assert.equal(validSnapshot(data), true);
});

test('registered C# objects use the existing snapshot protocol without scene dependencies', async t => {
  const { post } = await setup(t);
  const data = snapshot();
  Object.assign(data.objects[0], {
    id: 'registered:498d6bdd46c248b89a325e67c0acd1ed',
    gameObjectId: 'registered:498d6bdd46c248b89a325e67c0acd1ed',
    scene: 'Registered Objects', path: 'Background Worker', type: 'WorkerState',
  });
  assert.equal(validSnapshot(data), true);
  assert.equal((await post(data)).status, 202);
  assert.equal((await post({ ...data, sequence: 2, objects: [] })).status, 202);
});

test('accepts 128 wire levels for 64 nested dictionaries, rejecting deeper snapshots', async t => {
  const { post } = await setup(t);
  function nested(depth) {
    let node = { id: 'leaf', label: 'Leaf', type: 'System.String', kind: 'string', value: 'Deep value', children: [] };
    for (let index = 0; index < depth; index++) node = {
      id: `level-${index}`, label: 'Next', type: 'TestType', kind: index % 2 ? 'entry' : 'dictionary', value: '', children: [node],
    };
    return node;
  }
  const data = snapshot();
  data.objects[0].members = [nested(128)];
  assert.equal(validSnapshot(data), true);
  assert.equal((await post(data)).status, 202);
  data.sequence = 2;
  data.objects[0].members = [nested(129)];
  assert.equal(validSnapshot(data), false);
  assert.equal((await post(data)).status, 400);
});

test('drops unvalidated extension fields before broadcasting', { timeout: 5000 }, async t => {
  const { base, post } = await setup(t);
  const data = snapshot();
  data.extra = { unvalidated: true };
  data.objects[0].members[0].extra = { unvalidated: true };
  assert.equal((await post(data)).status, 202);
  const controller = new AbortController();
  t.after(() => controller.abort());
  const response = await fetch(`${base}/api/events`, { signal: controller.signal });
  const reader = response.body.getReader();
  const state = await readEvent(reader, 'state');
  assert.equal(state.sessions[0].snapshot.extra, undefined);
  assert.equal(state.sessions[0].snapshot.objects[0].members[0].extra, undefined);
  await reader.cancel();
});
