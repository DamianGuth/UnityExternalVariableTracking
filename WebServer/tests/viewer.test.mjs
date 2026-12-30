import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';
import { test } from 'node:test';

// Small DOM test double: checks viewer behavior without adding browser/npm dependencies.
// This does not replace a real-browser visual/manual test.
class Element {
  constructor(tag) {
    this.tagName = tag;
    this.children = [];
    this.dataset = {};
    this.value = '';
    this.open = false;
    this.events = new Map();
    this.attributes = new Map();
    this.classes = new Set();
    this.classList = {
      add: value => this.classes.add(value),
      remove: value => this.classes.delete(value),
      toggle: (value, on) => on ? this.classes.add(value) : this.classes.delete(value),
      contains: value => this.classes.has(value),
    };
  }
  set className(value) { this.classes = new Set(value.split(' ')); }
  set textContent(value) { this.text = String(value); this.children = []; }
  get textContent() { return (this.text ?? '') + this.children.map(child => child.textContent).join(' '); }
  set innerHTML(_value) { throw new Error('Untrusted values must never use innerHTML'); }
  get firstElementChild() { return this.children[0]; }
  get childElementCount() { return this.children.length; }
  append(...children) { this.children.push(...children); }
  replaceChildren(...children) { this.text = ''; this.children = children; }
  addEventListener(event, callback) { this.events.set(event, callback); }
  setAttribute(name, value) { this.attributes.set(name, String(value)); }
  getAttribute(name) { return this.attributes.get(name) ?? null; }
  focus() { this.onFocus?.(); }
  dispatch(name) {
    const event = {
      defaultPrevented: false, propagationStopped: false,
      preventDefault() { this.defaultPrevented = true; },
      stopPropagation() { this.propagationStopped = true; },
    };
    this.events.get(name)?.(event);
    return event;
  }
  querySelectorAll(selector) {
    const result = [];
    for (const child of this.children) {
      if (selector === child.tagName || (selector.startsWith('.') && child.classes.has(selector.slice(1)))) result.push(child);
      result.push(...child.querySelectorAll(selector));
    }
    return result;
  }
}

async function viewer({ storage = new Map(), storageError = false } = {}) {
  const document = { activeElement: null };
  const makeElement = tag => {
    const result = new Element(tag);
    result.onFocus = () => { document.activeElement = result; };
    return result;
  };
  const elements = new Map(['sessions', 'search', 'tree', 'sample', 'warning', 'connection', 'expand', 'collapse', 'favorites-only', 'clear-favorites', 'favorites-status'].map(id => [id, makeElement('div')]));
  document.getElementById = id => elements.get(id);
  document.createElement = makeElement;
  const intervals = [];
  let source;
  class EventSource {
    constructor() { source = this; this.events = new Map(); }
    addEventListener(name, callback) { this.events.set(name, callback); }
    emit(name, data) { this.events.get(name)?.({ data: JSON.stringify(data) }); }
  }
  const context = {
    document,
    localStorage: {
      getItem(key) { if (storageError) throw new Error('Storage blocked'); return storage.get(key) ?? null; },
      setItem(key, value) { if (storageError) throw new Error('Storage blocked'); storage.set(key, value); },
    },
    EventSource,
    Option: function (label, value) { const result = makeElement('option'); result.textContent = label; result.value = value; return result; },
    setInterval: callback => intervals.push(callback),
    console,
  };
  vm.runInNewContext(await readFile(new URL('../public/app.js', import.meta.url), 'utf8'), context);
  return { get: id => elements.get(id), source, storage, focused: () => document.activeElement, tick: () => intervals.forEach(callback => callback()) };
}

function value(id, kind, text, children = []) {
  return { id, label: id, type: 'TestType', kind, value: text, children };
}

function entry(sequence = 1, health = '100') {
  return {
    receivedAt: Date.now(),
    snapshot: {
      session: 'session-one', project: 'Test Game', sequence, status: '', elapsedSeconds: 1,
      capturedAt: new Date().toISOString(),
      objects: [{
        id: 'component-1', gameObjectId: 'game-object-1', scene: 'Scene', path: 'Player', type: 'PlayerStats', active: true,
        members: [
          value('Health', 'scalar', health),
          value('Inventory', 'dictionary', '', [value('0', 'entry', '', [value('key', 'string', 'Coins'), value('value', 'scalar', '5')])]),
        ],
      }],
    },
  };
}

test('viewer renders nested dictionary keys and values as literal text', async () => {
  const ui = await viewer();
  const data = entry();
  data.snapshot.objects[0].members.push(value('UserText', 'string', '<img src=x onerror=alert(1)>'));
  ui.source.emit('state', { sessions: [data] });
  assert.match(ui.get('tree').textContent, /Coins/);
  assert.match(ui.get('tree').textContent, /<img src=x onerror=alert\(1\)>/);
  assert.match(ui.get('tree').textContent, /Health 100/);
});

test('viewer highlights changed values and reflects removal', async () => {
  const ui = await viewer();
  ui.source.emit('state', { sessions: [entry()] });
  ui.source.emit('snapshot', entry(2, '90'));
  assert.match(ui.get('tree').querySelectorAll('.changed').map(node => node.textContent).join(' '), /Health 90/);
  const empty = entry(3);
  empty.snapshot.objects = [];
  ui.source.emit('snapshot', empty);
  assert.match(ui.get('tree').textContent, /No monitored components/);
  assert.doesNotMatch(ui.get('tree').textContent, /Health/);
});

test('search expands matching values temporarily and restores collapsed state', async () => {
  const ui = await viewer();
  ui.source.emit('state', { sessions: [entry()] });
  const inventory = () => ui.get('tree').querySelectorAll('details').find(node => node.firstElementChild.textContent.startsWith('Inventory'));
  inventory().open = false;
  ui.get('search').value = 'Coins';
  ui.get('search').dispatch('input');
  assert.equal(inventory().open, true);
  assert.doesNotMatch(ui.get('tree').textContent, /Health/);
  ui.get('search').value = '';
  ui.get('search').dispatch('input');
  assert.equal(inventory().open, false);
  assert.match(ui.get('tree').textContent, /Health/);
});

test('duplicate object names remain distinct and session removal resets the view', async () => {
  const ui = await viewer();
  const data = entry();
  data.snapshot.objects.push({ ...data.snapshot.objects[0], id: 'component-2', gameObjectId: 'game-object-2' });
  ui.source.emit('state', { sessions: [data] });
  const objects = ui.get('tree').querySelectorAll('details').filter(node => node.firstElementChild.textContent.startsWith('Player #'));
  assert.equal(objects.length, 2);
  ui.source.emit('remove', { session: 'session-one' });
  assert.equal(ui.get('tree').childElementCount, 0);
  assert.match(ui.get('sample').textContent, /Waiting for Unity samples/);
});

test('connection state and stale samples are honest', async () => {
  const ui = await viewer();
  const data = entry();
  data.receivedAt -= 10000;
  ui.source.emit('state', { sessions: [data] });
  ui.source.onopen();
  assert.match(ui.get('connection').textContent, /Connected/);
  assert.match(ui.get('sample').textContent, /No recent samples/);
  ui.source.onerror();
  assert.match(ui.get('connection').textContent, /disconnected/);
});

test('new Play sessions for the selected project are followed automatically', async () => {
  const ui = await viewer();
  ui.source.emit('state', { sessions: [entry()] });
  const next = entry(1, '75');
  next.snapshot.session = 'session-two';
  ui.source.emit('snapshot', next);
  assert.equal(ui.get('sessions').value, 'session-two');
  assert.match(ui.get('tree').textContent, /Health 75/);
});

function favoriteButton(ui, label) {
  const button = ui.get('tree').querySelectorAll('button').find(button =>
    button.title === `Add ${label} to favorites` || button.title === `Remove ${label} from favorites`);
  assert.ok(button, `Expected a favorite button for ${label}`);
  return button;
}

test('variables can be favorited, filtered, updated and unfavorited', async () => {
  const ui = await viewer();
  ui.source.emit('state', { sessions: [entry()] });
  favoriteButton(ui, 'Health').dispatch('click');
  assert.equal(favoriteButton(ui, 'Health').getAttribute('aria-pressed'), 'true');
  assert.equal(ui.get('favorites-only').textContent, 'Favorites only (1)');
  assert.equal(ui.get('clear-favorites').disabled, false);
  ui.get('favorites-only').dispatch('click');
  assert.equal(ui.get('favorites-only').getAttribute('aria-pressed'), 'true');
  assert.match(ui.get('tree').textContent, /Health 100/);
  assert.doesNotMatch(ui.get('tree').textContent, /Inventory/);
  ui.source.emit('snapshot', entry(2, '90'));
  assert.match(ui.get('tree').textContent, /Health 90/);
  favoriteButton(ui, 'Health').dispatch('click');
  assert.match(ui.get('tree').textContent, /No favorites yet/);
  assert.equal(ui.get('clear-favorites').disabled, true);
});

test('favoriting a collection includes its contents and does not toggle its summary', async () => {
  const ui = await viewer();
  ui.source.emit('state', { sessions: [entry()] });
  const event = favoriteButton(ui, 'Inventory').dispatch('click');
  assert.equal(event.defaultPrevented, true);
  assert.equal(event.propagationStopped, true);
  const inventory = ui.get('tree').querySelectorAll('details').find(node => node.firstElementChild.textContent.startsWith('Inventory'));
  assert.equal(inventory.open, false);
  ui.get('favorites-only').dispatch('click');
  assert.match(ui.get('tree').textContent, /Inventory/);
  assert.match(ui.get('tree').textContent, /Coins/);
  assert.match(ui.get('tree').textContent, /value 5/);
  assert.doesNotMatch(ui.get('tree').textContent, /Health/);
});

test('nested favorites retain their ancestor path without forcing expansion', async () => {
  const ui = await viewer();
  ui.source.emit('state', { sessions: [entry()] });
  favoriteButton(ui, 'value').dispatch('click');
  ui.get('favorites-only').dispatch('click');
  assert.match(ui.get('tree').textContent, /Inventory/);
  assert.match(ui.get('tree').textContent, /value 5/);
  assert.doesNotMatch(ui.get('tree').textContent, /Health|Coins/);
  const inventory = ui.get('tree').querySelectorAll('details').find(node => node.firstElementChild.textContent.startsWith('Inventory'));
  assert.equal(inventory.open, false);
});

test('favorited collections keep manual expansion choices across live updates', async () => {
  const ui = await viewer();
  ui.source.emit('state', { sessions: [entry()] });
  favoriteButton(ui, 'Inventory').dispatch('click');
  ui.get('favorites-only').dispatch('click');
  const inventory = () => ui.get('tree').querySelectorAll('details').find(node => node.firstElementChild.textContent.startsWith('Inventory'));
  inventory().open = true;
  ui.source.emit('snapshot', entry(2));
  assert.equal(inventory().open, true);
  inventory().open = false;
  ui.source.emit('snapshot', entry(3));
  assert.equal(inventory().open, false);
});

test('search combines with favorites-only and never displays empty unrelated branches', async () => {
  const ui = await viewer();
  ui.source.emit('state', { sessions: [entry()] });
  favoriteButton(ui, 'value').dispatch('click');
  ui.get('favorites-only').dispatch('click');
  ui.get('search').value = 'Health';
  ui.get('search').dispatch('input');
  assert.match(ui.get('tree').textContent, /No favorite values match/);
  assert.equal(ui.get('tree').querySelectorAll('details').length, 0);
  ui.get('search').value = 'Inventory';
  ui.get('search').dispatch('input');
  assert.match(ui.get('tree').textContent, /value 5/);
});

test('favorites persist across page reloads and new unambiguous Play sessions', async () => {
  const storage = new Map();
  const first = await viewer({ storage });
  first.source.emit('state', { sessions: [entry()] });
  favoriteButton(first, 'Health').dispatch('click');
  const second = await viewer({ storage });
  const next = entry(1, '75');
  next.snapshot.session = 'new-play-session';
  next.snapshot.objects[0].id = 'new-component-id';
  next.snapshot.objects[0].gameObjectId = 'new-game-object-id';
  second.source.emit('state', { sessions: [next] });
  assert.equal(favoriteButton(second, 'Health').getAttribute('aria-pressed'), 'true');
  second.get('favorites-only').dispatch('click');
  assert.match(second.get('tree').textContent, /Health 75/);
});

test('favorite identity separates projects and identical component instances', async () => {
  const ui = await viewer();
  const data = entry();
  data.snapshot.objects.push({ ...data.snapshot.objects[0], id: 'component-2', gameObjectId: 'game-object-2' });
  ui.source.emit('state', { sessions: [data] });
  favoriteButton(ui, 'Health').dispatch('click');
  ui.get('favorites-only').dispatch('click');
  assert.match(ui.get('tree').textContent, /component-1/);
  assert.doesNotMatch(ui.get('tree').textContent, /component-2/);
  const differentProject = entry();
  differentProject.snapshot.project = 'Other Project';
  ui.source.emit('state', { sessions: [differentProject] });
  assert.match(ui.get('tree').textContent, /No favorites in this session/);
});

test('clear favorites removes all saved pins and restores unpinned controls', async () => {
  const ui = await viewer();
  ui.source.emit('state', { sessions: [entry()] });
  favoriteButton(ui, 'Health').dispatch('click');
  favoriteButton(ui, 'Inventory').dispatch('click');
  assert.equal(ui.get('favorites-only').textContent, 'Favorites only (2)');
  ui.get('clear-favorites').dispatch('click');
  assert.equal(ui.get('favorites-only').textContent, 'Favorites only (0)');
  assert.equal(ui.get('clear-favorites').disabled, true);
  assert.equal(favoriteButton(ui, 'Health').getAttribute('aria-pressed'), 'false');
  assert.deepEqual(JSON.parse(ui.storage.get('variable-monitor.favorites.v1')), []);
});

test('favorites-only restores the previous tree expansion when switched off', async () => {
  const ui = await viewer();
  ui.source.emit('state', { sessions: [entry()] });
  favoriteButton(ui, 'value').dispatch('click');
  ui.get('favorites-only').dispatch('click');
  ui.source.emit('snapshot', entry(2));
  ui.get('favorites-only').dispatch('click');
  const inventory = ui.get('tree').querySelectorAll('details').find(node => node.firstElementChild.textContent.startsWith('Inventory'));
  assert.equal(inventory.open, false);
});

test('blocked or malformed browser storage does not break monitoring or in-memory favorites', async () => {
  for (const options of [{ storageError: true }, { storage: new Map([['variable-monitor.favorites.v1', '{']]) }]) {
    const ui = await viewer(options);
    ui.source.emit('state', { sessions: [entry()] });
    assert.match(ui.get('tree').textContent, /Health 100/);
    favoriteButton(ui, 'Health').dispatch('click');
    ui.get('favorites-only').dispatch('click');
    assert.match(ui.get('tree').textContent, /Health 100/);
    assert.doesNotMatch(ui.get('tree').textContent, /Inventory/);
    if (options.storageError) assert.match(ui.get('favorites-status').textContent, /page only/);
  }
});

test('pin-button keyboard focus survives live updates', async () => {
  const ui = await viewer();
  ui.source.emit('state', { sessions: [entry()] });
  favoriteButton(ui, 'Health').focus();
  ui.source.emit('snapshot', entry(2));
  assert.equal(ui.focused(), favoriteButton(ui, 'Health'));
  ui.focused().dispatch('click');
  assert.equal(ui.focused(), favoriteButton(ui, 'Health'));
});

test('registered C# objects display, update, support favorites and disappear on removal', async () => {
  const ui = await viewer();
  const data = entry();
  Object.assign(data.snapshot.objects[0], {
    id: 'registered:498d6bdd46c248b89a325e67c0acd1ed',
    gameObjectId: 'registered:498d6bdd46c248b89a325e67c0acd1ed',
    scene: 'Registered Objects', path: 'Background Worker', type: 'WorkerState',
  });
  ui.source.emit('state', { sessions: [data] });
  assert.match(ui.get('tree').textContent, /Registered Objects/);
  assert.match(ui.get('tree').textContent, /Background Worker/);
  favoriteButton(ui, 'Health').dispatch('click');
  ui.get('favorites-only').dispatch('click');
  data.snapshot.sequence = 2;
  data.snapshot.objects[0].members[0].value = '75';
  ui.source.emit('snapshot', data);
  assert.match(ui.get('tree').textContent, /Health 75/);
  assert.doesNotMatch(ui.get('tree').textContent, /Inventory/);
  data.snapshot.sequence = 3;
  data.snapshot.objects = [];
  ui.source.emit('snapshot', data);
  assert.match(ui.get('tree').textContent, /No favorites in this session/);
});

test('deep values at the 128-wire-level limit render and can be favorited', async () => {
  const ui = await viewer();
  let node = value('DeepLeaf', 'string', 'Deep value');
  for (let index = 0; index < 128; index++) node = value(`Level-${index}`, 'object', '', [node]);
  const data = entry();
  data.snapshot.objects[0].members = [node];
  ui.source.emit('state', { sessions: [data] });
  assert.match(ui.get('tree').textContent, /DeepLeaf Deep value/);
  favoriteButton(ui, 'DeepLeaf').dispatch('click');
  ui.get('favorites-only').dispatch('click');
  assert.match(ui.get('tree').textContent, /DeepLeaf Deep value/);
});
