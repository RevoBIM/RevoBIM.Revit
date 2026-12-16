// The 3D side of Inspect and match. The app sends the file and the groups (Viewer3D.cs); this shows them and sends back what is chosen.
// Every element's colour and state is one dot of a small picture on the graphics card, so isolating or recolouring never touches the shapes.
import * as T from './lib/three.module.js';

const $ = id => document.getElementById(id);
const host = window.chrome && window.chrome.webview;
const tell = message => { if (host) host.postMessage(message); };
const HIDDEN = 0, GHOST = 128, SOLID = 255, PICKED = 200, WIDE = 2048;

// ============================================================ the stage

const canvas = $('view'), stage = $('stage');
const gl = new T.WebGLRenderer({ canvas, antialias: true, alpha: true, powerPreference: 'high-performance' });
gl.setClearColor(0, 0);
gl.sortObjects = false;
const scene = new T.Scene(), solids = new T.Group(), ghosts = new T.Group();
scene.add(ghosts, solids); // in this order, so nothing transparent is ever drawn over what is isolated
const eye = new T.PerspectiveCamera(50, 1, 0.1, 1000), flat = new T.OrthographicCamera(-1, 1, 1, -1, 0.1, 1000);
let parallel = false, reach = 10; // how far off the thing being looked at is
const camera = () => parallel ? flat : eye;
const up = new T.Vector3(0, 1, 0);

const shared = { states: { value: null }, low: { value: new T.Vector3(-1e9, -1e9, -1e9) }, high: { value: new T.Vector3(1e9, 1e9, 1e9) }, ghost: { value: 0.1 } };
const corner = `
precision highp float; precision highp int; precision highp sampler2D;
uniform mat4 modelViewMatrix, projectionMatrix; uniform mat3 normalMatrix; uniform sampler2D states;
in vec3 position; in vec3 normal; in uint owner;
out vec3 place, facing; flat out vec4 paint; flat out uint who;
void main() {
  vec4 state = texelFetch(states, ivec2(int(owner) % ${WIDE}, int(owner) / ${WIDE}), 0);
  int kind = int(state.a * 255.0 + 0.5);
  if (!(WANTED)) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); return; }
  paint = vec4(state.rgb, float(kind)); who = owner; place = position; facing = normalMatrix * normal;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;
const dot = body => `
precision highp float; precision highp int;
uniform vec3 low, high; uniform float ghost;
in vec3 place, facing; flat in vec4 paint; flat in uint who;
out vec4 colour;
void main() {
  if (any(lessThan(place, low)) || any(greaterThan(place, high))) discard;
  float light = 0.42 + 0.58 * abs(dot(normalize(facing + vec3(0.0, 0.0, 1e-5)), normalize(vec3(0.35, 0.55, 1.0))));
  ${body}
}`;
const material = (wanted, body, more) => new T.RawShaderMaterial({ glslVersion: T.GLSL3, vertexShader: corner.replace('WANTED', wanted), fragmentShader: dot(body), uniforms: shared, side: T.DoubleSide, ...more });
const solidLook = material('kind >= 200', 'colour = vec4(paint.a < 220.0 ? mix(paint.rgb * light, vec3(1.0, 0.85, 0.1), 0.75) : paint.rgb * light, 1.0);');
const ghostLook = material('kind == 128', 'colour = vec4(paint.rgb * light * ghost, ghost);', { depthWrite: false, premultipliedAlpha: true, blending: T.CustomBlending, blendSrc: T.OneFactor, blendDst: T.OneMinusSrcAlphaFactor });
const pickLook = material('kind >= 200', 'colour = vec4(place, float(who) + 1.0);', { blending: T.NoBlending });
const spot = new T.WebGLRenderTarget(1, 1, { type: T.FloatType, format: T.RGBAFormat, minFilter: T.NearestFilter, magFilter: T.NearestFilter });

let dirty = true;
const redraw = () => { dirty = true; };
let width = 1, height = 1;
function resize() {
  width = Math.max(1, stage.clientWidth); height = Math.max(1, stage.clientHeight);
  gl.setPixelRatio(Math.min(devicePixelRatio, 2));
  gl.setSize(width, height, false);
  redraw();
}
new ResizeObserver(resize).observe(stage);

// ============================================================ the model

let worker = null, ids = new Uint32Array(0), boxes = null, colours = null, states = null, dots = null, byId = new Map(), whole = null, faces = 0;

function clear() {
  if (worker) worker.terminate();
  worker = null;
  for (const mesh of solids.children) mesh.geometry.dispose();
  solids.clear(); ghosts.clear();
  if (states) states.dispose();
  ids = new Uint32Array(0); states = dots = boxes = whole = null; byId = new Map();
  hidden.clear(); picked = -1; here = null; measures.length = 0; first = null;
  $('info').hidden = true;
  redraw();
}

function load(url, name) {
  clear();
  document.body.dataset.ready = '';
  $('wait').hidden = false;
  say('Opening ' + name + '...', 0);
  const mine = worker = new Worker('loader.js', { type: 'module' });
  worker.onerror = e => fail(e.message || 'The viewer could not start');
  worker.onmessage = e => {
    if (mine !== worker) return;
    const m = e.data;
    if (m.type === 'progress') say(m.stage, m.share);
    else if (m.type === 'lump') add(m.lump);
    else if (m.type === 'failed') fail(m.text);
    else if (m.type === 'done') {
      worker.terminate(); worker = null;
      ids = m.ids; boxes = m.boxes; colours = m.colours; faces = m.faces;
      ids.forEach((id, index) => byId.set(id, index));
      const tall = Math.max(1, Math.ceil(ids.length / WIDE));
      dots = new Uint8Array(WIDE * tall * 4);
      states = new T.DataTexture(dots, WIDE, tall, T.RGBAFormat, T.UnsignedByteType);
      states.minFilter = states.magFilter = T.NearestFilter;
      shared.states.value = states;
      whole = bounds(null);
      resetCut();
      $('wait').hidden = true;
      if (!ids.length) { $('wait').hidden = false; say('There is nothing to show in this file.', 1); }
      join();
      colour();
      go('home', true);
      tell({ type: 'loaded', elements: ids.length, faces });
      document.body.dataset.ready = 'yes';
    }
  };
  worker.postMessage({ url });
}
function say(text, share) { $('waitText').textContent = text; $('waitBar').hidden = share >= 1; $('waitBar').firstChild.style.width = share * 100 + '%'; }
function fail(text) {
  if (worker) worker.terminate();
  worker = null;
  $('wait').hidden = false;
  say('This model could not be shown in 3D. ' + text, 1);
  tell({ type: 'failed', text });
  document.body.dataset.ready = 'failed';
}

function add(lump) {
  const g = new T.BufferGeometry();
  g.setAttribute('position', new T.BufferAttribute(lump.points, 3));
  g.setAttribute('normal', new T.BufferAttribute(lump.normals, 4, true));
  const owner = new T.BufferAttribute(lump.owners, 1);
  owner.gpuType = T.IntType;
  g.setAttribute('owner', owner);
  g.setIndex(new T.BufferAttribute(lump.triangles, 1));
  const box = new T.Box3(new T.Vector3(...lump.box.slice(0, 3)), new T.Vector3(...lump.box.slice(3)));
  g.boundingBox = box;
  g.boundingSphere = box.getBoundingSphere(new T.Sphere());
  // Once it is on the graphics card, a second copy here is only a waste of memory.
  for (const part of [g.attributes.position, g.attributes.normal, g.attributes.owner, g.index]) part.onUpload(function () { this.array = null; });
  solids.add(new T.Mesh(g, solidLook));
  ghosts.add(new T.Mesh(g, ghostLook));
}

/** The box round some elements. Odd ones far off from all the rest, such as a survey point, are left out of the whole model's. */
function bounds(some) {
  const list = some || ids.map((_, index) => index);
  const box = new T.Box3();
  if (!list.length) return box;
  const at = (index, axis) => (boxes[index * 6 + axis] + boxes[index * 6 + axis + 3]) / 2;
  let keep = () => true;
  if (!some && list.length > 20) {
    const middle = [0, 1, 2].map(axis => Float32Array.from(list, index => at(index, axis)).sort()[list.length >> 1]);
    const off = index => Math.hypot(at(index, 0) - middle[0], at(index, 1) - middle[1], at(index, 2) - middle[2]);
    const limit = Float32Array.from(list, off).sort()[Math.floor(list.length * 0.95)] * 6 + 5;
    keep = index => off(index) <= limit;
  }
  for (const index of list) if (keep(index)) {
    const b = index * 6;
    box.min.min(new T.Vector3(boxes[b], boxes[b + 1], boxes[b + 2]));
    box.max.max(new T.Vector3(boxes[b + 3], boxes[b + 4], boxes[b + 5]));
  }
  return box;
}

// ============================================================ colours and states

let rows = [], chosen = new Set(), hidden = new Set(), picked = -1, ifcColours = false, owner = new Map();
const shades = new Map();
let few = []; // what is isolated, when it is little enough to be lost among the rest: an outline is drawn round each

/** A colour of its own for every place in the list: round the wheel by the golden angle, with the lightness and strength changing too. */
function shade(number) {
  if (shades.has(number)) return shades.get(number);
  const used = new Set(shades.values());
  for (let extra = 0; ; extra++) {
    const c = new T.Color().setHSL((number * 0.618034 + extra * 0.013) % 1, [0.78, 0.6, 0.95][Math.floor(number / 7) % 3], [0.56, 0.42, 0.7, 0.5][Math.floor(number / 5) % 4], T.LinearSRGBColorSpace);
    const hex = '#' + [c.r, c.g, c.b].map(part => Math.round(part * 255).toString(16).padStart(2, '0')).join('');
    if (used.has(hex)) continue;
    shades.set(number, hex);
    return hex;
  }
}

function colour() {
  if (!dots) return;
  const any = chosen.size > 0;
  for (let i = 0; i < ids.length; i++) {
    const row = owner.get(i);
    const hex = ifcColours || !row ? (ifcColours ? colours[i] : 0x9aa4b2) : parseInt(row.colour.slice(1), 16);
    const there = row && (!any || chosen.has(row.key)) && (!lostOnly || row.lostThere.has(i));
    dots[i * 4] = hex >> 16; dots[i * 4 + 1] = hex >> 8 & 255; dots[i * 4 + 2] = hex & 255;
    dots[i * 4 + 3] = hidden.has(i) ? HIDDEN : i === picked ? PICKED : there ? SOLID : GHOST;
  }
  states.needsUpdate = true;
  few = [];
  if (any) for (let i = 0; i < ids.length && few.length <= 25; i++) if (dots[i * 4 + 3] >= PICKED) few.push(i);
  if (few.length > 25) few = [];
  redraw();
  const shown = any ? rows.filter(row => chosen.has(row.key)) : rows;
  const count = shown.reduce((sum, row) => sum + (lostOnly ? row.lostThere.size : row.there.length), 0), without = shown.reduce((sum, row) => sum + row.count - row.there.length, 0);
  $('foot').textContent = (any ? shown.length + ' ' + thing(shown.length) + ' isolated: ' : 'Whole model: ') + count.toLocaleString('en-GB') + (count === 1 ? ' element' : ' elements') +
    (without ? ', ' + without.toLocaleString('en-GB') + ' more have no shape the viewer can draw' : '') + (hidden.size ? ', ' + hidden.size.toLocaleString('en-GB') + ' hidden' : '');
}

// ============================================================ the list

let picks = [], lostOnly = false, last = null;
let review = false; // a Revit model to look over: what stands out is Generic Models, and nothing is chosen here
const thing = count => review && $('way').value === '0' ? (count === 1 ? 'category' : 'categories') : count === 1 ? 'group' : 'groups';
let here = null; // the key of the group of the element clicked in 3D

function take(message) {
  const before = $('way').dataset.key;
  $('way').replaceChildren(...message.ways.map((title, index) => new Option(title, index, false, index === message.way)));
  $('way').dataset.key = message.file + '|' + message.way;
  if (before !== $('way').dataset.key) { chosen.clear(); shades.clear(); last = null; }
  picks = message.picks;
  if (!$('manyPick').options.length) $('manyPick').append(...options(''));
  rows = message.rows.map(row => ({ ...row, colour: shade(row.number), there: [] }));
  const known = new Set(rows.map(row => row.key));
  for (const key of chosen) if (!known.has(key)) chosen.delete(key);
  join();
  fill();
  colour();
}
function join() {
  owner = new Map();
  for (const row of rows) { row.there = row.ids.map(id => byId.get(id)).filter(index => index !== undefined); row.lostThere = new Set(row.lostIds.map(id => byId.get(id))); for (const index of row.there) owner.set(index, row); }
}
function update(message) {
  const by = new Map(message.rows.map(row => [row.key, row]));
  for (const row of rows) { Object.assign(row, by.get(row.key) || {}); row.lostThere = new Set(row.lostIds.map(id => byId.get(id))); if (lostOnly && !row.lost) chosen.delete(row.key); }
  fill();
  colour();
}
const options = value => [new Option('Choose a category', '', false, !value), ...picks.map(pick => new Option(pick[0], pick[1], false, pick[1] === value))];
const visible = () => { const words = $('find').value.trim().toLowerCase(); return rows.filter(row => row.key === here || (!lostOnly || row.lost) && (!words || (row.title + ' ' + row.now + ' ' + row.choiceName).toLowerCase().includes(words))); };

function fill() {
  const lost = rows.reduce((sum, row) => sum + (row.lost || 0), 0);
  $('lost').textContent = review ? (lost ? 'Generic Models (' + lost.toLocaleString('en-GB') + ')' : 'No Generic Models') : lost ? 'Not matched (' + lost.toLocaleString('en-GB') + ')' : 'All matched';
  if (!lost) lostOnly = false;
  $('lost').disabled = !lost;
  $('lost').classList.toggle('on', lostOnly);
  const at = $('list').scrollTop, shown = visible();
  $('list').replaceChildren(...shown.map(line));
  if (!shown.length) { const empty = document.createElement('div'); empty.className = 'empty'; empty.textContent = rows.length ? 'No group fits the search.' : 'No groups to show.'; $('list').append(empty); }
  $('list').scrollTop = at;
  mark();
}
function line(row) {
  const div = document.createElement('div');
  div.className = 'row' + (row.lost ? ' lost' : '');
  div.dataset.key = row.key;
  div.setAttribute('role', 'option');
  const without = row.lost ? (row.lost < row.count ? row.lost.toLocaleString('en-GB') + ' not matched' : 'Not matched') : 'Automatic';
  const part = (tag, name, text, title) => { const e = document.createElement(tag); e.className = name; if (text !== undefined) e.textContent = text; if (title) e.title = title; return e; };
  const tick = part('input', ''); tick.type = 'checkbox'; tick.tabIndex = -1; tick.title = 'Add to what is isolated';
  const chip = part('span', 'chip'); chip.style.background = row.colour;
  const more = part('div', 'more'), select = part('select', '');
  if (row.key && !review) {
    select.append(new Option(row.choice ? row.choiceName : without, row.choice || ''));
    // A hundred categories in every line would make a long list slow, so a line gets them when it is asked.
    const open = () => { if (select.options.length > 1) return; const now = row.choice || ''; select.replaceChildren(new Option(without, ''), ...picks.map(pick => new Option(pick[0], pick[1]))); if (now && !picks.some(pick => pick[1] === now)) select.add(new Option(row.choiceName, now), 1); select.selectedIndex = Math.max(0, [...select.options].findIndex(one => one.value === now && (!now || one.text === row.choiceName))); };
    select.addEventListener('pointerdown', open); select.addEventListener('focus', open);
    select.addEventListener('change', () => tell({ type: 'choose', keys: [row.key], value: select.value, rest: lostOnly }));
    more.append(select);
  }
  more.append(part('span', 'now', row.now, (review ? '' : 'Ends up in ') + row.now));
  if (row.hint && row.key && row.hint !== row.now) {
    const hint = part('button', 'hint', row.hint + '?', 'Suggested from its name. Click to use it.');
    hint.onclick = e => { e.stopPropagation(); tell({ type: 'choose', keys: [row.key], value: row.hintValue, rest: lostOnly }); };
    more.append(hint);
  }
  div.append(tick, chip, part('span', 'name', row.title, row.title), part('span', 'count', row.count.toLocaleString('en-GB')), more);
  div.addEventListener('click', e => {
    if (e.target === select || e.target.tagName === 'OPTION') return;
    const keys = visible().map(one => one.key);
    if (e.shiftKey && last !== null && keys.includes(last)) {
      const [a, b] = [keys.indexOf(last), keys.indexOf(row.key)].sort((x, y) => x - y);
      if (!e.ctrlKey) chosen.clear();
      for (const key of keys.slice(a, b + 1)) chosen.add(key);
    } else if (e.ctrlKey || e.target === tick) { if (!chosen.delete(row.key)) chosen.add(row.key); last = row.key; }
    else { const only = chosen.size === 1 && chosen.has(row.key); chosen.clear(); if (!only) chosen.add(row.key); last = row.key; }
    isolate(true);
  });
  return div;
}
function mark() {
  for (const div of $('list').children) {
    const on = chosen.has(div.dataset.key);
    div.classList.toggle('on', on); div.classList.toggle('here', div.dataset.key === here); div.setAttribute('aria-selected', on);
    if (div.firstChild.type === 'checkbox') div.firstChild.checked = on;
  }
  if (review) {
    const row = !chosen.size && rows.find(one => one.key === here);
    $('manyText').textContent = chosen.size ? chosen.size + ' ' + thing(chosen.size) + ' isolated. Ctrl click adds or takes away, Clear shows the whole model.' :
      row ? 'The element you clicked is in ' + row.title + '. Click it in the list to isolate it.' : 'Click a ' + thing(1) + ' to isolate it. Ctrl or Shift click for several.';
    $('none').disabled = !chosen.size;
    return;
  }
  const keys = aimed(), clicked = !chosen.size && rows.find(row => row.key === here);
  $('manyText').textContent = chosen.size ? chosen.size + (chosen.size === 1 ? ' group' : ' groups') + ' isolated. Give ' + (chosen.size === 1 ? 'it' : 'them all') + ' a Revit category' + (lostOnly ? ' (the not matched elements only):' : ':') :
    clicked ? (clicked.key ? 'You clicked an element of ' + clicked.title + '. Give the group a Revit category:' : 'The element you clicked has nothing given here. Try another Group by.') : 'Click a group to isolate it. Ctrl or Shift click for several.';
  $('manyGo').disabled = !keys.length || !$('manyPick').value;
  $('none').disabled = !chosen.size;
}
/** The groups a category chosen at the foot of the list is for: the isolated ones or, with none, the one clicked in 3D. */
const aimed = () => rows.filter(row => row.key && (chosen.size ? chosen.has(row.key) : row.key === here));
function isolate(look) { mark(); colour(); if (look && chosen.size) fit(); }

$('way').onchange = () => tell({ type: 'way', index: +$('way').value });
$('find').oninput = fill;
$('lost').onclick = () => { lostOnly = !lostOnly; chosen.clear(); if (lostOnly) for (const row of rows) if (row.lost) chosen.add(row.key); fill(); isolate(true); };
$('all').onclick = () => { chosen = new Set(visible().map(row => row.key)); isolate(true); };
$('none').onclick = () => { chosen.clear(); isolate(false); };
$('manyPick').onchange = mark;
$('manyGo').onclick = () => tell({ type: 'choose', keys: aimed().map(row => row.key), value: $('manyPick').value, rest: lostOnly });

// ============================================================ looking

const ray = (x, y) => { const c = camera(), p = new T.Vector3(x / width * 2 - 1, 1 - y / height * 2, 0.5).unproject(c); return parallel ? new T.Vector3(0, 0, -1).applyQuaternion(c.quaternion) : p.sub(c.position).normalize(); };
const ahead = () => new T.Vector3(0, 0, -1).applyQuaternion(eye.quaternion);
const target = () => ahead().multiplyScalar(reach).add(eye.position);

/** What is under a point of the screen: {index, place}, or null. */
function under(x, y) {
  if (!ids.length) return null;
  sync();
  const c = camera();
  c.setViewOffset(width, height, x, y, 1, 1);
  ghosts.visible = false;
  scene.overrideMaterial = pickLook;
  gl.setRenderTarget(spot);
  gl.render(scene, c);
  const out = new Float32Array(4);
  gl.readRenderTargetPixels(spot, 0, 0, 1, 1, out);
  gl.setRenderTarget(null);
  scene.overrideMaterial = null;
  ghosts.visible = true;
  c.clearViewOffset();
  return out[3] > 0 ? { index: Math.round(out[3]) - 1, place: new T.Vector3(out[0], out[1], out[2]) } : null;
}

/** The two cameras follow the one place and direction. */
function sync() {
  const far = whole && !whole.isEmpty() ? whole.distanceToPoint(eye.position) + whole.getSize(new T.Vector3()).length() * 1.6 + 10 : 1000;
  eye.aspect = width / height;
  eye.far = far * 1.5; eye.near = Math.max(0.03, Math.min(reach / 60, eye.far / 8000));
  eye.updateProjectionMatrix();
  const half = reach * Math.tan(eye.fov * Math.PI / 360);
  flat.position.copy(eye.position); flat.quaternion.copy(eye.quaternion);
  flat.top = half; flat.bottom = -half; flat.right = half * eye.aspect; flat.left = -flat.right;
  flat.near = -eye.far; flat.far = eye.far;
  flat.updateProjectionMatrix();
  eye.updateMatrixWorld(); flat.updateMatrixWorld();
}

const views = { home: [1, 0.8, 1], front: [0, 0, 1], back: [0, 0, -1], right: [1, 0, 0], left: [-1, 0, 0], top: [0, 1, 0.0001], bottom: [0, -1, 0.0001] };
let glide = null;
function look(box, from, jump) {
  if (!box || box.isEmpty()) return;
  const middle = box.getCenter(new T.Vector3());
  const turn = new T.Quaternion().setFromRotationMatrix(new T.Matrix4().lookAt(from, new T.Vector3(), up)), back = turn.clone().invert();
  // Near enough for the box's corners to just fit, with room for the buttons.
  const high = Math.tan(eye.fov * Math.PI / 360) * 0.86, wide = high * width / height;
  let far = 1;
  for (let n = 0; n < 8; n++) {
    const p = new T.Vector3(n & 1 ? box.max.x : box.min.x, n & 2 ? box.max.y : box.min.y, n & 4 ? box.max.z : box.min.z).sub(middle).applyQuaternion(back);
    far = Math.max(far, (parallel ? 0 : p.z) + Math.max(Math.abs(p.x) / wide, Math.abs(p.y) / high));
  }
  const place = middle.addScaledVector(from, far);
  if (jump) { eye.position.copy(place); eye.quaternion.copy(turn); reach = far; redraw(); return; }
  glide = { at: performance.now(), p0: eye.position.clone(), q0: eye.quaternion.clone(), r0: reach, p1: place, q1: turn, r1: far };
  redraw();
}
/** Everything isolated or, with nothing isolated, the model. A picked element comes first. */
const wanted = () => {
  if (picked >= 0) return bounds([picked]);
  if (!chosen.size) return whole;
  const some = rows.filter(row => chosen.has(row.key)).flatMap(row => lostOnly ? [...row.lostThere] : row.there).filter(index => !hidden.has(index));
  return some.length ? bounds(some) : whole;
};
const fit = () => look(wanted(), ahead().negate());
const go = (view, jump) => look(view === 'home' ? whole : wanted(), new T.Vector3(...views[view]).normalize(), jump);

let mode = 'orbit', drag = null, first = null;
const keys = new Set(), measures = [];
function setMode(next) {
  mode = next;
  for (const b of document.querySelectorAll('[data-mode]')) b.classList.toggle('on', b.dataset.mode === mode);
  canvas.style.cursor = { pan: 'grab', window: 'crosshair', measure: 'crosshair', walk: 'move' }[mode] || 'default';
  if (mode === 'walk' && parallel) $('ortho').click();
}
for (const b of document.querySelectorAll('[data-mode]')) b.onclick = () => { setMode(b.dataset.mode); canvas.focus(); };

canvas.tabIndex = 0;
canvas.oncontextmenu = e => e.preventDefault();
canvas.addEventListener('pointerdown', e => {
  canvas.focus();
  try { canvas.setPointerCapture(e.pointerId); } catch { /* it has been let go already */ }
  glide = null;
  const x = e.offsetX, y = e.offsetY, hit = under(x, y);
  const does = e.button === 1 ? (e.shiftKey ? 'orbit' : 'pan') : e.button === 2 ? 'pan' : mode === 'measure' ? 'orbit' : mode === 'walk' ? 'turn' : mode;
  if (hit && !parallel) reach = Math.max(0.2, hit.place.clone().sub(eye.position).dot(ahead()));
  drag = { does, button: e.button, x, y, x0: x, y0: y, moved: false, pivot: hit ? hit.place : target(), hit };
  e.preventDefault();
});
canvas.addEventListener('pointermove', e => {
  if (!drag) return;
  const x = e.offsetX, y = e.offsetY, dx = x - drag.x, dy = y - drag.y;
  if (!drag.moved && Math.hypot(x - drag.x0, y - drag.y0) < 4) return;
  drag.moved = true; drag.x = x; drag.y = y;
  if (drag.does === 'orbit' || drag.does === 'turn') {
    const speed = drag.does === 'turn' ? 0.0028 : 0.006, pivot = drag.does === 'turn' ? eye.position.clone() : drag.pivot;
    const yaw = new T.Quaternion().setFromAxisAngle(up, -dx * speed);
    const side = new T.Vector3(1, 0, 0).applyQuaternion(eye.quaternion), tip = Math.asin(T.MathUtils.clamp(ahead().y, -1, 1));
    const pitch = new T.Quaternion().setFromAxisAngle(side, T.MathUtils.clamp(tip - dy * speed, -1.5705, 1.5705) - tip);
    const turn = yaw.multiply(pitch);
    eye.position.sub(pivot).applyQuaternion(turn).add(pivot);
    eye.quaternion.premultiply(turn).normalize();
  } else if (drag.does === 'pan') {
    const step = 2 * reach * Math.tan(eye.fov * Math.PI / 360) / height;
    eye.position.add(new T.Vector3(-dx * step, dy * step, 0).applyQuaternion(eye.quaternion));
  } else if (drag.does === 'window') {
    const band = $('band').style;
    band.display = 'block'; band.left = Math.min(x, drag.x0) + 'px'; band.top = Math.min(y, drag.y0) + 'px'; band.width = Math.abs(x - drag.x0) + 'px'; band.height = Math.abs(y - drag.y0) + 'px';
  }
  redraw();
});
canvas.addEventListener('pointerup', e => {
  const was = drag;
  drag = null;
  $('band').style.display = 'none';
  if (!was) return;
  if (was.does === 'window' && was.moved) {
    const cx = (was.x0 + e.offsetX) / 2, cy = (was.y0 + e.offsetY) / 2, share = Math.max(Math.abs(e.offsetX - was.x0) / width, Math.abs(e.offsetY - was.y0) / height);
    const hit = under(cx, cy), deep = hit && !parallel ? hit.place.clone().sub(eye.position).dot(ahead()) : reach;
    const half = deep * Math.tan(eye.fov * Math.PI / 360), next = Math.max(0.2, deep * Math.max(0.01, share));
    const middle = new T.Vector3((cx / width * 2 - 1) * half * width / height, (1 - cy / height * 2) * half, -deep).applyQuaternion(eye.quaternion).add(eye.position);
    glide = { at: performance.now(), p0: eye.position.clone(), q0: eye.quaternion.clone(), r0: deep, p1: middle.addScaledVector(ahead(), -next), q1: eye.quaternion.clone(), r1: next };
    setMode('orbit');
  } else if (!was.moved && was.button === 0) {
    if (mode === 'measure') { if (was.hit) measure(was.hit.place); } else pick(was.hit ? was.hit.index : -1);
  }
  redraw();
});
canvas.addEventListener('pointercancel', () => { drag = null; $('band').style.display = 'none'; });
canvas.addEventListener('dblclick', () => { if (picked >= 0 && mode !== 'measure') fit(); });
let wheel = null;
canvas.addEventListener('wheel', e => {
  e.preventDefault();
  glide = null;
  const now = performance.now();
  // One look at what is under the pointer is enough while it stays there.
  if (!wheel || now - wheel.at > 400 || Math.hypot(e.offsetX - wheel.x, e.offsetY - wheel.y) > 3) {
    const hit = under(e.offsetX, e.offsetY), way = ray(e.offsetX, e.offsetY);
    let place = hit && hit.place;
    if (!place) {
      const half = reach * Math.tan(eye.fov * Math.PI / 360);
      place = parallel ? new T.Vector3((e.offsetX / width * 2 - 1) * half * width / height, (1 - e.offsetY / height * 2) * half, -reach).applyQuaternion(eye.quaternion).add(eye.position)
                       : way.multiplyScalar(reach).add(eye.position);
    } else if (!parallel) reach = Math.max(0.2, place.clone().sub(eye.position).dot(ahead()));
    wheel = { x: e.offsetX, y: e.offsetY, place };
  }
  wheel.at = now;
  const f = Math.pow(0.85, -Math.sign(e.deltaY) * Math.min(3, Math.max(1, Math.abs(e.deltaY) / 100))), next = Math.max(0.15, reach * f);
  const g = next / reach;
  const p = wheel.place;
  if (parallel) {
    // Slides across only: going nearer changes nothing in a parallel view but how much of it is seen.
    const off = p.clone().sub(eye.position), deep = ahead().multiplyScalar(off.dot(ahead()));
    eye.position.add(off.sub(deep).multiplyScalar(1 - g));
    eye.position.addScaledVector(ahead(), reach - next);
  } else eye.position.lerp(p, 1 - g);
  reach = next;
  redraw();
}, { passive: false });

addEventListener('keydown', e => {
  if (/^(INPUT|SELECT)$/.test(e.target.tagName) && e.target.type !== 'checkbox' && e.target.type !== 'range') return;
  const key = e.key.toLowerCase();
  if (mode === 'walk' && /^([wasdqe]|arrow.*)$/.test(key) && !e.ctrlKey) { keys.add(key); e.preventDefault(); redraw(); return; }
  if (e.ctrlKey || e.altKey) return;
  const n = '12345'.indexOf(key);
  if (n >= 0) setMode(['orbit', 'pan', 'window', 'walk', 'measure'][n]);
  else if (key === 'f') fit();
  else if (key === 'home') go('home');
  else if (key === 'p') $('ortho').click();
  else if (key === 'h' || key === 'delete') $('hide').click();
  else if (key === 'escape') { if (first || measures.length) { first = null; measures.length = 0; } else if (picked >= 0) pick(-1); else if (mode !== 'orbit') setMode('orbit'); else if (chosen.size) $('none').click(); redraw(); }
  else return;
  e.preventDefault();
});
addEventListener('keyup', e => { keys.delete(e.key.toLowerCase()); if (e.key === 'Shift') return; });
addEventListener('blur', () => keys.clear());

for (const b of document.querySelectorAll('[data-face]')) b.onclick = () => go(b.dataset.face);
$('fit').onclick = fit;
$('home').onclick = () => go('home');
$('ortho').onclick = () => { parallel = !parallel; $('ortho').textContent = parallel ? 'Parallel' : 'Perspective'; redraw(); };
$('ghost').oninput = () => { shared.ghost.value = $('ghost').value / 100; redraw(); };
$('paint').onclick = () => { ifcColours = !ifcColours; $('paint').textContent = ifcColours ? (review ? 'Model colours' : 'IFC colours') : 'Group colours'; colour(); };
$('hide').onclick = () => {
  if (picked >= 0) { hidden.add(picked); pick(-1); }
  else if (chosen.size) { for (const row of rows) if (chosen.has(row.key)) for (const index of row.there) hidden.add(index); chosen.clear(); isolate(false); }
};
$('show').onclick = () => { hidden.clear(); colour(); };

// ============================================================ one element

function pick(index) {
  picked = index;
  const row = owner.get(index);
  here = row ? row.key : null;
  colour();
  // One the search had left out is brought into the list, and goes again with the next click.
  const inList = new Set([...$('list').children].map(div => div.dataset.key)), wants = new Set(visible().map(one => one.key));
  if (inList.size !== wants.size || [...wants].some(key => !inList.has(key))) fill(); else mark();
  const line = row && [...$('list').children].find(div => div.dataset.key === here);
  if (line) line.scrollIntoView({ block: 'center' });
  if (index < 0) { $('info').hidden = true; return; }
  $('infoGroup').textContent = row ? 'Isolate its group: ' + row.title : '';
  $('infoName').textContent = '#' + ids[index];
  $('infoFacts').replaceChildren();
  $('infoGroup').hidden = !row;
  $('info').hidden = false;
  tell({ type: 'facts', id: ids[index] });
}
function facts(message) {
  if (picked < 0 || ids[picked] !== message.id) return;
  $('infoName').textContent = message.name;
  $('infoFacts').replaceChildren(...message.facts.map(pair => { const d = document.createElement('div'), b = document.createElement('b'), s = document.createElement('span'); b.textContent = pair[0]; s.textContent = pair[1]; d.append(b, s); return d; }));
}
$('infoClose').onclick = () => pick(-1);
$('infoGroup').onclick = () => {
  const row = owner.get(picked);
  if (!row) return;
  if (!visible().includes(row)) { $('find').value = ''; lostOnly = false; fill(); }
  chosen = new Set([row.key]); last = row.key;
  pick(-1);
  isolate(true);
  const div = [...$('list').children].find(one => one.dataset.key === row.key);
  if (div) div.scrollIntoView({ block: 'nearest' });
};

// ============================================================ measuring and cutting

function measure(place) { if (first) { measures.push([first, place]); first = null; } else first = place; redraw(); }
function drawMeasures() {
  const c = camera();
  const at = p => { const q = p.clone().project(c); return q.z > 1 || q.z < -1 ? null : [(q.x + 1) / 2 * width, (1 - q.y) / 2 * height]; };
  const far = value => value >= 1 ? value.toFixed(3) + ' m' : Math.round(value * 1000) + ' mm';
  let svg = '';
  for (const index of few) {
    let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity, seen = true;
    for (let n = 0; n < 8 && seen; n++) {
      const q = at(new T.Vector3(boxes[index * 6 + (n & 1 ? 3 : 0)], boxes[index * 6 + (n & 2 ? 4 : 1)], boxes[index * 6 + (n & 4 ? 5 : 2)]));
      if (!q) { seen = false; break; }
      x0 = Math.min(x0, q[0]); x1 = Math.max(x1, q[0]); y0 = Math.min(y0, q[1]); y1 = Math.max(y1, q[1]);
    }
    if (seen) svg += `<rect x="${x0 - 6}" y="${y0 - 6}" width="${x1 - x0 + 12}" height="${y1 - y0 + 12}" rx="3"/>`;
  }
  const tags = [];
  for (const [a, b] of [...measures, ...(first ? [[first, first]] : [])]) {
    const p = at(a), q = at(b);
    if (!p || !q) continue;
    svg += `<line x1="${p[0]}" y1="${p[1]}" x2="${q[0]}" y2="${q[1]}"/><circle cx="${p[0]}" cy="${p[1]}" r="4"/><circle cx="${q[0]}" cy="${q[1]}" r="4"/>`;
    if (a === b) continue;
    const tag = document.createElement('div');
    tag.textContent = far(a.distanceTo(b)) + '   (across ' + far(Math.hypot(a.x - b.x, a.z - b.z)) + ', up ' + far(Math.abs(a.y - b.y)) + ')';
    tag.style.left = (p[0] + q[0]) / 2 + 'px'; tag.style.top = (p[1] + q[1]) / 2 + 'px';
    tags.push(tag);
  }
  $('lines').innerHTML = svg;
  $('tags').replaceChildren(...tags);
}

const cuts = [...document.querySelectorAll('[data-cut]')];
function cut() {
  if (!whole || whole.isEmpty()) return;
  const size = whole.getSize(new T.Vector3()), on = !$('cutter').hidden;
  for (const slider of cuts) {
    const side = +slider.dataset.cut, axis = side % 3, top = side > 2, open = +slider.value === (top ? 1000 : 0);
    shared[top ? 'high' : 'low'].value.setComponent(axis, !on || open ? (top ? 1e9 : -1e9) : whole.min.getComponent(axis) + size.getComponent(axis) * slider.value / 1000);
  }
  redraw();
}
function resetCut() { for (const slider of cuts) slider.value = slider.dataset.cut > 2 ? 1000 : 0; cut(); }
for (const slider of cuts) slider.oninput = cut;
$('cutReset').onclick = resetCut;
$('section').onclick = () => { $('cutter').hidden = !$('cutter').hidden; $('section').classList.toggle('on', !$('cutter').hidden); cut(); };

// ============================================================ drawing

let before = performance.now();
function frame(now) {
  requestAnimationFrame(frame);
  const gone = Math.min(0.1, (now - before) / 1000);
  before = now;
  if (glide) {
    const t = Math.min(1, (performance.now() - glide.at) / 300), s = t * t * (3 - 2 * t);
    eye.position.lerpVectors(glide.p0, glide.p1, s);
    eye.quaternion.slerpQuaternions(glide.q0, glide.q1, s);
    reach = glide.r0 + (glide.r1 - glide.r0) * s;
    if (t >= 1) glide = null;
    dirty = true;
  }
  if (keys.size) {
    const on = (...names) => names.some(name => keys.has(name)) ? 1 : 0, speed = (keys.has('shift') ? 15 : 4.5) * gone;
    const front = ahead().setY(0);
    if (front.lengthSq() < 1e-6) front.set(0, 1, 0).applyQuaternion(eye.quaternion).setY(0);
    front.normalize();
    const side = new T.Vector3(1, 0, 0).applyQuaternion(eye.quaternion);
    eye.position.addScaledVector(front, (on('w', 'arrowup') - on('s', 'arrowdown')) * speed).addScaledVector(side, (on('d', 'arrowright') - on('a', 'arrowleft')) * speed).addScaledVector(up, (on('e') - on('q')) * speed);
    dirty = true;
  }
  if (!dirty) return;
  dirty = false;
  sync();
  ghosts.visible = shared.ghost.value > 0 && (chosen.size > 0 || owner.size < ids.length);
  gl.render(scene, camera());
  ghosts.visible = true;
  drawMeasures();
  // The page's up is down, so the second row and column change sign.
  const m = eye.matrixWorldInverse.elements;
  $('box').style.transform = `matrix3d(${[m[0], -m[1], m[2], 0, -m[4], m[5], -m[6], 0, m[8], -m[9], m[10], 0, 0, 0, 0, 1].map(v => v.toFixed(5)).join(',')})`;
}
addEventListener('keydown', e => { if (e.key === 'Shift') keys.size && keys.add('shift'); });
canvas.addEventListener('webglcontextlost', e => { e.preventDefault(); fail('The graphics card ran out of memory.'); });

function hear(message) {
  if (message.type === 'theme') document.body.className = message.light ? 'light' : 'dark';
  else if (message.type === 'load') load(message.url, message.name);
  else if (message.type === 'blank') { clear(); $('wait').hidden = false; const share = message.share === undefined ? 1 : message.share; say(message.text, share); document.body.dataset.ready = share < 1 ? '' : 'failed'; }
  else if (message.type === 'review') {
    review = true;
    document.title = 'RevoBIM 3D review';
    document.body.dataset.review = 'yes';
    $('find').placeholder = 'Search the list';
    $('lost').title = 'Isolate what is still in Generic Models';
    $('lost').textContent = 'Generic Models';
    $('paint').title = 'The colours of the list, or those of the model';
  }
  else if (message.type === 'groups') take(message);
  else if (message.type === 'update') update(message);
  else if (message.type === 'facts') facts(message);
}
if (host) host.addEventListener('message', e => hear(e.data));
// For the app's own checks.
window.viewer = {
  hear, setMode, go, fit, under, camera, eye, size: index => [...boxes.slice(index * 6, index * 6 + 6)], get isolated() { return [...ids.keys()].filter(i => dots[i * 4 + 3] >= 200); }, pick, measure,
  get state() { return { elements: ids.length, faces, rows: rows.length, chosen: chosen.size, solid: dots ? ids.reduce((n, _, i) => n + (dots[i * 4 + 3] >= 200), 0) : 0, ghost: dots ? ids.reduce((n, _, i) => n + (dots[i * 4 + 3] === GHOST), 0) : 0, colours: new Set(rows.map(row => row.colour)).size, undrawn: rows.reduce((n, row) => n + row.count - row.there.length, 0), reach, at: eye.position.toArray() }; },
};
setMode('orbit');
resize();
requestAnimationFrame(frame);
tell({ type: 'ready' });
