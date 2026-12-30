const byId = id => document.getElementById(id);
const selector = byId('sessions');
const search = byId('search');
const tree = byId('tree');
const sessions = new Map();
const expanded = new Set();
const knownBranches = new Set();
let previousValues = new Map();
let changedAt = new Map();
let selected = '';
let connected = false;
let filterActive = false;
let favoritesOnly = false;
let favoritesNotice = '';
const favoritesStorageKey = 'variable-monitor.favorites.v1';
const favorites = loadFavorites();
let favoriteButtons = new Map();

function loadFavorites() {
  try {
    const saved = JSON.parse(localStorage.getItem(favoritesStorageKey) ?? '[]');
    if (Array.isArray(saved) && saved.every(key => typeof key === 'string')) return new Set(saved);
  } catch {
    favoritesNotice = 'Browser storage unavailable or unreadable; favorites will work for this page only.';
  }
  return new Set();
}

function saveFavorites() {
  try {
    localStorage.setItem(favoritesStorageKey, JSON.stringify([...favorites]));
    favoritesNotice = '';
  } catch {
    favoritesNotice = 'Could not save favorites in this browser; changes will work for this page only.';
  }
}

function updateFavoritesControls() {
  const toggle = byId('favorites-only');
  toggle.textContent = `Favorites only (${favorites.size})`;
  toggle.setAttribute('aria-pressed', String(favoritesOnly));
  byId('clear-favorites').disabled = favorites.size === 0;
  byId('favorites-status').textContent = favoritesNotice || 'Click ☆ beside a variable to favorite it. Favorites are saved in this browser.';
}

function element(tag, text, className) {
  const node = document.createElement(tag);
  if (text !== undefined) node.textContent = text;
  if (className) node.className = className;
  return node;
}

function saveExpansion() {
  for (const branch of tree.querySelectorAll('details')) {
    if (branch.open) expanded.add(branch.dataset.key);
    else expanded.delete(branch.dataset.key);
  }
}

function branch(key, label, defaultOpen) {
  const details = element('details');
  details.dataset.key = key;
  if (!knownBranches.has(key)) {
    knownBranches.add(key);
    if (defaultOpen) expanded.add(key);
  }
  details.open = Boolean(search.value.trim()) || expanded.has(key);
  details.append(element('summary', label));
  return details;
}

function selectSession(id) {
  if (selected !== id) {
    selected = id;
    previousValues = new Map();
    changedAt = new Map();
    expanded.clear();
    knownBranches.clear();
    tree.replaceChildren();
  }
  selector.value = selected;
}

function updateOptions() {
  const old = selected;
  selector.replaceChildren();
  for (const [id, entry] of sessions) {
    selector.append(new Option(`${entry.snapshot.project} · ${id.slice(0, 8)}`, id));
  }
  if (!sessions.size) selector.append(new Option('Waiting for Unity…', ''));
  const newest = [...sessions.values()].sort((a, b) => b.receivedAt - a.receivedAt)[0]?.snapshot.session ?? '';
  selectSession(sessions.has(old) ? old : newest);
}

function renderValue(node, key, query, parentMatches, nextValues, favoritePath, parentFavorite = false) {
  const fullKey = `${key}/${JSON.stringify(node.id)}`;
  const path = [...favoritePath, node.id];
  const favoriteKey = JSON.stringify(path);
  const isFavorite = favorites.has(favoriteKey);
  const fingerprint = JSON.stringify([node.kind, node.value, node.children.map(child => child.id)]);
  nextValues.set(fullKey, fingerprint);
  if (previousValues.size && previousValues.get(fullKey) !== fingerprint) changedAt.set(fullKey, Date.now());
  const ownMatches = parentMatches || !query || `${node.label} ${node.type} ${node.value}`.toLowerCase().includes(query);
  // Track values in hidden descendants too, so filtering doesn't create false changes.
  const children = node.children.map(child => renderValue(child, fullKey, query, ownMatches, nextValues, path, parentFavorite || isFavorite)).filter(Boolean);
  if ((!ownMatches && !children.length) || (favoritesOnly && !parentFavorite && !isFavorite && !children.length)) return null;
  const row = node.children.length ? branch(fullKey, '', false) : element('div', undefined, 'leaf');
  const heading = node.children.length ? row.firstElementChild : row;
  heading.dataset.valueKey = fullKey;
  heading.append(element('span', node.label, 'label'));
  if (node.value !== '') heading.append(element('span', node.value, `value ${node.kind}`));
  heading.append(element('span', node.type, 'type'));
  const pin = element('button', isFavorite ? '★' : '☆', `favorite-button${isFavorite ? ' is-favorite' : ''}`);
  pin.type = 'button';
  pin.title = `${isFavorite ? 'Remove' : 'Add'} ${node.label} ${isFavorite ? 'from' : 'to'} favorites`;
  pin.setAttribute('aria-label', pin.title);
  pin.setAttribute('aria-pressed', String(isFavorite));
  pin.dataset.favoriteKey = favoriteKey;
  pin.addEventListener('click', event => {
    // Pinning a collection must not also toggle its enclosing <summary>.
    event.preventDefault();
    event.stopPropagation();
    if (favorites.has(favoriteKey)) favorites.delete(favoriteKey);
    else favorites.add(favoriteKey);
    saveFavorites();
    render();
  });
  favoriteButtons.set(favoriteKey, pin);
  heading.append(pin);
  if (Date.now() - (changedAt.get(fullKey) ?? 0) < 1500) heading.classList.add('changed');
  if (node.children.length) row.append(...children);
  return row;
}

function render() {
  // Filter auto-expansion is temporary and should not overwrite the user's saved tree state.
  if (!filterActive) saveExpansion();
  filterActive = Boolean(search.value.trim());
  const focusedFavorite = document.activeElement?.dataset.favoriteKey;
  favoriteButtons = new Map();
  updateFavoritesControls();
  const entry = sessions.get(selected);
  tree.replaceChildren();
  byId('warning').textContent = entry?.snapshot.status ?? '';
  if (!entry) { previousValues.clear(); updateStatus(); return; }
  const query = search.value.trim().toLowerCase();
  const nextValues = new Map();
  const scenes = new Map();
  const identities = new Map();
  for (const object of entry.snapshot.objects) {
    const identity = JSON.stringify([object.scene, object.path, object.type]);
    identities.set(identity, (identities.get(identity) ?? 0) + 1);
  }
  for (const object of entry.snapshot.objects) {
    const context = `${object.scene} ${object.path} ${object.type} ${object.id}`;
    const objectMatches = !query || context.toLowerCase().includes(query);
    const objectKey = JSON.stringify([selected, object.id]);
    // Normal scene/path/type identities survive Play restarts. If multiple components
    // share that identity, use session-local IDs rather than pinning the wrong instance.
    const identity = [object.scene, object.path, object.type];
    const favoritePath = [entry.snapshot.project, ...identity];
    if (identities.get(JSON.stringify(identity)) > 1) favoritePath.push({ session: selected, component: object.id });
    const nodes = object.members.map(node => renderValue(node, objectKey, query, objectMatches, nextValues, favoritePath)).filter(Boolean);
    if ((favoritesOnly || (query && !objectMatches)) && !nodes.length) continue;
    const sceneName = object.scene || '(unnamed scene)';
    if (!scenes.has(sceneName)) scenes.set(sceneName, new Map());
    const gameObjects = scenes.get(sceneName);
    if (!gameObjects.has(object.gameObjectId)) gameObjects.set(object.gameObjectId, { path: object.path, components: [] });
    const component = branch(objectKey, `${object.type} #${object.id}${object.active ? '' : ' (inactive/disabled)'}`, true);
    component.append(...nodes);
    gameObjects.get(object.gameObjectId).components.push(component);
  }
  for (const [sceneName, gameObjects] of scenes) {
    const sceneKey = JSON.stringify([selected, 'scene', sceneName]);
    const scene = branch(sceneKey, sceneName, true);
    for (const [id, { path, components }] of gameObjects) {
      const gameObject = branch(JSON.stringify([selected, 'gameObject', id]), `${path} #${id}`, true);
      gameObject.append(...components);
      scene.append(gameObject);
    }
    tree.append(scene);
  }
  if (!tree.childElementCount) {
    const message = favoritesOnly
      ? !favorites.size ? 'No favorites yet. Turn off Favorites only and click ☆ beside a variable.'
        : query ? 'No favorite values match your search.' : 'No favorites in this session. Turn off Favorites only to pin values; saved favorites may belong to another session or project.'
      : query ? 'No matching values.' : 'No monitored components found. Attach a script with [Monitor] members to a scene GameObject.';
    tree.append(element('p', message));
  }
  previousValues = nextValues;
  for (const key of changedAt.keys()) if (!nextValues.has(key)) changedAt.delete(key);
  // Removed objects must not accumulate UI state indefinitely.
  const visibleBranches = new Set([...tree.querySelectorAll('details')].map(details => details.dataset.key));
  for (const key of knownBranches) {
    if (!visibleBranches.has(key) && !filterActive && !favoritesOnly) {
      knownBranches.delete(key);
      expanded.delete(key);
    }
  }
  if (focusedFavorite) (favoriteButtons.get(focusedFavorite) ?? byId('favorites-only')).focus({ preventScroll: true });
  updateStatus();
}

function updateStatus() {
  byId('connection').textContent = connected ? 'Connected to local viewer server' : 'Viewer server disconnected — reconnecting…';
  byId('connection').classList.toggle('stale', !connected);
  const entry = sessions.get(selected);
  if (!entry) {
    byId('sample').textContent = 'Waiting for Unity samples. Attach an annotated script to a GameObject and enter Play mode.';
    byId('sample').classList.remove('stale');
    return;
  }
  const age = Math.max(0, (Date.now() - entry.receivedAt) / 1000);
  const snapshot = entry.snapshot;
  byId('sample').textContent = `${age > 3 ? 'No recent samples · ' : ''}Last received ${age.toFixed(1)}s ago · sample #${snapshot.sequence} · game time ${snapshot.elapsedSeconds.toFixed(1)}s · captured ${snapshot.capturedAt}`;
  byId('sample').classList.toggle('stale', age > 3);
}

selector.addEventListener('change', () => { selectSession(selector.value); render(); });
search.addEventListener('input', render);
byId('favorites-only').addEventListener('click', () => { favoritesOnly = !favoritesOnly; render(); });
byId('clear-favorites').addEventListener('click', () => { favorites.clear(); saveFavorites(); render(); });
byId('expand').addEventListener('click', () => { for (const details of tree.querySelectorAll('details')) { details.open = true; expanded.add(details.dataset.key); } });
byId('collapse').addEventListener('click', () => { for (const details of tree.querySelectorAll('details')) { details.open = false; expanded.delete(details.dataset.key); } });

updateFavoritesControls();
const events = new EventSource('/api/events');
events.onopen = () => { connected = true; updateStatus(); };
events.onerror = () => { connected = false; updateStatus(); };
events.addEventListener('state', event => {
  sessions.clear();
  for (const entry of JSON.parse(event.data).sessions) sessions.set(entry.snapshot.session, entry);
  updateOptions();
  render();
});
events.addEventListener('snapshot', event => {
  const entry = JSON.parse(event.data);
  const isNewSession = !sessions.has(entry.snapshot.session);
  const currentProject = sessions.get(selected)?.snapshot.project;
  sessions.set(entry.snapshot.session, entry);
  // Follow a new Play session for the selected project instead of displaying stale previous-run data.
  if (isNewSession && currentProject === entry.snapshot.project) selectSession(entry.snapshot.session);
  updateOptions();
  if (entry.snapshot.session === selected) render();
});
events.addEventListener('remove', event => {
  sessions.delete(JSON.parse(event.data).session);
  updateOptions();
  render();
});
setInterval(() => {
  updateStatus();
  for (const row of tree.querySelectorAll('.changed')) {
    const key = row.dataset.valueKey;
    if (!key || Date.now() - (changedAt.get(key) ?? 0) >= 1500) row.classList.remove('changed');
  }
}, 500);
