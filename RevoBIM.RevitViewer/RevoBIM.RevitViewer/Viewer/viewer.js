// The RevoBIM Revit Viewer's page. The app (ViewerMain.cs) says which models to show and where each one lies; everything else is done here.
// All models' elements are numbered through. Each one's colour and state is one dot of a small picture on the graphics card, so hiding,
// isolating or recolouring never touches the shapes.
import * as T from './lib/three.module.js';
import * as light from './light.js';
import { sheets } from './sheets.js';
import * as geom from './geom.js';
import * as extra from './extras.js';

const $ = id => document.getElementById(id);
const host = window.chrome && window.chrome.webview;
const tell = message => { if (host) host.postMessage(message); };
const GONE = 0, GHOST = 1, SOLID = 2, PICKED = 3, SPARED = 4, SHINY = 8, WIDE = 2048, MOST = 6; // SPARED is added to the others: the cuts pass it by. So is SHINY: most likely of metal
const ID = 0, CATEGORY = 1, FAMILY = 2, TYPE = 3, NAME = 4, CLASS = 5, LEVEL = 6, GUID = 7;
const say = number => number.toLocaleString('en-GB');
const V = (x, y, z) => new T.Vector3(x, y, z);

// ============================================================ the stage

const canvas = $('view'), stage = $('stage');
const gl = new T.WebGLRenderer({ canvas, antialias: true, alpha: true, powerPreference: 'high-performance' });
gl.setClearColor(0, 0);
gl.sortObjects = false;
const scene = new T.Scene(), ghosts = new T.Group(), solids = new T.Group(), glass = new T.Group();
scene.add(ghosts, solids, glass); // in this order, so nothing see-through is ever drawn over what is isolated
const eye = new T.PerspectiveCamera(50, 1, 0.1, 1000), flat = new T.OrthographicCamera(-1, 1, 1, -1, 0.1, 1000);
let parallel = false, reach = 10; // how far off the thing being looked at is
const camera = () => parallel ? flat : eye;
const up = V(0, 1, 0);

const shared = {
  ...light.uniforms,
  states: { value: null }, tints: { value: null }, ghost: { value: 0.1 }, planes: { value: Array.from({ length: MOST }, () => new T.Vector4()) }, planeCount: { value: 0 },
  boxed: { value: false }, low: { value: V(0, 0, 0) }, high: { value: V(0, 0, 0) },
};
const corner = `
precision highp float; precision highp int; precision highp sampler2D;
uniform mat4 modelMatrix, viewMatrix, projectionMatrix; uniform sampler2D states, tints;
in vec3 position; in vec4 normal; in uint owner; in vec4 coat;
out vec3 place, facing, turned, local, localTurn; flat out int made, shiny; out vec4 skin; out float deep; flat out vec3 paint; flat out int kind; flat out int spared; flat out uint who; flat out vec4 tint; flat out float clear;
void main() {
  vec4 state = texelFetch(states, ivec2(int(owner) % ${WIDE}, int(owner) / ${WIDE}), 0);
  int code = int(state.a * 255.0 + 0.5);
  kind = code & 3; spared = code & 4; shiny = code & 8;
  if (!(WANTED)) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); return; }
  vec4 world = modelMatrix * vec4(position, 1.0), seen = viewMatrix * world;
  paint = state.rgb; skin = coat; who = owner; tint = texelFetch(tints, ivec2(int(owner) % ${WIDE}, int(owner) / ${WIDE}), 0); place = world.xyz; turned = mat3(modelMatrix) * normal.xyz; local = position; localTurn = normal.xyz;
  // A colour given here (alpha 130 to 220, CoordScape 1.10) carries how see-through it is: 0 to 90 per cent.
  float ta = tint.a * 255.0; clear = ta > 127.5 && ta < 229.5 ? floor((ta - 130.0) / 10.0 + 0.5) * 0.1 : 0.0;
  int number = int(round(normal.w * 127.0)); made = number < 0 ? 127 - number : number; // I2rScene.cs, Shape
  facing = mat3(viewMatrix) * turned; deep = -seen.z;
  gl_Position = projectionMatrix * seen;
}`;
const dot = (body, more = '') => `
precision highp float; precision highp int;
uniform vec4 planes[${MOST}]; uniform int planeCount; uniform bool boxed; uniform vec3 low, high; uniform float ghost;
in vec3 place, facing, turned, local, localTurn; flat in int made, shiny; in vec4 skin; in float deep; flat in vec3 paint; flat in int kind; flat in int spared; flat in uint who; flat in vec4 tint; flat in float clear;
out vec4 colour;
${more}
void main() {
  // Where a cut goes through a solid its inside is seen, and that is filled in, so it looks cut and not hollow.
  bool filled = false;
  if (spared == 0) {
    for (int i = 0; i < planeCount; i++) if (dot(planes[i].xyz, place) > planes[i].w) discard;
    if (boxed && (any(lessThan(place, low)) || any(greaterThan(place, high)))) discard;
    filled = (planeCount > 0 || boxed) && !gl_FrontFacing;
  }
  float light = filled ? 0.5 : 0.42 + 0.58 * abs(dot(normalize(facing + vec3(0.0, 0.0, 1e-5)), normalize(vec3(0.35, 0.55, 1.0))));
  const vec3 marked = vec3(1.0, 0.85, 0.1);
  ${body}
}`;
const material = (wanted, body, more, parts) => new T.RawShaderMaterial({ glslVersion: T.GLSL3, vertexShader: corner.replace('WANTED', wanted), fragmentShader: dot(body, parts), uniforms: shared, side: T.DoubleSide, ...more });
const over = { depthWrite: false, premultipliedAlpha: true, blending: T.CustomBlending, blendSrc: T.OneFactor, blendDst: T.OneMinusSrcAlphaFactor };
// Those that show a model's own materials are made anew for each model, with its table and its pictures.
const textured = more => material('kind >= 2', 'if (clear > 0.0) discard; if (kind == 2 && skin.a < 0.98) discard; vec3 c = (tint.a > 0.5 && tint.a < 0.9 ? tint.rgb : lookOf().paint) * light; colour = vec4(kind == 3 ? mix(c, marked, 0.75) : c, 1.0);', more, light.surface);
const lit = more => material('kind >= 2', `if (clear > 0.0) discard; if (kind == 2 && skin.a < 0.98) discard;
  Look l = lookOf(); vec3 own, mirrored;
  if (tint.a > 0.5) l.paint = tint.rgb; // the view's filter or override colour, where it gives one
  if (filled) { colour = vec4(l.paint * 0.5, 1.0); return; }
  shine(l, own, mirrored);
  vec3 c = screen(own + mirrored);
  colour = vec4(kind == 3 ? mix(c, marked, 0.6) : c, 1.0);`, more, light.surface + light.lighting);
// Lighting heat map: lux in false colours (CoordScape 1.4). The surface faces the eye; the fittings' light as their webs throw it.
const luxBody = out => `if (kind == 2 && skin.a < 0.98) discard;
  vec3 N = normalize(turned), E = eyeAt.w > 0.0 ? normalize(eyeAt.xyz - place) : eyeAt.xyz;
  if (dot(N, E) < 0.0) N = -N;
  ` + out;
const luxLook = material('kind >= 2', luxBody('if (filled) { colour = vec4(vec3(0.45) * light, 1.0); return; } vec3 c = luxColour(luxAt(N), light); colour = vec4(kind == 3 ? mix(c, marked, 0.45) : c, 1.0);'), undefined, light.surface + light.lighting);
const luxSpotLook = material('kind >= 2', luxBody('colour = filled ? vec4(0.0) : vec4(place, luxAt(N) + 1.0);'), { blending: T.NoBlending }, light.surface + light.lighting);
// The way the surface faces at each lux point (towards the eye), so the point's disc and its number lie on the surface.
const luxFaceLook = material('kind >= 2', luxBody('colour = filled ? vec4(0.0) : vec4(N, 1.0);'), { blending: T.NoBlending }, light.surface + light.lighting);
const looks = {
  lux: luxLook,
  category: material('kind >= 2', 'if (clear > 0.0) discard; vec3 p = tint.a > 0.5 && tint.a < 0.9 ? tint.rgb : paint; colour = vec4(kind == 3 ? mix(p * light, marked, 0.75) : p * light, 1.0);'),
  texture: textured(), real: lit(),
  // Shaded, as Revit has it: the materials' shading colours, or the colour the view's filters and overrides give (cable tray by system).
  shade: material('kind >= 2', 'if (clear > 0.0) discard; if (kind == 2 && skin.a < 0.98) discard; vec3 c = (tint.a > 0.5 ? tint.rgb : skin.rgb) * light; colour = vec4(kind == 3 ? mix(c, marked, 0.75) : c, 1.0);'),
  // Not a picture yet: whose it is, how far off, and which way it faces. The lines are found in that afterwards.
  line: material('kind >= 2', 'vec3 n = normalize(facing + vec3(0.0, 0.0, 1e-5)); if (n.z < 0.0) n = -n; colour = filled ? vec4(float(who) + 1.0, -1.0, 0.0, 0.0) : vec4(float(who) + 1.0, deep, n.xy);', { blending: T.NoBlending }),
};
const glassLook = material('kind == 2 && coat.a < 0.98', 'if (skin.a >= 0.98) discard; float a = max(skin.a, 0.12); colour = vec4(skin.rgb * light * a, a);', over);
const glassLit = material('kind == 2 && coat.a < 0.98', `if (skin.a >= 0.98) discard;
  Look l = plain(skin.rgb, 0.95, 0.0); vec3 own, mirrored;
  shine(l, own, mirrored);
  float a = max(skin.a, 0.12); vec3 m = screen(mirrored);
  a = max(a, min(0.9, max(m.r, max(m.g, m.b)))); colour = vec4(min(screen(own) * max(skin.a, 0.12) + m, vec3(a)), a);`, over, light.surface + light.lighting);
const ghostLook = material('kind == 1', 'colour = vec4(paint * light * ghost, ghost);', over);
// Elements given a see-through colour here (CoordScape 1.10): left out of the solid pass, drawn after it, over what is behind them.
const clearLook = material('kind >= 2', 'if (clear <= 0.0) discard; vec3 c = tint.rgb * light; float a = 1.0 - clear; colour = vec4((kind == 3 ? mix(c, marked, 0.6) : c) * a, a);', over);
clearLook.visible = false;
// What the sun sees: no colour, only how far off. What is cut away or see-through throws no shadow.
const shadeLook = material('kind >= 2', 'if (skin.a < 0.98) discard; colour = vec4(1.0);', { colorWrite: false, polygonOffset: true, polygonOffsetFactor: 1.5, polygonOffsetUnits: 2 });
// Hidden line with shadows: how much of the sun reaches each point (red), 1 where nothing was drawn.
const sunMask = material('kind >= 2', `if (filled) { colour = vec4(1.0); return; }
  vec3 N = normalize(turned), E = eyeAt.w > 0.0 ? normalize(eyeAt.xyz - place) : eyeAt.xyz;
  if (dot(N, E) < 0.0) N = -N;
  float s = dot(N, sun);
  colour = vec4(s > 0.0 ? sunny(place, N) * smoothstep(0.0, 0.2, s) : 0.0, 0.0, 0.0, 1.0);`, { blending: T.NoBlending }, light.surface + light.lighting);
const sunTarget = new T.WebGLRenderTarget(1, 1, { minFilter: T.NearestFilter, magFilter: T.NearestFilter, type: T.HalfFloatType });
const pickLook = material('kind >= 2', 'colour = vec4(place, float(who) + 1.0);', { blending: T.NoBlending });
const faceLook = material('kind >= 2', 'colour = vec4(turned, 1.0);', { blending: T.NoBlending });
const exact = { type: T.FloatType, format: T.RGBAFormat, minFilter: T.NearestFilter, magFilter: T.NearestFilter };
const spot = new T.WebGLRenderTarget(1, 1, exact), drawn = new T.WebGLRenderTarget(1, 1, exact);

// Hidden line: white, with a line wherever the element, the direction or the depth changes.
const ink = new T.RawShaderMaterial({
  glslVersion: T.GLSL3, depthTest: false, ...over,
  uniforms: { drawn: { value: drawn.texture }, states: shared.states, tints: shared.tints, fine: { value: 1 }, dotSize: { value: 0 }, parallel: { value: false }, width: { value: 1 }, bare: { value: false }, sunlit: { value: sunTarget.texture }, sunOn: { value: false } },
  vertexShader: 'in vec3 position; void main() { gl_Position = vec4(position.xy, 0.0, 1.0); }',
  fragmentShader: `
precision highp float; precision highp int; precision highp sampler2D;
uniform sampler2D drawn, states, sunlit, tints; uniform int fine, width; uniform float dotSize; uniform bool parallel, bare, sunOn;
out vec4 colour;
float edge(vec4 a, vec4 b) {
  if (a.r != b.r) return 1.0;
  if (a.r == 0.0 || (a.g < 0.0 && b.g < 0.0)) return 0.0;
  if (a.g < 0.0 || b.g < 0.0) return 1.0;
  vec3 m = vec3(a.ba, sqrt(max(0.0, 1.0 - dot(a.ba, a.ba)))), n = vec3(b.ba, sqrt(max(0.0, 1.0 - dot(b.ba, b.ba))));
  if (dot(m, n) < 0.9) return 1.0;
  float size = dotSize * (parallel ? 1.0 : min(a.g, b.g));
  return abs(a.g - b.g) > 0.01 + 5.0 * size / max(min(m.z, n.z), 0.06) ? 1.0 : 0.0;
}
void main() {
  ivec2 most = textureSize(drawn, 0) - 1, start = ivec2(gl_FragCoord.xy) * fine;
  vec4 sum = vec4(0.0);
  for (int y = 0; y < fine; y++) for (int x = 0; x < fine; x++) {
    ivec2 at = min(start + ivec2(x, y), most);
    vec4 here = texelFetch(drawn, at, 0);
    float line = max(edge(here, texelFetch(drawn, min(at + ivec2(fine, 0), most), 0)), edge(here, texelFetch(drawn, min(at + ivec2(0, fine), most), 0)));
    // Thicker lines: an edge found within the width round the dot.
    int r = width - 1;
    if (r > 0 && line < 1.0) for (int oy = -3; oy <= 3; oy++) for (int ox = -3; ox <= 3; ox++) {
      if (ox * ox + oy * oy > r * r || ox == 0 && oy == 0 || line >= 1.0) continue;
      ivec2 p = clamp(at + ivec2(ox, oy) * fine, ivec2(0), most);
      vec4 h = texelFetch(drawn, p, 0);
      line = max(line, max(edge(h, texelFetch(drawn, min(p + ivec2(fine, 0), most), 0)), edge(h, texelFetch(drawn, min(p + ivec2(0, fine), most), 0))));
    }
    if (bare) { sum += vec4(vec3(0.06) * line * 0.85, line * 0.85); continue; }
    vec3 paper = here.g < 0.0 ? vec3(0.62) : vec3(1.0);
    if (sunOn && here.r > 0.0 && here.g >= 0.0) paper *= mix(0.6, 1.0, texelFetch(sunlit, at, 0).r);
    if (here.r > 0.0) {
      int one = int(here.r) - 1;
      vec4 own = texelFetch(tints, ivec2(one % ${WIDE}, one / ${WIDE}), 0);
      if (own.a > 0.5 && own.a < 0.9 && here.g >= 0.0) paper = mix(vec3(1.0), own.rgb, 0.85) * (paper.r < 1.0 ? paper.r : 1.0);
      if ((int(texelFetch(states, ivec2(one % ${WIDE}, one / ${WIDE}), 0).a * 255.0 + 0.5) & 3) == 3) paper = vec3(1.0, 0.86, 0.35);
    }
    float a = max(line, here.r > 0.0 ? 1.0 : 0.0);
    sum += vec4(mix(paper, vec3(0.08), line) * a, a);
  }
  colour = sum / float(fine * fine);
}` });
const sheet = new T.Mesh(new T.BufferGeometry().setAttribute('position', new T.BufferAttribute(new Float32Array([-1, -1, 0, 3, -1, 0, -1, 3, 0]), 3)), ink);
sheet.frustumCulled = false;
const sheetScene = new T.Scene().add(sheet);

// Both are read from the first frame on, so they have to be there even when nothing has been drawn in them.
gl.initRenderTarget(light.far.target); gl.initRenderTarget(light.near.target);
for (const one of light.lampShades) gl.initRenderTarget(one.target);

let dirty = true, still = 0; // when the view last moved: lines are drawn finer once it stands
const redraw = () => { dirty = true; };
// DWG linework and point clouds of the live view (CoordScape 1.12): drawn after the model, over it.
const extras = extra.make(shared, redraw, () => showCloud());
let width = 1, height = 1;
function resize() {
  width = Math.max(1, stage.clientWidth); height = Math.max(1, stage.clientHeight);
  gl.setPixelRatio(Math.min(devicePixelRatio, 2) * (easy ? ease : 1));
  gl.setSize(width, height, false);
  redraw();
}
// When the graphics card cannot keep up while the view moves, fewer dots are drawn until it stands still: ease is how many, easy that it is so now.
let ease = 1, easy = false, slow = 0, quick = 0;
new ResizeObserver(resize).observe(stage);

// ============================================================ the models

const models = new Map(), queue = [];
let loading = null, total = 0, idle = { text: 'Starting the viewer...', share: 1 };
let home = [], boxes = new Float32Array(0), dots = null, states = null, whole = new T.Box3(), ground = 0;
let gone = new Uint8Array(0); // hidden one by one
const goneKinds = new Set(); // categories hidden: one appended later is hidden too

const cell = (index, column) => { const m = home[index]; return m.columns[column][index - m.first]; };
const each = look => { for (let i = 0; i < total; i++) if (home[i]) look(i); };

function next() {
  if (loading || !queue.length) { if (!loading) settle(); return; }
  const m = loading = queue.shift();
  document.body.dataset.ready = '';
  Object.assign(m, { first: total, count: 0, lumps: [], columns: null, hidden: false, share: 0 });
  wait();
  // Read ahead already (on another core, while the model before was drawn): it only needs its numbering now.
  const worker = m.worker = m.ahead || new Worker(m.kinds ? 'ifc.js' : 'loader.js', { type: 'module' });
  const wasAhead = !!m.ahead;
  m.ahead = null;
  const end = () => { worker.terminate(); m.worker = null; loading = null; };
  const fail = text => { end(); drop(m); m.trouble = text; tell({ type: 'failed', key: m.key, text }); next(); };
  worker.onerror = e => fail(e.message || 'The viewer could not start');
  worker.onmessage = e => {
    if (loading !== m) return;
    const got = e.data;
    if (got.type === 'progress') { m.share = got.share; wait(); }
    else if (got.type === 'lump') add(m, got.lump);
    else if (got.type === 'failed') fail(got.text);
    else {
      worker.terminate(); m.worker = null;
      Object.assign(m, { count: got.count, faces: got.faces, own: got.boxes, columns: got.columns, cores: got.cores || 1, shaped: got.shaped || 0, took: got.took, origin: got.origin });
      // Where an IFC lies is only known now. The app says where that is beside the first model, and then it is put up.
      tell({ type: 'measured', key: m.key, origin: got.origin, shared: got.shared });
    }
  };
  let ifcParts = 0;
  try { ifcParts = +localStorage.getItem('ifcParts') || 0; } catch { /* as many as it can */ }
  worker.postMessage(wasAhead ? { type: 'go', first: m.first } : { url: m.url, list: m.list, first: m.first, kinds: m.kinds, parts: ifcParts });
  readAhead();
  if (m.skins) light.skinsOf(m.skins, gl.capabilities.getMaxAnisotropy(), redraw).then(own => {
    if (!own) return;
    if (m.dropped) { own.dispose(); return; }
    m.finish = own;
    m.looks = { texture: textured({ uniforms: { ...shared, ...own.uniforms } }), real: lit({ uniforms: { ...shared, ...own.uniforms } }) };
    own.uniforms = m.looks.texture.uniforms; m.looks.real.uniforms = own.uniforms;
    dress(m); redraw();
  }).catch(() => { /* its plain colours, then */ });
  // Its light fittings (CoordScape): lit in Realistic with Lights on.
  if (m.lights) light.lampsOf(m.lights).then(list => { if (m.dropped) return; m.lamps = list; lampsChanged(); }).catch(() => { /* no lights, then */ });
}
/**
 * The processor's other cores read the models waiting next (their lists and files), each in a worker of its own, while this one is drawn:
 * a live model's many parts, or several models opened at once, come up in about the time the biggest takes. As many at once as there are
 * cores to spare (at most 6), and not those of IFC files, which web-ifc reads with all it has. A read-ahead file is held whole, so only those
 * under 400 MB are.
 */
const SPARE = Math.max(1, Math.min(6, (navigator.hardwareConcurrency || 2) - 2));
function readAhead() {
  let running = queue.filter(m => m.ahead).length;
  for (const m of queue) {
    if (running >= SPARE) break;
    if (m.ahead || m.kinds || !(m.bytes > 0 && m.bytes < 400e6)) continue;
    m.ahead = new Worker('loader.js', { type: 'module' });
    m.ahead.postMessage({ type: 'ahead', url: m.url, list: m.list });
    running++;
  }
}
/** The model that was waiting to be told where it goes. */
function putUp(m, at, how) {
  loading = null;
  m.at = at; m.how = how;
  // A part sent again is dropped before it comes back, so for a moment there may be no model at all: that is not a fresh start.
  const fresh = models.size === 0 && !m.again && !(m.group && liveShown);
  if (m.group) liveShown = true;
  // A new part of a live model that was hidden stays hidden.
  const others = m.group ? [...models.values()].filter(one => one.group === m.group) : [];
  if (others.length && others.every(one => one.hidden)) m.hidden = true;
  models.set(m.key, m);
  total = m.first + m.count;
  for (let i = m.first; i < total; i++) home[i] = m;
  const more = new Float32Array(total * 6); more.set(boxes.subarray(0, m.first * 6)); boxes = more;
  const marks = new Uint8Array(total); marks.set(gone.subarray(0, m.first)); gone = marks;
  for (let i = m.first; i < total; i++) if (goneKinds.has(cell(i, CATEGORY))) gone[i] = 1;
  const tall = Math.max(1, Math.ceil(total / WIDE));
  if (!states || states.image.height < tall) {
    if (states) states.dispose();
    dots = new Uint8Array(WIDE * tall * 4);
    states = new T.DataTexture(dots, WIDE, tall, T.RGBAFormat, T.UnsignedByteType);
    states.minFilter = states.magFilter = T.NearestFilter;
    shared.states.value = states;
  }
  tallNow = tall; tintAll(tall);
  place(m);
  rebuild();
  lampsChanged();
  // A part of the live model (CoordScape), new or again, comes in where the camera is: an update never moves the view.
  // Opened for the first time: the whole model fits the view (the live view from Revit's side), again as each part comes, until all have
  // or you move the view yourself.
  if (fresh) fitting = true;
  if (fitting) fitAll();
  else if (!m.again && !m.group) go('home');
  tell({ type: 'loaded', key: m.key, elements: m.count });
  if (m.group) reselect();
  next();
}
/** The colours the view gives elements (CoordScape: filters and overrides), one dot each as the states have it; alpha 255 where there is one. */
let tintDots = null, tintTex = null;
function tintAll(tall) {
  if (!tintTex || tintTex.image.height < tall) {
    if (tintTex) tintTex.dispose();
    tintDots = new Uint8Array(WIDE * tall * 4);
    tintTex = new T.DataTexture(tintDots, WIDE, tall, T.RGBAFormat, T.UnsignedByteType);
    tintTex.minFilter = tintTex.magFilter = T.NearestFilter;
    shared.tints.value = tintTex;
  }
  tintDots.fill(0);
  let some = 0, own = 0, clearOnes = 0;
  each(i => {
    const m = home[i], hex = m.columns && m.columns[8] ? m.columns[8][i - m.first] : '';
    // A colour given here (CoordScape 1.9) goes over the view's own: alpha 153, which every display shows, where the view's (255) shows in
    // Shaded and Realistic only. The element's own over its category's.
    // Alpha 130 to 220 (CoordScape 1.10): how see-through, in tenths. A colour is kept as 0xRRGGBB plus tenths * 2^24.
    const one = recolour.ones.get((m.group || m.key) + '|' + cell(i, ID)), mine = one !== undefined ? one : recolour.kinds.get(cell(i, CATEGORY));
    if (mine !== undefined) { const t = Math.floor(mine / 16777216); tintDots.set([mine >> 16 & 255, mine >> 8 & 255, mine & 255, 130 + t * 10], i * 4); own++; if (t) clearOnes++; return; }
    if (!hex || hex.length !== 7) return;
    const n = parseInt(hex.slice(1), 16);
    tintDots.set([n >> 16 & 255, n >> 8 & 255, n & 255, 255], i * 4);
    some++;
  });
  tintCount = some; recolourCount = own; clearLook.visible = clearOnes > 0;
  tintTex.needsUpdate = true;
}
// Colours given here to elements or whole categories, kept by model and element id so they stay through each update from Revit.
const recolour = { ones: new Map(), kinds: new Map() };
let recolourCount = 0, tallNow = 1;
function recolourNow() { if (tintTex) { tintAll(tallNow); redraw(); showRecolour(); } }
let tintCount = 0;
let fitting = false;
/** The whole model fits the view: seen from where Revit looks in the live view, else from the usual corner. */
function fitAll() {
  const from = liveShown && camera_ ? V(...camera_.ahead).normalize().negate() : V(...views.home).normalize();
  if (from.lengthSq() < 0.5) return;
  if (Math.abs(from.y) > 0.999) from.z += 0.002; // straight down: a way up for the screen
  look(whole, from.normalize(), true);
}
/** Everything asked for is on show, or could not be. */
function settle() { if (!loading) fitting = false; wait(); document.body.dataset.ready = models.size ? 'yes' : idle.share < 1 ? '' : 'idle'; }
function wait() {
  const text = loading ? 'Opening ' + loading.name + '...' : idle.text, share = loading ? loading.share : idle.share;
  $('wait').hidden = !loading && models.size > 0;
  $('wait').classList.toggle('slim', models.size > 0);
  $('waitText').textContent = text;
  $('waitBar').hidden = share >= 1;
  $('waitBar').firstChild.style.width = share * 100 + '%';
}

function add(m, lump) {
  const g = new T.BufferGeometry();
  g.setAttribute('position', new T.BufferAttribute(lump.points, 3));
  g.setAttribute('normal', new T.BufferAttribute(lump.normals, 4, true));
  g.setAttribute('coat', new T.BufferAttribute(lump.coats, 4, true));
  const owner = new T.BufferAttribute(lump.owners, 1);
  owner.gpuType = T.IntType;
  g.setAttribute('owner', owner);
  g.setIndex(new T.BufferAttribute(lump.triangles, 1));
  g.boundingBox = new T.Box3(V(...lump.box.slice(0, 3)), V(...lump.box.slice(3)));
  g.boundingSphere = g.boundingBox.getBoundingSphere(new T.Sphere());
  // Once it is on the graphics card, a second copy here is only a waste of memory: the corners, whose they are and the triangles stay,
  // for the shortest distance and Clash Analysis (CoordScape 1.9).
  for (const part of [g.attributes.normal, g.attributes.coat]) part.onUpload(function () { this.array = null; });
  const put = (group, look) => { const mesh = new T.Mesh(g, look); mesh.matrixAutoUpdate = false; mesh.visible = false; group.add(mesh); m.lumps.push(mesh); };
  put(solids, lookFor(m)); put(ghosts, ghostLook); put(glass, clearLook);
  if (lump.glass) put(glass, style === 'real' ? glassLit : glassLook);
}
const lookFor = m => m.looks && m.looks[style] || looks[style];
const dress = m => { for (const mesh of m.lumps || []) if (mesh.parent === solids) mesh.material = lookFor(m); else if (mesh.parent === glass && mesh.material !== clearLook) mesh.material = style === 'real' ? glassLit : glassLook; };
/** Puts a model where the app says it lies: metres, up is Y, and a turn seen from above. */
function place(m) {
  const matrix = new T.Matrix4().makeRotationY(m.at[3]).setPosition(m.at[0], m.at[1], m.at[2]);
  for (const mesh of m.lumps) { mesh.matrix.copy(matrix); mesh.matrixWorldNeedsUpdate = true; mesh.visible = !m.hidden; }
  const box = new T.Box3();
  for (let n = 0; n < m.count; n++) {
    box.min.fromArray(m.own, n * 6); box.max.fromArray(m.own, n * 6 + 3);
    box.applyMatrix4(matrix);
    box.min.toArray(boxes, (m.first + n) * 6); box.max.toArray(boxes, (m.first + n) * 6 + 3);
  }
  stale = true;
  lampsChanged();
}
function drop(m) {
  if (m.worker) { m.worker.terminate(); m.worker = null; }
  for (const mesh of m.lumps || []) { mesh.geometry.dispose(); mesh.removeFromParent(); }
  m.lumps = [];
  m.dropped = true;
  if (m.finish) { m.finish.dispose(); m.looks.texture.dispose(); m.looks.real.dispose(); m.finish = m.looks = null; }
  if (m.lamps) { m.lamps = null; lampsChanged(); }
  if (!models.delete(m.key)) return;
  for (let i = m.first; i < m.first + m.count; i++) { home[i] = undefined; gone[i] = 0; loose.delete(i); solo.delete(i); sel.delete(i); }
  while (total && !home[total - 1]) total--;
  home.length = total;
  spare.models.delete(m.key);
  if (picked >= 0 && !home[picked]) picked = -1;
}
function remove(key) {
  for (let n = queue.length - 1; n >= 0; n--) if (queue[n].key === key) { if (queue[n].ahead) queue[n].ahead.terminate(); queue.splice(n, 1); }
  if (loading && loading.key === key) { const m = loading; loading = null; drop(m); }
  const m = models.get(key);
  if (m) drop(m);
  // The live model's parts come and go with each update: what was cut, hidden or measured stays.
  if (!models.size && !liveOn) { uncut(); goneKinds.clear(); measures.length = 0; first = null; chosen.clear(); }
  rebuild();
  next();
}

/** The box round some elements. Odd ones far off from all the rest, such as a survey point, are left out of the whole model's. */
function bounds(some) {
  const list = some || [];
  if (!some) each(i => list.push(i));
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
  const a = V(), b = V();
  for (const index of list) if (keep(index)) { box.min.min(a.fromArray(boxes, index * 6)); box.max.max(b.fromArray(boxes, index * 6 + 3)); }
  return box;
}

// ============================================================ the list

const WAYS = ['Revit category', 'Category and type', 'IFC class', 'Level', 'Model'], SHORT = ['category', 'category and type', 'IFC class', 'level', 'model'];
// The article goes with the word.
const ONE = SHORT.map(name => (name === 'IFC class' ? 'an ' : 'a ') + name);
let way = 0, rows = [], rowOf = [], last = null, here = null; // here: the line of the element clicked in 3D
let chosen = new Set(), solo = new Set(), picked = -1;        // chosen: lines isolated; solo: elements isolated one by one
const sel = new Set();                                          // what is selected: picked, and those Ctrl + clicked with it
const loose = new Set();
const shades = new Map();

/** A colour of its own for every line: round the wheel by the golden angle, with the lightness and strength changing too. A name keeps its colour. */
function shade(name) {
  if (shades.has(name)) return shades.get(name);
  const used = new Set(shades.values()), number = shades.size;
  for (let extra = 0; ; extra++) {
    const c = new T.Color().setHSL((number * 0.618034 + extra * 0.013) % 1, [0.78, 0.6, 0.95][Math.floor(number / 7) % 3], [0.56, 0.42, 0.7, 0.5][Math.floor(number / 5) % 4], T.LinearSRGBColorSpace);
    const hex = Math.round(c.r * 255) << 16 | Math.round(c.g * 255) << 8 | Math.round(c.b * 255);
    if (used.has(hex)) continue;
    shades.set(name, hex);
    return hex;
  }
}
const css = hex => '#' + hex.toString(16).padStart(6, '0');
const typeOf = i => { const c = cell(i, CATEGORY), f = cell(i, FAMILY), t = cell(i, TYPE); return f || t ? c + ': ' + (f && f !== c ? f + ' - ' : '') + t : c; };
const keyOf = (i, by) => by === 0 ? cell(i, CATEGORY) : by === 1 ? typeOf(i) : by === 2 ? cell(i, CLASS) || '(no IFC class)' : by === 3 ? cell(i, LEVEL) || '(no level)' : home[i].name;

/** The lines again, after a model has come or gone or the list is by something else. */
function rebuild() {
  const by = new Map();
  rowOf = new Array(total);
  each(i => {
    const key = keyOf(i, way);
    let row = by.get(key);
    if (!row) by.set(key, row = { key, there: [], kinds: new Set() });
    row.there.push(i); row.kinds.add(way === 0 ? typeOf(i) : cell(i, CATEGORY));
    rowOf[i] = row;
  });
  rows = [...by.values()].sort((a, b) => b.there.length - a.there.length || a.key.localeCompare(b.key));
  for (const row of rows) {
    row.colour = shade(WAYS[way] + '|' + row.key);
    const kinds = [...row.kinds];
    row.now = way === 0 ? say(kinds.length) + (kinds.length === 1 ? ' type' : ' types') : way === 1 ? '' : kinds.slice(0, 3).join(', ') + (kinds.length > 3 ? '...' : '');
  }
  for (const key of chosen) if (!by.has(key)) chosen.delete(key);
  whole = bounds(null);
  trim();
  fill(); fillModels(); showStyle();
  paint();
}

const shown = i => home[i] && !home[i].hidden && !gone[i];
const spareOf = i => spare.ones.has(i) || spare.kinds.has(cell(i, CATEGORY)) || spare.models.has(home[i].key);
const metals = new Map(), metal = name => { if (!metals.has(name)) metals.set(name, /duct|pipe|conduit|cable tray|sprinkler|air terminal|mechanical equipment|structural framing|structural connection|fabrication|railing|hanger/i.test(name) && !/insulation|lining|placeholder/i.test(name)); return metals.get(name); };
let few = []; // what is isolated, when it is little enough to be lost among the rest: an outline is drawn round each

function paint() {
  if (!dots) return;
  const any = chosen.size + solo.size > 0;
  let solid = 0, hidden = 0;
  few = [];
  stale = true;
  for (let i = 0; i < total; i++) {
    const m = home[i];
    let code = GONE, hex = 0x9aa4b2;
    if (m) {
      if (m.hidden || gone[i]) hidden++;
      else {
        const there = !any || solo.has(i) || chosen.has(rowOf[i].key);
        code = i === picked || sel.has(i) ? PICKED : there ? SOLID : GHOST;
        if (there) { solid++; if (any && few.length <= 25) few.push(i); }
        if (spareOf(i)) code |= SPARED;
        if (metal(cell(i, CATEGORY))) code |= SHINY;
      }
      if (style === 'category') hex = rowOf[i].colour;
    }
    dots[i * 4] = hex >> 16; dots[i * 4 + 1] = hex >> 8 & 255; dots[i * 4 + 2] = hex & 255; dots[i * 4 + 3] = code;
  }
  states.needsUpdate = true;
  if (few.length > 25) few = [];
  const lines = new Set([...models.values()].map(m => m.group || m.key)).size; // the parts of a live model are one
  $('foot').textContent = !models.size ? '' : (any ? 'Isolated: ' : lines > 1 ? lines + ' models: ' : 'Whole model: ') + say(solid) + (solid === 1 ? ' element' : ' elements') + (hidden ? ', ' + say(hidden) + ' hidden' : '');
  $('show').classList.toggle('alert', hidden > 0);
  redraw();
}

const fits = () => { const words = $('find').value.trim().toLowerCase(); return rows.filter(row => row.key === here || !words || (row.key + ' ' + row.now).toLowerCase().includes(words)); };
const make = (tag, name, text, title) => { const e = document.createElement(tag); if (name) e.className = name; if (text !== undefined) e.textContent = text; if (title) e.title = title; return e; };
function eyeButton(state, title, click) {
  const b = make('button', 'eye ' + state, undefined, title);
  b.innerHTML = '<svg viewBox="0 0 20 14"><path d="M1 7Q10-4 19 7Q10 18 1 7Z"/><circle cx="10" cy="7" r="2.6"/>' + (state === 'off' ? '<path d="M3 13L17 1"/>' : '') + '</svg>';
  b.onclick = e => { e.stopPropagation(); click(); };
  return b;
}
function fill() {
  const generic = rows.length && way === 0 ? (rows.find(row => row.key === 'Generic Models') || { there: [] }).there.length : count(i => cell(i, CATEGORY) === 'Generic Models');
  $('lost').textContent = generic ? 'Generic Models (' + say(generic) + ')' : 'No Generic Models';
  $('lost').disabled = !generic;
  const at = $('list').scrollTop, lines = fits();
  $('list').replaceChildren(...lines.map(line));
  if (!lines.length && rows.length) $('list').append(make('div', 'empty', 'Nothing in the list fits the search.'));
  $('list').scrollTop = at;
  mark();
}
function count(wants) { let n = 0; each(i => { if (wants(i)) n++; }); return n; }
function line(row) {
  const div = make('div', 'row' + (way === 0 && row.key === 'Generic Models' ? ' lost' : ''));
  div.dataset.key = row.key;
  div.setAttribute('role', 'option');
  const tick = make('input', ''); tick.type = 'checkbox'; tick.tabIndex = -1; tick.title = 'Add to what is isolated';
  const chip = make('span', 'chip'); chip.style.background = css(row.colour);
  const off = row.there.reduce((n, i) => n + gone[i], 0), state = off === row.there.length ? 'off' : off ? 'part' : 'on';
  div.classList.toggle('away', state === 'off');
  div.append(tick, chip, make('span', 'name', row.key, row.key), make('span', 'count', say(row.there.length)), eyeButton(state, state === 'off' ? 'Show' : 'Hide', () => way === 0 && state !== 'off' ? hideKind(row.key) : vanish(row.there, state !== 'off')));
  if (row.now) div.append(make('span', 'now', row.now, row.now));
  div.addEventListener('click', e => {
    const keys = fits().map(one => one.key);
    solo.clear();
    if (e.shiftKey && last !== null && keys.includes(last)) {
      const [a, b] = [keys.indexOf(last), keys.indexOf(row.key)].sort((x, y) => x - y);
      if (!e.ctrlKey) chosen.clear();
      for (const key of keys.slice(a, b + 1)) chosen.add(key);
    } else if (e.ctrlKey || e.target === tick) { if (!chosen.delete(row.key)) chosen.add(row.key); last = row.key; }
    else { const only = chosen.size === 1 && chosen.has(row.key); chosen.clear(); if (!only) chosen.add(row.key); last = row.key; }
    isolate(true);
  });
  div.addEventListener('contextmenu', e => { e.preventDefault(); menu(e.clientX, e.clientY, rowMenu(row)); });
  return div;
}
function mark() {
  for (const div of $('list').children) {
    const on = chosen.has(div.dataset.key);
    div.classList.toggle('on', on); div.classList.toggle('here', div.dataset.key === here); div.setAttribute('aria-selected', on);
    if (div.firstChild.type === 'checkbox') div.firstChild.checked = on;
  }
  $('note').textContent = chosen.size ? chosen.size + ' isolated. Ctrl click adds or takes away, Clear shows everything.' : solo.size ? say(solo.size) + (solo.size === 1 ? ' element' : ' elements') + ' isolated. Clear shows everything.' :
    here ? 'The element you clicked is in ' + here + '.' : 'Click ' + ONE[way] + ' to isolate it, Ctrl or Shift for several. The eye hides it.';
  $('none').disabled = !chosen.size && !solo.size;
  $('all').disabled = !rows.length;
}
function isolate(look) { mark(); paint(); if (look && chosen.size + solo.size) fit(); }
function unIsolate() { chosen.clear(); solo.clear(); isolate(false); }

function fillModels() {
  // The parts of a live model (CoordScape) are one line.
  const lines = new Map();
  for (const m of models.values()) { const key = m.group || m.key; if (!lines.has(key)) lines.set(key, []); lines.get(key).push(m); }
  $('models').replaceChildren(...[...lines.values()].map(all => {
    const m = all[0], live = !!m.group, hidden = all.every(one => one.hidden), count = all.reduce((sum, one) => sum + one.count, 0);
    const div = make('div', 'model' + (hidden ? ' away' : '') + (live ? ' live' : ''));
    const button = (text, title, type) => { const b = make('button', 'mini', text, title); b.onclick = e => { e.stopPropagation(); tell({ type, key: m.key }); }; return b; };
    const followButton = () => {
      const b = make('button', 'mini' + (follow ? ' on' : ''), '⌖', follow ? 'Following Revit\'s camera at each update. Click to stay where you are' : 'Staying where you are. Click to follow Revit\'s camera at each update');
      b.onclick = e => { e.stopPropagation(); follow = !follow; try { localStorage.setItem('followRevit', follow ? '1' : '0'); } catch { /* not remembered */ } fillModels(); if (follow && camera_) aim(camera_); };
      return b;
    };
    div.append(eyeButton(hidden ? 'off' : 'on', hidden ? 'Show this model' : 'Hide this model', () => { for (const one of all) veil(one, !hidden); }), make('span', 'name', m.name, m.about + '\nClick to zoom to it'), make('span', 'count', say(count)),
      ...(m.how ? [button(m.how.split(' ')[0], 'Insertion point: ' + m.how + '. Click to change it', 'place')] : []),
      ...(live ? [followButton(), button('↻', 'Update from Revit: Revit sends what changed in the model and the view, as pressing CoordScape there does', 'again')] : [button('↻', 'Read again: for what was changed in the file since', 'again')]),
      button('✕', live ? 'Stop showing Revit\'s view here' : 'Take this model out of the view', 'remove'));
    div.onclick = () => { const some = []; for (const one of all) for (let n = 0; n < one.count; n++) some.push(one.first + n); look(bounds(some), ahead().negate()); };
    return div;
  }));
  $('append').disabled = !models.size;
  drawings.gone();
}

$('way').append(...WAYS.map((title, index) => new Option(title, index)));
$('way').onchange = () => { way = +$('way').value; chosen.clear(); last = null; here = picked >= 0 ? keyOf(picked, way) : null; rebuild(); };
$('find').oninput = fill;
$('lost').onclick = () => {
  const on = way === 0 && chosen.size === 1 && chosen.has('Generic Models');
  if (way !== 0) { way = 0; $('way').value = 0; rebuild(); }
  $('find').value = ''; chosen.clear(); solo.clear();
  if (!on) chosen.add('Generic Models');
  fill(); isolate(true);
};
$('all').onclick = () => { chosen = new Set(fits().map(row => row.key)); isolate(true); };
$('none').onclick = unIsolate;
$('open').onclick = () => tell({ type: 'open' });
$('append').onclick = () => tell({ type: 'append' });
const drawings = sheets({ make, tell, models });

// ============================================================ hiding

/** Hides elements, or shows them again. A category is remembered by its name as long as all of it is hidden. */
function vanish(some, away) {
  for (const i of some) { gone[i] = away ? 1 : 0; if (!away) goneKinds.delete(cell(i, CATEGORY)); }
  if (picked >= 0 && gone[picked]) pick(-1);
  fill(); paint();
}
const kind = name => { const all = []; each(i => { if (cell(i, CATEGORY) === name) all.push(i); }); return all; };
function hideKind(name) { goneKinds.add(name); chosen.delete(way === 0 ? name : ''); vanish(kind(name), true); }
function veil(m, away) { m.hidden = away; for (const mesh of m.lumps) mesh.visible = !away; if (picked >= 0 && home[picked] === m && away) pick(-1); fillModels(); paint(); }
function showAll() { gone.fill(0); goneKinds.clear(); for (const m of models.values()) { m.hidden = false; for (const mesh of m.lumps) mesh.visible = true; } fill(); fillModels(); paint(); }
$('hide').onclick = () => {
  if (picked >= 0) { const one = picked; pick(-1); vanish([one], true); return; }
  if (!chosen.size && !solo.size) { hint('Select an element or isolate something first. Right click an element to hide its category.'); return; }
  const some = []; each(i => { if (solo.has(i) || chosen.has(rowOf[i].key)) some.push(i); });
  if (way === 0) for (const key of chosen) goneKinds.add(key);
  chosen.clear(); solo.clear();
  vanish(some, true);
};
$('show').onclick = showAll;

// ============================================================ how the model is drawn

let style = 'category';
const titles = { line: 'Hidden line', shade: 'Shaded', texture: 'Textured', real: 'Realistic', lux: 'Lighting heat map' };
const titleOf = one => titles[one] || 'Colour by ' + SHORT[way];
function showStyle() {
  for (const b of document.querySelectorAll('[data-style]')) { const one = b.dataset.style; b.replaceChildren(make('i', one), make('span', '', titleOf(one))); b.classList.toggle('on', one === style); }
  $('styleButton').firstChild.className = style; $('styleButton').lastChild.textContent = titleOf(style);
  $('lampsButton').hidden = style !== 'real';
  $('luxSpotsButton').hidden = $('luxMapButton').hidden = style !== 'real' && style !== 'lux';
  showLux();
  stage.dataset.look = document.body.dataset.look = style;
  backdrop();
}
function setStyle(one) {
  style = looks[one] ? one : 'category';
  for (const m of models.values()) dress(m);
  if (loading) dress(loading);
  try { localStorage.setItem('display', style); } catch { /* not remembered */ }
  $('styles').hidden = true;
  showStyle(); paint();
}
$('styleButton').onclick = () => { $('settings').hidden = true; $('styles').hidden = !$('styles').hidden; };
for (const b of document.querySelectorAll('button[data-style]')) b.onclick = () => { setStyle(b.dataset.style); if (style === 'texture') bareHint(); };
/** Why nothing looks textured, when that is so. */
function bareHint() {
  const all = [...models.values()];
  if (!all.length || all.some(m => m.finish && m.finish.pictures)) return;
  const old = all.some(m => m.drawings && !m.skins);
  hint(old ? 'No material pictures have been read yet. Use the read again button (↻) beside the model to have Revit hand them over.' : all.some(m => m.drawings) ? 'None of this model\'s materials has a picture that is on this computer. Their plain colours are shown.' : 'IFC and NWC files carry no material pictures. Their plain colours are shown.');
}

// ============================================================ settings: what is behind the model, and the light

const usual = { back: 'theme', top: '#3d4a5c', foot: '#1d232c', blend: true, from: 215, high: 50, sun: 100, around: 100, shadows: true, mirror: true, ease: true, fov: 50, parallel: false, speed: 4, eyeHeight: 1.65, gap: 25, family: '',
  keys: { forward: 'w', back: 's', left: 'a', right: 'd', up: 'e', down: 'q' }, favourites: [], lamps: true, lampBright: 100, lampShades: 4, glow: true, bump: true,
  generic: false, luxMax: 750, luxSteps: 10, luxLines: true, luxSpots: false, luxGrid: 70, luxLow: 10, luxLog: true, luxDot: 100, luxText: 100, luxGap: 1,
  edges: false, edgeWidth: 1, lineShadows: false };
/** Metres a second for the number keys 1 to 9 (Twinmotion's 1 to 6 go from inspecting to flying). */
const SPEEDS = [0.3, 0.8, 1.6, 3.5, 7, 15, 30, 60, 120];
/** The field of view, degrees up the screen: never wider than this, which bends the edges. */
const FOV = [30, 110];
const ready = { theme: null, white: ['#ffffff', '#ffffff'], grey: ['#c9ced6', '#c9ced6'], dark: ['#2b2f36', '#2b2f36'], black: ['#000000', '#000000'], sky: ['#7fb2e5', '#eef4fa'] };
let set = { ...usual };
try { const kept = JSON.parse(localStorage.getItem('settings') || '{}'); for (const key in usual) if (typeof kept[key] === typeof usual[key]) set[key] = kept[key]; } catch { /* the usual ones */ }
if (!(set.back in ready) && set.back !== 'own') set.back = 'theme';
// Keys moved from one version to the next keep what was set, and take the usual for any not set.
set.keys = { ...usual.keys, ...(set.keys && !Array.isArray(set.keys) ? set.keys : {}) };
if (!Array.isArray(set.favourites)) set.favourites = [];
const behind = () => set.back === 'own' ? [set.top, set.blend ? set.foot : set.top] : ready[set.back];
/** The page's own background: the model is drawn over it with nothing behind. */
function backdrop() {
  const two = behind();
  stage.style.background = two ? two[0] === two[1] ? two[0] : 'linear-gradient(' + two.join(', ') + ')' : '';
  // Words straight on it stay readable.
  const c = two && new T.Color().setStyle(two[1], T.LinearSRGBColorSpace);
  $('foot').style.color = c ? c.r * 0.3 + c.g * 0.59 + c.b * 0.11 > 0.5 ? '#2c343d' : '#d5dbe3' : '';
}
function settings(change) {
  Object.assign(set, change);
  if (change) try { localStorage.setItem('settings', JSON.stringify(set)); } catch { /* not remembered */ }
  for (const b of document.querySelectorAll('[data-back]')) b.classList.toggle('on', b.dataset.back === set.back);
  $('backOwn').hidden = set.back !== 'own';
  $('backTop').value = set.top; $('backFoot').value = set.foot; $('backBlend').checked = set.blend; $('backFoot').disabled = !set.blend;
  for (const [id, key] of [['sunFrom', 'from'], ['sunHigh', 'high'], ['sunBright', 'sun'], ['sunAround', 'around']]) { $(id).value = set[key]; $(id).nextElementSibling.textContent = set[key] + (key === 'from' || key === 'high' ? '°' : '%'); }
  $('sunShadows').checked = set.shadows; $('sunMirror').checked = set.mirror; $('easeOn').checked = set.ease;
  set.fov = Math.min(FOV[1], Math.max(FOV[0], Math.round(set.fov) || usual.fov));
  $('fov').value = set.fov; $('fovOut').textContent = set.fov + '°';
  if (eye.fov !== set.fov) { eye.fov = set.fov; eye.updateProjectionMatrix(); tangent = Math.tan(eye.fov * Math.PI / 360); }
  if (parallel !== set.parallel) { parallel = set.parallel; label($('ortho'), parallel ? 'Parallel' : 'Perspective', parallel ? 'parallel' : 'perspective'); }
  $('fovBox').classList.toggle('off', parallel);
  set.speed = Math.min(9, Math.max(1, Math.round(set.speed) || usual.speed));
  $('speed').value = set.speed; $('speed').nextElementSibling.textContent = set.speed + ': ' + SPEEDS[set.speed - 1] + ' m/s';
  $('eyeHeight').value = set.eyeHeight; $('eyeHeight').nextElementSibling.textContent = set.eyeHeight.toFixed(2) + ' m';
  $('gap').value = set.gap; $('gap').nextElementSibling.textContent = set.gap + ' mm';
  if (document.activeElement !== $('family')) $('family').value = set.family;
  showKeys();
  set.lampBright = Math.min(400, Math.max(10, Math.round(set.lampBright) || usual.lampBright)); set.lampShades = Math.min(4, Math.max(0, Math.round(set.lampShades)));
  $('lampBright').value = set.lampBright; $('lampBright').nextElementSibling.textContent = set.lampBright + '%';
  $('lampShades').value = set.lampShades; $('lampShades').nextElementSibling.textContent = set.lampShades ? 'the ' + set.lampShades + ' nearest' : 'none';
  $('glowOn').checked = set.glow; $('bumpOn').checked = set.bump;
  set.edgeWidth = Math.min(4, Math.max(1, Math.round(set.edgeWidth) || 1));
  $('edgesOn').checked = set.edges; $('lineShadows').checked = set.lineShadows;
  $('edgeWidth').value = set.edgeWidth; $('edgeWidth').nextElementSibling.textContent = set.edgeWidth + ' px';
  set.luxMax = Math.min(100000, Math.max(1, +set.luxMax || usual.luxMax)); set.luxSteps = Math.min(21, Math.max(2, Math.round(set.luxSteps) || usual.luxSteps));
  set.luxLow = Math.min(set.luxMax / 1.5, Math.max(0.1, +set.luxLow || usual.luxLow)); set.luxLog = set.luxLog !== false;
  set.luxDot = Math.min(400, Math.max(25, +set.luxDot || 100)); set.luxText = Math.min(400, Math.max(25, +set.luxText || 100)); set.luxGap = Math.min(5, Math.max(0.25, +set.luxGap || 1));
  $('genericOn').checked = $('genericLux').checked = set.generic;
  showLux();
  showLamps();
  light.aim(set.from, set.high);
  const u = light.uniforms;
  u.sunlight.value = set.sun / 100; u.around.value = set.around / 100; u.mirror.value = set.mirror ? 1 : 0; u.shadesOn.value = set.shadows;
  stale = true;
  if (!set.ease) ease = 1;
  backdrop(); redraw();
}
$('settingsButton').onclick = () => { $('styles').hidden = true; $('settings').hidden = !$('settings').hidden; };
$('settingsClose').onclick = () => { $('settings').hidden = true; };
$('settingsUsual').onclick = () => settings({ ...usual });
for (const b of document.querySelectorAll('[data-back]')) {
  const two = ready[b.dataset.back];
  if (two) b.firstElementChild.style.background = 'linear-gradient(' + two.join(', ') + ')';
  b.onclick = () => { const now = behind(); settings(b.dataset.back === 'own' && now && set.back !== 'own' ? { back: 'own', top: now[0], foot: now[1], blend: now[0] !== now[1] } : { back: b.dataset.back }); };
}
$('backTop').oninput = () => settings({ top: $('backTop').value }); $('backFoot').oninput = () => settings({ foot: $('backFoot').value });
$('backBlend').onchange = () => settings({ blend: $('backBlend').checked });
for (const [id, key] of [['sunFrom', 'from'], ['sunHigh', 'high'], ['sunBright', 'sun'], ['sunAround', 'around']]) $(id).oninput = () => settings({ [key]: +$(id).value });
for (const [id, key] of [['sunShadows', 'shadows'], ['sunMirror', 'mirror'], ['easeOn', 'ease']]) $(id).onchange = () => settings({ [key]: $(id).checked });
$('fov').min = FOV[0]; $('fov').max = FOV[1];
$('speed').oninput = () => settings({ speed: +$('speed').value });
$('eyeHeight').oninput = () => settings({ eyeHeight: +$('eyeHeight').value });
$('gap').oninput = () => settings({ gap: +$('gap').value });
$('lampBright').oninput = () => settings({ lampBright: +$('lampBright').value });
$('lampShades').oninput = () => settings({ lampShades: +$('lampShades').value });
$('glowOn').onchange = () => settings({ glow: $('glowOn').checked });
$('genericOn').onchange = () => { settings({ generic: $('genericOn').checked }); lampKey = ''; stale = true; };
$('genericLux').onchange = () => { settings({ generic: $('genericLux').checked }); lampKey = ''; stale = true; };
$('bumpOn').onchange = () => settings({ bump: $('bumpOn').checked });
$('edgesOn').onchange = () => settings({ edges: $('edgesOn').checked });
$('lineShadows').onchange = () => { stale = true; settings({ lineShadows: $('lineShadows').checked }); };
$('edgeWidth').oninput = () => settings({ edgeWidth: +$('edgeWidth').value });
$('lampsButton').onclick = () => settings({ lamps: !set.lamps });
$('family').onchange = () => settings({ family: $('family').value.trim().replace(/^"|"$/g, '') });
$('familyBrowse').onclick = () => tell({ type: 'browseFamily', now: set.family });
$('debugButton').onclick = $('debugTop').onclick = () => { debugReport(); hint('The debug report opens in Notepad, with its folder: send that file (its path is copied too).'); };
// The same thing stays in the middle while the view narrows or widens: the eye moves along the line of sight.
$('fov').oninput = () => { const was = tangent, mid = target(); settings({ fov: +$('fov').value }); if (!parallel) { reach = reach * was / tangent; eye.position.copy(mid).addScaledVector(ahead(), -reach); } };
// Which graphics card it is drawn with.
const card = (() => {
  const c = gl.getContext(), more = c.getExtension('WEBGL_debug_renderer_info'), name = String(more ? c.getParameter(more.UNMASKED_RENDERER_WEBGL) : c.getParameter(c.RENDERER));
  const found = /ANGLE \([^,]*, (.*?)(?: \(0x[0-9a-f]+\))?(?: Direct3D.*| Vulkan.*| OpenGL.*)?(?:, .*)?\)/i.exec(name);
  return { name: (found ? found[1] : name).trim(), soft: /swiftshader|basic render|llvmpipe|software/i.test(name) };
})();
$('card').textContent = card.soft ? 'No graphics card could be used: Windows draws with the processor, which is slow. Update the graphics driver.' : 'Drawn by ' + card.name;
$('card').classList.toggle('alert', card.soft);

// ============================================================ looking

const ahead = () => V(0, 0, -1).applyQuaternion(eye.quaternion);
const target = () => ahead().multiplyScalar(reach).add(eye.position);
let tangent = Math.tan(eye.fov * Math.PI / 360);

/** What is under a point of the screen: {index, place, face}, or null. face is only worked out when asked for. */
function under(x, y, faces) {
  if (!total) return null;
  sync();
  const c = camera(), out = new Float32Array(4);
  c.setViewOffset(width, height, x, y, 1, 1);
  ghosts.visible = glass.visible = false;
  const read = look => { scene.overrideMaterial = look; gl.setRenderTarget(spot); gl.render(scene, c); gl.readRenderTargetPixels(spot, 0, 0, 1, 1, out); return [...out]; };
  const at = read(pickLook), face = faces && at[3] > 0 ? read(faceLook) : null;
  gl.setRenderTarget(null);
  scene.overrideMaterial = null;
  ghosts.visible = glass.visible = true;
  c.clearViewOffset();
  return at[3] > 0 ? { index: Math.round(at[3]) - 1, place: V(at[0], at[1], at[2]), face: face && V(face[0], face[1], face[2]).normalize() } : null;
}

/** The two cameras follow the one place and direction. */
function sync() {
  const all = whole.clone().union(extras.bounds());
  const far = !all.isEmpty() ? all.distanceToPoint(eye.position) + all.getSize(V()).length() * 1.6 + 10 : 1000;
  eye.aspect = width / height;
  eye.far = far * 1.5; eye.near = Math.max(0.03, Math.min(reach / 60, eye.far / 8000));
  eye.updateProjectionMatrix();
  const half = reach * tangent;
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
  const middle = box.getCenter(V());
  const turn = new T.Quaternion().setFromRotationMatrix(new T.Matrix4().lookAt(from, V(), up)), back = turn.clone().invert();
  // Near enough for the box's corners to just fit, with room for the buttons.
  const high = tangent * 0.86, wide = high * width / height;
  let far = 1;
  for (let n = 0; n < 8; n++) {
    const p = V(n & 1 ? box.max.x : box.min.x, n & 2 ? box.max.y : box.min.y, n & 4 ? box.max.z : box.min.z).sub(middle).applyQuaternion(back);
    far = Math.max(far, (parallel ? 0 : p.z) + Math.max(Math.abs(p.x) / wide, Math.abs(p.y) / high));
  }
  const at = middle.addScaledVector(from, far);
  if (jump) { glide = null; eye.position.copy(at); eye.quaternion.copy(turn); reach = far; redraw(); return; }
  glide = { at: performance.now(), p0: eye.position.clone(), q0: eye.quaternion.clone(), r0: reach, p1: at, q1: turn, r1: far };
  redraw();
}
/** What is isolated or boxed in or, with neither, the model. A picked element comes first. */
const wanted = () => {
  if (extras.picked) { const b = extras.bounds(extras.picked.key); if (!b.isEmpty()) return b; }
  if (picked >= 0) return bounds([picked]);
  if (chosen.size + solo.size) { const some = []; each(i => { if (shown(i) && (solo.has(i) || chosen.has(rowOf[i].key))) some.push(i); }); if (some.length) return bounds(some); }
  return box && !box.isEmpty() ? box : whole;
};
const fit = () => look(wanted(), ahead().negate());
const go = (view, jump) => look(view === 'home' ? whole : wanted(), V(...views[view]).normalize(), jump);

let mode = 'orbit', drag = null, first = null;
const keys = new Set(), measures = [];
function setMode(to) {
  mode = to;
  for (const b of document.querySelectorAll('[data-mode]')) b.classList.toggle('on', b.dataset.mode === mode);
  // Walking has its own cursor and a badge, so it is never taken for a stuck one: Space or Esc stops it.
  canvas.style.cursor = { pan: 'grab', window: 'crosshair', measure: 'crosshair', cut: 'crosshair', walk: 'crosshair' }[mode] || 'default';
  $('walking').hidden = mode !== 'walk';
  if (mode === 'walk' && parallel) $('ortho').click();
  if (mode === 'cut') hint('Click a floor for a horizontal cut, or a wall for a vertical one.', true); else hint('');
  if (typeof showMeasureBar === 'function') showMeasureBar();
}
for (const b of document.querySelectorAll('[data-mode]')) b.onclick = () => {
  // Measure opens its list, as Dalux has it: point to point, 3-axis laser, position marker, shortest distance.
  if (b.dataset.mode === 'measure') { const r = b.getBoundingClientRect(); menu(r.left, r.top - 10, ['Measure', ...MKINDS.map(([kind, text, ic]) => ({ text, icon: ic, big: false, on: mode === 'measure' && mKind === kind, does: () => setMeasureKind(kind) })), ...(measures.length ? [{ text: 'Clear all measures', icon: 'uncut', does: clearMeasures }] : [])]); const s = $('menu'), h = s.getBoundingClientRect().height, edge = stage.getBoundingClientRect(); s.style.top = Math.max(4, r.top - edge.top - h - 6) + 'px'; return; }
  setMode(b.dataset.mode === mode && mode === 'cut' ? 'orbit' : b.dataset.mode); canvas.focus();
};
let hintEnd = 0;
function hint(text, stays) { $('hint').textContent = text; $('hint').hidden = !text; clearTimeout(hintEnd); if (text && !stays) hintEnd = setTimeout(() => { $('hint').hidden = true; }, 5000); }

canvas.tabIndex = 0;
stage.oncontextmenu = e => e.preventDefault();
canvas.addEventListener('pointerdown', e => {
  canvas.focus();
  fitting = false;
  closeMenus();
  try { canvas.setPointerCapture(e.pointerId); } catch { /* it has been let go already */ }
  glide = null;
  const x = e.offsetX, y = e.offsetY, hit = under(x, y, (mode === 'cut' || mode === 'measure' && mKind === 'laser') && e.button === 0);
  // Right drag looks round from where the eye is, as in Enscape; a right click without a drag is still the menu.
  const does = e.button === 1 ? (e.shiftKey ? 'orbit' : 'pan') : e.button === 2 ? 'turn' : mode === 'measure' || mode === 'cut' ? 'orbit' : mode === 'walk' ? 'turn' : mode;
  if (hit && !parallel) reach = Math.max(0.2, hit.place.clone().sub(eye.position).dot(ahead()));
  drag = { does, button: e.button, x, y, x0: x, y0: y, moved: false, pivot: hit ? hit.place : target(), hit };
  e.preventDefault();
});
canvas.addEventListener('pointermove', e => {
  if (grip) { if (grip.one.meas !== undefined) slideMeasure(e.offsetX, e.offsetY, e.shiftKey); else if (grip.one.gizmo !== undefined) slideGizmo(e.offsetX, e.offsetY, e.shiftKey); else slide(e.offsetX, e.offsetY); return; }
  if (mode === 'measure' && mKind === 'laser' && (!drag || !drag.moved)) aimLaser(e.offsetX, e.offsetY);
  if (mode === 'measure' && first && (!drag || !drag.moved)) { const now = performance.now(); if (now - mDrag > 30) { mDrag = now; const h = under(e.offsetX, e.offsetY); mHover = h ? (e.shiftKey ? straightFrom(first, h.place) : h.place) : null; redraw(); } }
  if (placing && (!drag || !drag.moved)) { placing.mouse = { x: e.offsetX, y: e.offsetY }; redraw(); }
  if (pts && tool && (!drag || !drag.moved)) ptsAim(e.offsetX, e.offsetY, e.shiftKey);
  if (!drag) return;
  const x = e.offsetX, y = e.offsetY, dx = x - drag.x, dy = y - drag.y;
  if (!drag.moved && Math.hypot(x - drag.x0, y - drag.y0) < 4) return;
  drag.moved = true; drag.x = x; drag.y = y;
  if (drag.does === 'orbit' || drag.does === 'turn') {
    const speed = drag.does === 'turn' ? 0.0028 : 0.006, pivot = drag.does === 'turn' ? eye.position.clone() : drag.pivot;
    const yaw = new T.Quaternion().setFromAxisAngle(up, -dx * speed);
    const side = V(1, 0, 0).applyQuaternion(eye.quaternion), tip = Math.asin(T.MathUtils.clamp(ahead().y, -1, 1));
    const pitch = new T.Quaternion().setFromAxisAngle(side, T.MathUtils.clamp(tip - dy * speed, -1.5705, 1.5705) - tip);
    const turn = yaw.multiply(pitch);
    eye.position.sub(pivot).applyQuaternion(turn).add(pivot);
    eye.quaternion.premultiply(turn).normalize();
  } else if (drag.does === 'pan') {
    const step = 2 * reach * tangent / height;
    eye.position.add(V(-dx * step, dy * step, 0).applyQuaternion(eye.quaternion));
  } else if (drag.does === 'window') {
    const band = $('band').style;
    band.display = 'block'; band.left = Math.min(x, drag.x0) + 'px'; band.top = Math.min(y, drag.y0) + 'px'; band.width = Math.abs(x - drag.x0) + 'px'; band.height = Math.abs(y - drag.y0) + 'px';
  }
  redraw();
});
canvas.addEventListener('pointerup', e => {
  if (grip) { const was = grip.one; if (was.meas !== undefined) letGoMeasure(); grip = null; if (was.rbox !== undefined) letGoBox(); else if (was.gizmo !== undefined) letGoGizmo(); redraw(); return; }
  const was = drag;
  drag = null;
  $('band').style.display = 'none';
  if (!was) return;
  if (was.does === 'window' && was.moved) {
    const cx = (was.x0 + e.offsetX) / 2, cy = (was.y0 + e.offsetY) / 2, share = Math.max(Math.abs(e.offsetX - was.x0) / width, Math.abs(e.offsetY - was.y0) / height);
    const hit = under(cx, cy), deep = hit && !parallel ? hit.place.clone().sub(eye.position).dot(ahead()) : reach;
    const half = deep * tangent, to = Math.max(0.2, deep * Math.max(0.01, share));
    const middle = V((cx / width * 2 - 1) * half * width / height, (1 - cy / height * 2) * half, -deep).applyQuaternion(eye.quaternion).add(eye.position);
    glide = { at: performance.now(), p0: eye.position.clone(), q0: eye.quaternion.clone(), r0: deep, p1: middle.addScaledVector(ahead(), -to), q1: eye.quaternion.clone(), r1: to };
    setMode('orbit');
  } else if (!was.moved && was.button === 0) {
    if (mode === 'measure') { if (was.hit) measure(was.hit.place, was.hit, e.shiftKey); }
    else if (mode === 'cut') { if (was.hit) cutAt(was.hit); }
    else if (placing) { placing.mouse = { x: e.offsetX, y: e.offsetY }; placing.at = lockHeight(aimAt(e.offsetX, e.offsetY)); placing.done = placing.mouse; placeHere(); }
    else if (pts && tool) ptsClick(e.offsetX, e.offsetY, e.shiftKey);
    else if (!clickTool(was)) {
      // A point cloud is selected by a click on one of its points, unless an element is nearer there (CoordScape 1.12).
      const deep = p => p.clone().sub(eye.position).dot(ahead()), cloud = mode === 'orbit' ? extras.under(e.offsetX, e.offsetY, camera(), width, height) : null;
      if (cloud && (!was.hit || deep(cloud.place) < deep(was.hit.place) - 0.02)) { pick(-1); extras.select(cloud.key); }
      else { extras.select(null); pick(was.hit ? was.hit.index : -1, e.ctrlKey || e.shiftKey); }
    }
  } else if (!was.moved && was.button === 2) {
    if (was.hit) { if (!sel.has(was.hit.index)) pick(was.hit.index); menu(e.clientX, e.clientY, elementMenu(was.hit)); } else menu(e.clientX, e.clientY, emptyMenu());
  }
  redraw();
});
canvas.addEventListener('pointerleave', () => { if (mLive || mHover) { mLive = null; mHover = null; redraw(); } });
canvas.addEventListener('pointercancel', () => { drag = grip = null; $('band').style.display = 'none'; });
canvas.addEventListener('dblclick', () => { if ((picked >= 0 || extras.picked) && mode === 'orbit') fit(); });
let wheel = null;
stage.addEventListener('wheel', e => {
  if (e.target.closest('#info, #menu, #cutter, #settings')) return;
  e.preventDefault();
  fitting = false;
  closeMenus();
  if (e.ctrlKey && active) { shift(active, -Math.sign(e.deltaY) * (e.shiftKey ? 0.01 : 0.1)); return; }
  glide = null;
  const edge = canvas.getBoundingClientRect(), x = e.clientX - edge.left, y = e.clientY - edge.top, now = performance.now();
  // One look at what is under the pointer is enough while it stays there.
  if (!wheel || now - wheel.at > 400 || Math.hypot(x - wheel.x, y - wheel.y) > 3) {
    const hit = under(x, y);
    let at = hit && hit.place;
    if (!at) { const half = reach * tangent; at = V((x / width * 2 - 1) * half * width / height, (1 - y / height * 2) * half, -reach).applyQuaternion(eye.quaternion).add(eye.position); }
    else if (!parallel) reach = Math.max(0.2, at.clone().sub(eye.position).dot(ahead()));
    wheel = { x, y, at: now, place: at };
  }
  wheel.at = now;
  const f = Math.pow(0.85, -Math.sign(e.deltaY) * Math.min(3, Math.max(1, Math.abs(e.deltaY) / 100))), to = Math.max(0.15, reach * f), g = to / reach;
  if (parallel) {
    // Slides across only: going nearer changes nothing in a parallel view but how much of it is seen.
    const off = wheel.place.clone().sub(eye.position), deep = ahead().multiplyScalar(off.dot(ahead()));
    eye.position.add(off.sub(deep).multiplyScalar(1 - g));
    eye.position.addScaledVector(ahead(), reach - to);
  } else eye.position.lerp(wheel.place, 1 - g);
  reach = to;
  redraw();
}, { passive: false });

const SHORTS = { mv: 'move', cc: 'copy', ro: 'rotate' };
let typed = '', typedAt = 0, typedWait = 0;
addEventListener('keydown', e => {
  if (e.key === 'Shift') keys.add('shift');
  if (e.key === 'Alt') { keys.add('alt'); e.preventDefault(); }
  if (e.altKey && e.key === ' ') e.preventDefault();
  if (keyWanted && takeKey(e)) return;
  if (e.key === 'Escape' && dropGizmo()) { e.preventDefault(); return; }
  if (placing && !/^(INPUT|SELECT)$/.test(e.target.tagName)) {
    if (e.key === 'Escape') { stopPlacing(); e.preventDefault(); return; }
    if (e.key === ' ') { e.preventDefault(); if (!e.repeat) { placing.angle = (placing.angle + Math.PI / 2) % (2 * Math.PI); placing.done = null; if ($('placeTurn')) $('placeTurn').value = Math.round(placing.angle * 180 / Math.PI) % 360; redraw(); } return; }
  }
  if (/^(INPUT|SELECT)$/.test(e.target.tagName) && e.target.type !== 'checkbox' && e.target.type !== 'range') return;
  if (!$('ask').hidden) { if (e.key === 'Escape') $('askNo').click(); else if (e.key === 'Enter') $('askYes').click(); return; }
  const key = e.key.toLowerCase();
  // Reviewing clashes (CoordScape 1.10): the up and down arrows go through those listed, 1, 2 and 3 rate the one looked at green, amber
  // or red, and 0 takes its rating off. Only while the results are shown.
  if (!$('clashPanel').hidden && clashTab === 'results' && clashFound.length && !e.ctrlKey && !e.altKey) {
    if (key === 'arrowdown' || key === 'arrowup') { e.preventDefault(); stepClash(key === 'arrowdown' ? 1 : -1); return; }
    const digit = /^Digit[0-3]$/.test(e.code) ? e.code.slice(-1) : /^[0-3]$/.test(e.key) ? e.key : '';
    if (digit && clashOn >= 0) { e.preventDefault(); rateClash(clashFound[clashOn], digit === '0' ? '' : RATE_KEYS[digit]); return; }
  }
  // Moving about in every mode, as in Enscape: W A S D or the arrows, E up and Q down (not when walking: the floor holds you). Settings changes the keys.
  if ((Object.values(set.keys).includes(key) || /^arrow(up|down|left|right)$/.test(key)) && !e.ctrlKey) { keys.add(key); fitting = false; e.preventDefault(); glide = null; redraw(); return; }
  // Undo and redo, as in Revit (CoordScape 1.10): Revit's own, on its last change.
  if (e.ctrlKey && !e.altKey && (key === 'z' || key === 'y')) { e.preventDefault(); if (!e.repeat) undoRedo(key === 'y' || e.shiftKey ? 'redo' : 'undo'); return; }
  if (e.ctrlKey) return;
  if (!e.altKey && ptsKey(e)) { e.preventDefault(); return; }
  if (e.key === 'Shift' && pts && pts.mouse) { ptsAim(pts.mouse.x, pts.mouse.y, true); return; }
  // Two-letter shortcuts, as in Revit: MV move, CC copy, RO rotate. C alone is still Box cut, a moment later.
  if (!e.altKey && /^[a-z]$/.test(key)) {
    const now = performance.now(), two = (now - typedAt < 900 ? typed : '') + key, short = SHORTS[two.slice(-2)];
    if (short) { clearTimeout(typedWait); typed = ''; startPoints(short); e.preventDefault(); return; }
    if (Object.keys(SHORTS).some(s => s[0] === key)) {
      clearTimeout(typedWait); typed = key; typedAt = now;
      if (key === 'c') typedWait = setTimeout(() => { if (typed === 'c') { typed = ''; $('boxCut').click(); } }, 450);
      e.preventDefault(); return;
    }
    typed = '';
  }
  // The number keys set the speed, as in Twinmotion: 1 slowest, 9 fastest.
  if (/^[1-9]$/.test(e.key) || /^Digit[1-9]$/.test(e.code)) {
    settings({ speed: +(e.code.slice(-1) || e.key) });
    hint('Speed ' + set.speed + ': ' + SPEEDS[set.speed - 1] + ' m/s. Shift: three times as fast, Alt: a third.');
    e.preventDefault();
    return;
  }
  if (e.altKey) return;
  if (key === 'f') fit();
  else if (key === 'home') go('home');
  else if (key === 'p') $('ortho').click();
  else if (key === ' ' && active) straight(active);
  // Space turns what is selected of the live model 90°, each about its own middle, as Revit's Space does while placing; with nothing
  // selected it walks, as in Enscape's walk toggle: again to stop.
  else if (key === ' ' && liveOn && sel.size && mode !== 'walk' && hostIds() && hostIds().length) { if (!e.repeat) turnSelected(); }
  else if (key === ' ') { if (e.repeat) { e.preventDefault(); return; } setMode(mode === 'walk' ? 'orbit' : 'walk'); hint(mode === 'walk' ? 'Walking: W A S D to move, right drag or drag to look. Space again to stop.' : 'Walk off.'); }
  else if (key === 'h' || key === 'delete') $('hide').click();
  else if (key === 'escape') {
    if (tool) { setTool(null); redraw(); e.preventDefault(); return; }
    if (!$('menu').hidden || !$('styles').hidden || !$('settings').hidden) { closeMenus(); $('settings').hidden = true; }
    else if (mode === 'measure' && stopMeasure()) hint('Measure stopped. The others stay until Done.');
    else if (extras.picked) extras.select(null);
    else if (picked >= 0) pick(-1);
    else if (mode !== 'orbit') setMode('orbit');
    else if (chosen.size + solo.size) unIsolate();
    redraw();
  }
  else return;
  e.preventDefault();
});
// The window lost the keyboard (another window, Alt+Tab): no key stays held, no drag goes on, the cursor is the mode's again.
addEventListener('blur', () => { keys.clear(); drag = null; if (grip && grip.one.gizmo !== undefined) dropGizmo(); grip = null; $('band').style.display = 'none'; setMode(mode); });
canvas.addEventListener('lostpointercapture', () => { if (drag && drag.button !== 0) drag = null; });
addEventListener('keyup', e => { keys.delete(e.key.toLowerCase()); if (e.key === 'Shift' && pts && pts.mouse) ptsAim(pts.mouse.x, pts.mouse.y, false); if (e.key === 'Alt') e.preventDefault(); });
addEventListener('blur', () => { keys.clear(); closeMenus(); });

for (const b of document.querySelectorAll('[data-face]')) b.onclick = () => go(b.dataset.face);
$('fit').onclick = fit;
$('home').onclick = () => go('home');
$('ortho').onclick = () => settings({ parallel: !parallel });
$('ghost').oninput = () => { shared.ghost.value = $('ghost').value / 100; redraw(); };

// ============================================================ one element

/** Ctrl or Shift + click adds an element to what is selected, or takes it off; a plain click selects it alone. */
function pick(index, add) {
  if (!add) sel.clear();
  if (index >= 0) {
    if (add && sel.has(index)) { sel.delete(index); index = sel.size ? [...sel].pop() : -1; }
    else sel.add(index);
  }
  picked = index;
  selected();
  const row = index >= 0 ? rowOf[index] : null;
  here = row ? row.key : null;
  paint();
  // One the search had left out is brought into the list, and goes again with the next click.
  const inList = new Set([...$('list').children].map(div => div.dataset.key)), wants = new Set(fits().map(one => one.key));
  if (inList.size !== wants.size || [...wants].some(key => !inList.has(key))) fill(); else mark();
  const div = row && [...$('list').children].find(one => one.dataset.key === here);
  if (div) div.scrollIntoView({ block: 'nearest' });
  $('info').hidden = index < 0;
  if (index < 0) return;
  const name = cell(index, CATEGORY);
  $('infoName').textContent = cell(index, NAME) || name;
  $('infoIsolate').title = 'Isolate ' + name; $('infoHide').title = 'Hide ' + name;
  props(index);
  $('infoFacts').replaceChildren(...[['Category', CATEGORY], ['Family', FAMILY], ['Type', TYPE], ['Level', LEVEL], ['IFC class', CLASS], ['IFC GUID', GUID], ['Element id', ID]].map(pair => [pair[0], cell(index, pair[1])])
    .concat([['Model', home[index].name]]).filter(pair => pair[1]).map(pair => { const d = make('div'); d.append(make('b', '', pair[0]), make('span', '', pair[1])); return d; }));
}
$('infoClose').onclick = () => pick(-1);
$('infoIsolate').onclick = () => isolateKind(cell(picked, CATEGORY));
$('infoHide').onclick = () => hideKind(cell(picked, CATEGORY));
function isolateKind(name) {
  if (way !== 0) { way = 0; $('way').value = 0; chosen.clear(); rebuild(); }
  $('find').value = ''; solo.clear(); chosen = new Set([name]); last = name;
  pick(-1); isolate(true);
  const div = [...$('list').children].find(one => one.dataset.key === name);
  if (div) div.scrollIntoView({ block: 'nearest' });
}

// ============================================================ the menu of a right click

function menu(x, y, items) {
  $('menu').replaceChildren(...items.map(item => {
    if (typeof item === 'string') return make('div', 'title', item, item);
    const b = make('button', (item.on ? 'ticked ' : '') + (item.icon ? 'with ' : '') + (item.big ? 'big' : ''), item.text, item.text);
    // The bigger tools have their symbol, as on the tool bar; cutting ones stand out in orange.
    if (item.icon) { b.innerHTML = icon(item.icon) + '<span></span>'; b.lastElementChild.textContent = item.text; }
    b.onclick = () => { closeMenus(); item.does(); };
    return b;
  }));
  $('menu').hidden = false;
  const edge = stage.getBoundingClientRect(), size = $('menu').getBoundingClientRect();
  $('menu').style.left = Math.max(4, Math.min(x - edge.left, width - size.width - 4)) + 'px';
  $('menu').style.top = Math.max(4, Math.min(y - edge.top, height - size.height - 4)) + 'px';
}
function closeMenus() { $('menu').hidden = $('styles').hidden = true; }
addEventListener('pointerdown', e => { if (!e.target.closest('#menu, #display')) closeMenus(); });

const toggle = (set, one) => { if (!set.delete(one)) set.add(one); cutsChanged(); };
function elementMenu(hit) {
  const i = hit.index, name = cell(i, CATEGORY), m = home[i], several = models.size > 1;
  return [
    'Cut', { text: 'Cut here', icon: 'cut', big: true, does: () => { const p = project(hit.place), at = p && under(p[0], p[1], true); if (at) cutAt(at); } }, { text: 'Box cut round this element', icon: 'box', big: true, does: () => boxRound([i]) },
    'Hide', { text: 'This element', icon: 'hide', does: () => { pick(-1); vanish([i], true); } }, { text: 'Category: ' + name, icon: 'hide', does: () => hideKind(name) }, ...(several ? [{ text: 'Model: ' + m.name, icon: 'hide', does: () => veil(m, true) }] : []),
    'Isolate', { text: 'This element', icon: 'isolate', does: () => { chosen.clear(); solo = new Set([i]); pick(-1); isolate(true); } }, { text: 'Category: ' + name, icon: 'isolate', does: () => isolateKind(name) },
    ...(cuts.length || box ? ['Leave whole when cutting', { text: 'This element', icon: 'whole', on: spare.ones.has(i), does: () => toggle(spare.ones, i) }, { text: 'Category: ' + name, icon: 'whole', on: spare.kinds.has(name), does: () => toggle(spare.kinds, name) },
      ...(several ? [{ text: 'Model: ' + m.name, icon: 'whole', on: spare.models.has(m.key), does: () => toggle(spare.models, m.key) }] : []), { text: 'Remove cuts', icon: 'uncut', does: uncut }] : []),
    ...(anyGone() ? ['Hidden', { text: 'Show everything', icon: 'show', does: showAll }] : []),
    'Colour', { text: sel.size > 1 ? 'The ' + sel.size + ' selected' : 'This element', icon: 'colour', does: () => colourPick('Colour of ' + (sel.size > 1 ? 'the ' + sel.size + ' selected' : 'this element'), (hex, off) => colourOnes(sel.size ? [...sel] : [i], hex, off), colourNow(sel.size ? [...sel] : [i])) },
    { text: 'Category: ' + name, icon: 'colour', does: () => colourPick('Colour of ' + name, (hex, off) => colourKind(name, hex, off), recolour.kinds.get(name)) },
    ...(recolour.ones.size + recolour.kinds.size ? [{ text: 'Reset all colours', icon: 'uncolour', does: resetColours }] : []),
  ];
}
function rowMenu(row) {
  const off = row.there.every(i => gone[i]);
  return [row.key, { text: 'Box cut round it', icon: 'box', big: true, does: () => boxRound(row.there) },
    { text: off ? 'Show' : 'Hide', icon: off ? 'show' : 'hide', does: () => way === 0 && !off ? hideKind(row.key) : vanish(row.there, !off) }, { text: 'Isolate', icon: 'isolate', does: () => { solo.clear(); chosen = new Set([row.key]); last = row.key; isolate(true); } },
    ...(way === 0 ? [{ text: 'Leave whole when cutting', icon: 'whole', on: spare.kinds.has(row.key), does: () => toggle(spare.kinds, row.key) }, { text: 'Colour', icon: 'colour', does: () => colourPick('Colour of ' + row.key, (hex, off) => colourKind(row.key, hex, off), recolour.kinds.get(row.key)) }] : [{ text: 'Colour', icon: 'colour', does: () => colourPick('Colour of ' + row.key, (hex, off) => colourOnes(row.there, hex, off), colourNow(row.there)) }]),
    ...(recolour.ones.size + recolour.kinds.size ? [{ text: 'Reset all colours', icon: 'uncolour', does: resetColours }] : [])];
}
// ============================================================ colours given here (CoordScape 1.9)

let colourClear = 0;
const SWATCHES = ['#e5484d', '#f76b15', '#ffc53d', '#46a758', '#12a594', '#0090ff', '#3e63dd', '#8e4ec6', '#d6409f', '#ad7f58', '#8b8d98', '#1c2024'];
/** A row of colours to click, and any colour at all; the colour goes on at once. */
/**
 * The colour box (CoordScape 1.10.1): a swatch or any colour is chosen, and the transparency, and Apply puts both on. It opens with the colour
 * and transparency already given, so only the transparency can be changed. A double click on a swatch puts it on at once.
 */
function colourPick(title, apply, now) {
  const box = $('palette');
  let hex = now !== undefined ? now % 16777216 : parseInt(SWATCHES[0].slice(1), 16);
  if (now !== undefined) colourClear = Math.floor(now / 16777216);
  const own = make('input', ''); own.type = 'color'; own.title = 'Any colour';
  const head = make('div', 'head', title), shut = make('button', 'plain', '\u2715', 'Close'); shut.onclick = () => { box.hidden = true; }; head.append(shut);
  const swatches = make('div', 'swatches'), chip = make('span', 'chip');
  const clearRow = make('label', 'slide'), clearIn = make('input', ''), clearOut = make('output', '');
  clearIn.type = 'range'; clearIn.min = 0; clearIn.max = 90; clearIn.step = 10; clearIn.value = colourClear * 10;
  const shown = () => {
    const css = '#' + hex.toString(16).padStart(6, '0');
    own.value = css; chip.style.background = css; chip.style.opacity = 1 - colourClear * 0.1; clearOut.textContent = clearIn.value + '%';
    for (const b of swatches.children) b.classList.toggle('on', b.title.toLowerCase() === css);
  };
  clearIn.oninput = () => { colourClear = +clearIn.value / 10; shown(); };
  clearRow.title = 'How see-through the colour makes them: 0% solid, 90% almost gone'; clearRow.append('Transparency ', clearIn, clearOut);
  const put = () => { apply(hex + colourClear * 16777216); box.hidden = true; };
  for (const c of SWATCHES) { const b = make('button', 'sw', undefined, c); b.style.background = c; b.onclick = () => { hex = parseInt(c.slice(1), 16); shown(); }; b.ondblclick = put; swatches.append(b); }
  own.oninput = () => { hex = parseInt(own.value.slice(1), 16); shown(); };
  const line = make('div', 'line'); line.append(own, make('span', 'small', 'Any colour'), chip);
  const go = make('button', 'apply', 'Apply', 'Put the colour and the transparency on'); go.onclick = put;
  const off = make('button', 'plain', 'Take this colour off'); off.onclick = () => { apply(0, true); box.hidden = true; };
  const foot = make('div', 'foot'); foot.append(off, go);
  box.replaceChildren(head, swatches, line, clearRow, foot);
  shown();
  box.hidden = false;
}
/** The colour already given to the first of these elements, if any. */
function colourNow(list) { for (const i of list) { if (!home[i]) continue; const v = recolour.ones.get((home[i].group || home[i].key) + '|' + cell(i, ID)); if (v !== undefined) return v; } return undefined; }function colourOnes(list, hex, off) {
  for (const i of list) { if (!home[i]) continue; const key = (home[i].group || home[i].key) + '|' + cell(i, ID); if (off) recolour.ones.delete(key); else recolour.ones.set(key, hex); }
  hint(off ? 'Colour taken off.' : 'Coloured: ' + say(list.length) + (list.length === 1 ? ' element' : ' elements') + '. Reset colours brings back the view\'s own.');
  recolourNow();
}
function colourKind(name, hex, off) { if (off) recolour.kinds.delete(name); else recolour.kinds.set(name, hex); hint(off ? 'Colour taken off ' + name + '.' : name + ' coloured. Reset colours brings back the view\'s own.'); recolourNow(); }
function resetColours() { recolour.ones.clear(); recolour.kinds.clear(); hint('Colours reset: the view\'s own again.'); recolourNow(); }
function showRecolour() {
  const n = recolour.ones.size + recolour.kinds.size;
  $('recolourReset').hidden = !n;
  label($('recolourReset'), 'Reset colours (' + n + ')', 'uncolour');
}

const anyGone = () => gone.includes(1) || [...models.values()].some(m => m.hidden);
const emptyMenu = () => [...(box ? [] : [{ text: 'Box cut round the whole model', icon: 'box', big: true, does: () => boxRound(null) }]), ...(cuts.length || box ? [{ text: 'Remove cuts', icon: 'uncut', does: uncut }] : []),
  ...(recolour.ones.size + recolour.kinds.size ? [{ text: 'Reset all colours', icon: 'uncolour', does: resetColours }] : []),
  ...(anyGone() ? [{ text: 'Show everything hidden', icon: 'show', does: showAll }] : []), ...(chosen.size + solo.size ? [{ text: 'Stop isolating', icon: 'show', does: unIsolate }] : []),
  ...extraMenu(), { text: 'Zoom to fit', icon: 'fit', does: fit }, { text: 'Home', icon: 'home', does: () => go('home') }];

// ============================================================ cutting

const cuts = [], spare = { ones: loose, kinds: new Set(), models: new Set() }; // spare: what the cuts leave whole
let box = null, active = null, grip = null, named = 0;                          // active: the cut that Ctrl + wheel moves, or the box's side

/** A cut along the face that was clicked: level on anything flat, upright on anything standing. What is on the viewer's side goes. */
function cutAt(hit) {
  if (cuts.length >= MOST) { hint('Six cuts is the most. Remove one first.'); return; }
  const level = Math.abs(hit.face.y) > 0.7, n = level ? V(0, Math.sign(hit.face.y), 0) : V(hit.face.x, 0, hit.face.z).normalize();
  const toEye = parallel ? ahead().negate() : eye.position.clone().sub(hit.place);
  if (n.dot(toEye) < 0) n.negate();
  // A hair in front, so the face itself stays.
  const at = hit.place.clone().addScaledVector(n, 0.005), cut = { level, n, at, name: (level ? 'Horizontal' : 'Vertical') + ' cut ' + ++named };
  cuts.push(cut);
  active = cut;
  setMode('orbit');
  cutsChanged();
}
function boxRound(some) {
  const round = bounds(some);
  if (round.isEmpty()) return;
  box = round.expandByScalar(some ? 0.1 : 0.01);
  active = { side: 4 };
  if (some) look(box, ahead().negate());
  cutsChanged();
}
function uncut() { cuts.length = 0; box = active = null; named = 0; spare.ones.clear(); spare.kinds.clear(); spare.models.clear(); cutsChanged(); }
/** What was cut or left whole may have gone with its model. */
function trim() { if (!models.size) return; for (const name of spare.kinds) if (!kind(name).length) spare.kinds.delete(name); showCuts(); }
$('boxCut').onclick = () => {
  if (box) { box = null; if (active && !active.n) active = cuts.at(-1) || null; cutsChanged(); return; }
  const some = [];
  if (picked >= 0) some.push(picked);
  else if (chosen.size + solo.size) each(i => { if (shown(i) && (solo.has(i) || chosen.has(rowOf[i].key))) some.push(i); });
  boxRound(some.length ? some : null);
};
$('uncut').onclick = uncut;

/** Moves a cut along its own direction; metres, towards the side that is cut away. */
function shift(one, by) {
  if (one.n) one.at.addScaledVector(one.n, by);
  else {
    const axis = one.side % 3, top = one.side > 2;
    if (top) box.max.setComponent(axis, Math.max(box.min.getComponent(axis) + 0.02, box.max.getComponent(axis) + by));
    else box.min.setComponent(axis, Math.min(box.max.getComponent(axis) - 0.02, box.min.getComponent(axis) - by));
  }
  cutsChanged();
}
function straight(one) {
  const n = one.n ? one.n.clone() : sideOf(one.side).n;
  if (Math.abs(n.y) > 0.99) n.z = 0.0001;
  look(wanted(), n.normalize());
}
const sideOf = side => { const n = V().setComponent(side % 3, side > 2 ? 1 : -1), at = box.getCenter(V()); at.setComponent(side % 3, (side > 2 ? box.max : box.min).getComponent(side % 3)); return { n, at }; };

function cutsChanged() {
  cuts.forEach((cut, index) => shared.planes.value[index].set(cut.n.x, cut.n.y, cut.n.z, cut.n.dot(cut.at)));
  shared.planeCount.value = cuts.length;
  shared.boxed.value = !!box;
  if (box) { shared.low.value.copy(box.min); shared.high.value.copy(box.max); }
  showCuts();
  paint();
}
function showCuts() {
  $('cutter').hidden = !cuts.length && !box;
  $('boxCut').classList.toggle('on', !!box);
  $('uncut').disabled = !cuts.length && !box;
  const lineOf = (one, name, on, buttons) => {
    const div = make('div', 'cut' + (on ? ' on' : ''));
    div.append(make('span', 'name', name));
    for (const [text, title, does] of buttons) { const b = make('button', 'mini', text, title); b.onclick = e => { e.stopPropagation(); does(); }; div.append(b); }
    div.onclick = () => { active = one; showCuts(); redraw(); };
    return div;
  };
  const close = ['✕', 'Remove this cut'];
  $('cutList').replaceChildren(
    ...cuts.map(cut => lineOf(cut, cut.name + (cut.level ? ', ' + (cut.at.y + ground).toFixed(2) + ' m' : ''), active === cut, [['Flip', 'Cut away the other side', () => { cut.n.negate(); active = cut; cutsChanged(); }], ['Look', 'Look straight at it (Space)', () => straight(cut)],
      [...close, () => { cuts.splice(cuts.indexOf(cut), 1); if (active === cut) active = cuts.at(-1) || (box ? { side: 4 } : null); cutsChanged(); }]])),
    ...(box ? [lineOf(active && !active.n ? active : { side: 4 }, 'Box cut', active && !active.n, [['Fit', 'Zoom to the box', () => look(box, ahead().negate())], [...close, () => $('boxCut').click()]])] : []));
  const left = [...[...spare.models].map(key => [spare.models, key, models.has(key) ? models.get(key).name : key]), ...[...spare.kinds].map(name => [spare.kinds, name, name]), ...[...spare.ones].filter(i => home[i]).map(i => [spare.ones, i, cell(i, NAME) || 'Element ' + cell(i, ID)])];
  $('spared').replaceChildren(...(left.length ? [make('div', 'small', 'Left whole:')] : []), ...left.slice(0, 12).map(([set, one, name]) => { const b = make('button', 'mini', name + '  ✕', 'Cut it again'); b.onclick = () => toggle(set, one); return b; }));
}

/** Takes hold of a cut's arrow. */
function hold(one, e) {
  active = one;
  const { n, at } = one.n ? one : sideOf(one.side), step = reach * 0.02, a = project(at), b = project(at.clone().addScaledVector(n, step));
  if (!a || !b) return;
  const edge = canvas.getBoundingClientRect(), far = parallel ? reach : at.clone().sub(eye.position).dot(ahead()), metre = height / (2 * far * tangent); // dots for a metre seen side on
  let way = [(b[0] - a[0]) / step, (b[1] - a[1]) / step];
  // Seen end on, the arrow has no direction of its own on the screen: up is away from the model.
  if (Math.hypot(...way) < metre * 0.2) way = [0, -metre];
  grip = { one, way, x: e.clientX - edge.left, y: e.clientY - edge.top };
  canvas.setPointerCapture(e.pointerId);
  showCuts();
}
function slide(x, y) {
  const { way, one } = grip, by = ((x - grip.x) * way[0] + (y - grip.y) * way[1]) / (way[0] ** 2 + way[1] ** 2);
  grip.x = x; grip.y = y;
  if (one.rbox !== undefined) pullBox(one.rbox, by); else shift(one, by);
}
$('lines').addEventListener('pointerdown', e => {
  const gizmo = e.target.closest('[data-gizmo]');
  if (gizmo && e.button === 0) { e.preventDefault(); e.stopPropagation(); glide = null; holdGizmo(+gizmo.dataset.gizmo, e); return; }
  if (e.button === 0 && e.target.closest('[data-rbox]') && !e.target.closest('[data-grip]')) {
    // Revit's section box: a click on its outline shows or hides the faces to pull.
    e.preventDefault(); e.stopPropagation();
    rboxOn = !rboxOn; redraw();
    return;
  }
  const on = e.target.closest('[data-grip]');
  if (!on || e.button !== 0) return;
  e.preventDefault(); e.stopPropagation();
  glide = null;
  const id = on.dataset.grip;
  if (id[0] === 'r') { holdBox(+id.slice(1), e); return; }
  // A measure's own cross takes it away (CoordScape 1.10); the others are handles to stretch it.
  if (id[0] === 'm') { if (id[1] === 'x') { measures.splice(+id.slice(2), 1); mLive = null; redraw(); showMeasureBar(); } else if (id !== 'mf') holdMeasure(id, e); return; }
  if (id[0] === 'c') { focusClash(+id.slice(1)); return; }
  hold(id[0] === 's' ? { side: +id.slice(1) } : cuts[+id.slice(1)], e);
});

// ============================================================ measuring, and what is drawn over the model

// Measuring, as Dalux has it (CoordScape 1.9): point to point, the 3-axis laser, the position marker and the shortest distance between two
// elements. Each stays until cleared (Esc, or Clear all on the measure bar), and more are added with each click. Its points are bold
// handles: drag one to stretch the measure, and it keeps measuring as it goes. Shift keeps point to point straight along X, Y or Z.
// CoordScape 1.10: point to point drawn as Dalux has it, three lines (straight, across and up) with the angles; the laser follows the
// pointer and is placed with a click; Esc stops only the measure under way, and Done takes them all away.
let mKind = 'p2p', mNear = null, mDrag = 0, mHover = null, mLive = null;
const MKINDS = [['p2p', 'Point to point', 'mp2p', 'Click two points; each pair is a measure. Shift: straight along X, Y or Z'], ['laser', '3-axis laser', 'mlaser', 'Click a point: lines run along X, Y and Z to the first thing each way'],
  ['pos', 'Position marker', 'mpos', 'Click a point: its X, Y and Z in Revit\'s coordinates'], ['near', 'Shortest distance', 'mnear', 'Click two elements: the shortest distance between them']];
const revitAxes = () => liveAxes ? [0, 1, 2].map(axisV) : [V(1, 0, 0), V(0, 0, -1), V(0, 1, 0)];
const AXIS_COLOURS = ['#e5484d', '#30a46c', '#3e8ef7'];
const mm = value => Math.round(value * 1000).toLocaleString('en-GB') + ' mm';
/** The point along X, Y or Z from a, whichever b is most along. */
function straightFrom(a, b) {
  const d = b.clone().sub(a);
  let best = null, most = -1;
  for (const axis of revitAxes()) { const s = d.dot(axis); if (Math.abs(s) > most) { most = Math.abs(s); best = axis.clone().multiplyScalar(s); } }
  return a.clone().add(best);
}
function measure(at, hit, shiftKey) {
  if (mKind === 'p2p') {
    if (first) { measures.push({ kind: 'p2p', a: first, b: shiftKey ? straightFrom(first, at) : at }); first = null; mHover = null; } else first = at;
  } else if (mKind === 'laser') { const m = mLive && mLive.at.distanceTo(at) < 1e-6 ? mLive : { kind: 'laser', at, n: hit && hit.face || null }; if (m !== mLive) laserArms(m); mLive = null; measures.push(m); }
  else if (mKind === 'pos') measures.push({ kind: 'pos', at });
  else if (mKind === 'near') {
    if (!hit) return;
    if (mNear === null) { mNear = hit.index; hint('Shortest distance: now click the second element.', true); }
    else { const m = nearest(mNear, hit.index); mNear = null; if (m) { measures.push(m); hint(''); } }
  }
  redraw(); showMeasureBar();
}
/** The laser's lines: from the point along Revit's X, Y and Z, each way, to the first surface (300 m at most). */
function laserArms(m) {
  const from = m.n ? m.at.clone().addScaledVector(m.n, 0.005) : m.at.clone();
  m.arms = [];
  revitAxes().forEach((axis, k) => {
    for (const s of [1, -1]) {
      const hit = probe(from, axis.clone().multiplyScalar(s), 300, /(?:)/);
      if (hit && hit.distance > 0.012) m.arms.push({ k, to: hit.place, d: hit.place.distanceTo(m.at) });
    }
  });
}
/** Each element's triangles, where they are on the page (metres): for the shortest distance and Clash Analysis. */
function partTris(list) {
  const want = new Set(list), parts = [], counts = new Map(), out = new Map();
  for (const m of new Set([...want].map(i => home[i]).filter(Boolean))) {
    const geos = new Set();
    for (const mesh of m.lumps || []) { if (geos.has(mesh.geometry)) continue; geos.add(mesh.geometry); parts.push({ g: mesh.geometry, e: mesh.matrix.elements }); }
  }
  for (const { g } of parts) {
    const own = g.attributes.owner.array, tri = g.index && g.index.array;
    if (!own || !tri) continue;
    for (let t = 0; t < tri.length; t += 3) { const o = own[tri[t]]; if (want.has(o)) counts.set(o, (counts.get(o) || 0) + 1); }
  }
  const at = new Map();
  for (const [i, n] of counts) { out.set(i, new Float32Array(n * 9)); at.set(i, 0); }
  for (const { g, e } of parts) {
    const own = g.attributes.owner.array, tri = g.index && g.index.array, p = g.attributes.position.array;
    if (!own || !tri || !p) continue;
    for (let t = 0; t < tri.length; t += 3) {
      const o = own[tri[t]], arr = out.get(o);
      if (!arr) continue;
      let w = at.get(o);
      for (let c = 0; c < 3; c++) {
        const v = tri[t + c] * 3, x = p[v], y = p[v + 1], z = p[v + 2];
        arr[w++] = e[0] * x + e[4] * y + e[8] * z + e[12]; arr[w++] = e[1] * x + e[5] * y + e[9] * z + e[13]; arr[w++] = e[2] * x + e[6] * y + e[10] * z + e[14];
      }
      at.set(o, w);
    }
  }
  return out;
}
/** The shortest distance between two elements, measured on their triangles. */
function nearest(a, b) {
  if (a === b) { hint('Click two different elements.'); return null; }
  const parts = partTris([a, b]);
  if (!parts.get(a) || !parts.get(b)) { hint('The shape of one of them is not here to measure.'); return null; }
  const r = geom.distance(geom.prepare(parts.get(a)), geom.prepare(parts.get(b)));
  if (!r.p) return null;
  return { kind: 'near', ia: a, ib: b, a: V(...r.p), b: V(...r.q), d: r.d };
}
/** Where a point is in Revit's coordinates, mm (its internal origin in the live view; the model's own otherwise). */
function revitMm(p) {
  if (liveZero && liveAxes) { const d = p.clone().sub(V(...liveZero)); return [0, 1, 2].map(k => d.dot(axisV(k)) * 1000); }
  return [p.x * 1000, -p.z * 1000, p.y * 1000];
}
function holdMeasure(id, e) { const [i, k] = id.slice(1).split('.'); grip = { one: { meas: +i, k } }; canvas.setPointerCapture(e.pointerId); }
function slideMeasure(x, y, shiftKey) {
  const m = measures[grip.one.meas], now = performance.now();
  if (!m || now - mDrag < (m.kind === 'laser' ? 90 : 25)) return;
  mDrag = now;
  const hit = under(x, y, m.kind === 'laser');
  if (!hit) return;
  if (m.kind === 'near') { m[grip.one.k] = hit.place; m.over = hit.index; }
  else if (m.kind === 'p2p') { const other = grip.one.k === 'a' ? m.b : m.a; m[grip.one.k] = shiftKey ? straightFrom(other, hit.place) : hit.place; }
  else { m.at = hit.place; if (m.kind === 'laser') { m.n = hit.face; laserArms(m); } }
  redraw();
}
function letGoMeasure() {
  const k = grip && grip.one.k, m = measures[grip.one.meas];
  if (m && m.kind === 'near' && m.over !== undefined) { const r = nearest(k === 'a' ? m.over : m.ia, k === 'a' ? m.ib : m.over); delete m.over; if (r) Object.assign(m, r); }
  if (m && m.kind === 'laser') laserArms(m);
}
function clearMeasures() { measures.length = 0; first = null; mNear = null; mHover = null; mLive = null; redraw(); showMeasureBar(); }
/** Esc while measuring: the measure under way stops (its first point, or the laser following the pointer); those made stay. */
function stopMeasure() { const was = !!(first || mNear !== null || mLive); first = null; mNear = null; mHover = null; mLive = null; redraw(); return was; }
/** The laser following the pointer, before it is placed with a click. */
function aimLaser(x, y) {
  const now = performance.now();
  if (now - mDrag < 70) return;
  mDrag = now;
  const h = under(x, y, true);
  if (!h) { if (mLive) { mLive = null; redraw(); } return; }
  mLive = { kind: 'laser', at: h.place, n: h.face || null }; laserArms(mLive); redraw();
}
function setMeasureKind(kind) {
  mKind = kind; first = null; mNear = null; mHover = null; mLive = null;
  if (mode !== 'measure') setMode('measure');
  const k = MKINDS.find(one => one[0] === kind);
  hint(k[1] + ': ' + k[3].charAt(0).toLowerCase() + k[3].slice(1) + '. Drag a handle to stretch it; Esc stops the one under way, Done takes them all away.', true);
  showMeasureBar(); redraw();
}
/** The measure bar, at the top while measuring: which measure, how many there are, and Clear all. */
function showMeasureBar() {
  // Shown while measuring, and while there are measures: they stay (Esc does not take them) until Done.
  const bar = $('measureBar');
  bar.hidden = mode !== 'measure' && !measures.length;
  if (bar.hidden) return;
  bar.replaceChildren(...MKINDS.map(([kind, text, ic, tip]) => { const b = make('button', mode === 'measure' && kind === mKind ? 'on' : '', undefined, tip); b.innerHTML = icon(ic) + '<span></span>'; b.lastElementChild.textContent = text; b.onclick = () => setMeasureKind(kind); return b; }),
    make('span', 'count', measures.length === 1 ? '1 measure' : measures.length + ' measures'));
  const done = make('button', 'done', 'Done', 'Done: take every measure away and stop measuring. The cross on a measure takes that one away'); done.onclick = () => { clearMeasures(); if (mode === 'measure') setMode('orbit'); showMeasureBar(); };
  bar.append(done);
}
/** The measures, drawn over the model: lines, bold handles and their numbers. */
function drawMeasures() {
  let svg = '';
  const tags = [], handle = (id, p, cls = '') => { const s = project(p); return s ? `<g class="mh ${cls}" data-grip="m${id}"><circle class="area" cx="${s[0]}" cy="${s[1]}" r="18"/><circle class="ring" cx="${s[0]}" cy="${s[1]}" r="9"/><circle class="pin" cx="${s[0]}" cy="${s[1]}" r="3.5"/></g>` : ''; };
  const tag = (html, p, q, cls) => { const s = project(p), t = q ? project(q) : s; if (!s || !t) return; const d = make('div', 'mtag ' + (cls || '')); d.innerHTML = html; d.style.left = (s[0] + t[0]) / 2 + 'px'; d.style.top = (s[1] + t[1]) / 2 + 'px'; tags.push(d); };
  const line = (a, b, cls, colour) => { const p = project(a), q = project(b); return p && q ? `<line class="mline ${cls || ''}" x1="${p[0]}" y1="${p[1]}" x2="${q[0]}" y2="${q[1]}"${colour ? ` style="stroke:${colour}"` : ''}/>` : ''; };
  // The cross that takes one measure away, a little off the point it belongs to.
  const cross = (i, p, dx = 0, dy = -24) => { const s = project(p); return s ? `<g class="mx" data-grip="mx${i}"><title>Take this measure away</title><circle cx="${s[0] + dx}" cy="${s[1] + dy}" r="9"/><path d="M${s[0] + dx - 3.5} ${s[1] + dy - 3.5}l7 7m0 -7l-7 7"/></g>` : ''; };
  // Point to point as Dalux draws it: the straight line (green), across at the higher point's height (red) and up (blue), the right
  // angle where they meet, and the angle the straight line makes at each end.
  const triangle = (a, b, live) => {
    const upA = revitAxes()[2], rise = b.clone().sub(a).dot(upA), top = rise >= 0 ? b : a, low = rise >= 0 ? a : b, h = Math.abs(rise);
    const corner = low.clone().addScaledVector(upA, h), across = corner.distanceTo(top), d = a.distanceTo(b), cls = live ? ' rubber' : '';
    let s = line(a, b, 'direct' + cls);
    tag(`<b>${mm(d)}</b>`, a, b, 'direct' + cls);
    if (across > 0.001 && h > 0.001) {
      s += line(top, corner, 'across' + cls) + line(corner, low, 'up' + cls);
      tag(`<b>${mm(across)}</b>`, top, corner, 'axis0' + cls); tag(`<b>${mm(h)}</b>`, corner, low, 'axis2' + cls);
      const c = project(corner), t = project(top), l = project(low);
      if (c && t && l) {
        const u = [t[0] - c[0], t[1] - c[1]], v = [l[0] - c[0], l[1] - c[1]], lu = Math.hypot(...u) || 1, lv = Math.hypot(...v) || 1, k = Math.min(12, lu / 3, lv / 3);
        const p1 = [c[0] + u[0] / lu * k, c[1] + u[1] / lu * k], p3 = [c[0] + v[0] / lv * k, c[1] + v[1] / lv * k];
        s += `<path class="mright" d="M${p1[0]} ${p1[1]}L${p1[0] + v[0] / lv * k} ${p1[1] + v[1] / lv * k}L${p3[0]} ${p3[1]}"/>`;
      }
      const atTop = Math.atan2(h, across) * 180 / Math.PI;
      tag(atTop.toFixed(2) + '°', top.clone().lerp(low, Math.min(0.18, 0.6 / Math.max(d, 0.01))), null, 'angle' + cls);
      tag((90 - atTop).toFixed(2) + '°', low.clone().lerp(top, Math.min(0.18, 0.6 / Math.max(d, 0.01))), null, 'angle' + cls);
    }
    return s;
  };
  measures.forEach((m, i) => {
    if (m.kind === 'p2p') {
      svg += triangle(m.a, m.b) + handle(i + '.a', m.a) + handle(i + '.b', m.b) + cross(i, m.a.clone().lerp(m.b, 0.5));
    } else if (m.kind === 'near') {
      svg += line(m.a, m.b, 'near') + handle(i + '.a', m.a) + handle(i + '.b', m.b) + cross(i, m.a.clone().lerp(m.b, 0.5));
      tag(`<b>${mm(m.d)}</b><small>shortest</small>`, m.a, m.b, 'near');
    } else if (m.kind === 'laser') {
      for (const arm of m.arms || []) { svg += line(m.at, arm.to, 'laser', AXIS_COLOURS[arm.k]) + `<circle class="mend" cx="${(project(arm.to) || [0])[0]}" cy="${(project(arm.to) || [0, 0])[1]}" r="3" style="fill:${AXIS_COLOURS[arm.k]}"/>`; tag(`<b>${mm(arm.d)}</b>`, m.at, arm.to, 'axis' + arm.k); }
      svg += handle(i + '.at', m.at, 'laser') + cross(i, m.at, 22, -22);
    } else if (m.kind === 'pos') {
      const [x, y, z] = revitMm(m.at);
      svg += handle(i + '.at', m.at, 'pos') + cross(i, m.at, -22, -22);
      const s = project(m.at);
      if (s) { const d = make('div', 'mtag pos'); d.innerHTML = `<span><i style="color:${AXIS_COLOURS[0]}">X</i> ${Math.round(x).toLocaleString('en-GB')}</span><span><i style="color:${AXIS_COLOURS[1]}">Y</i> ${Math.round(y).toLocaleString('en-GB')}</span><span><i style="color:${AXIS_COLOURS[2]}">Z</i> ${Math.round(z).toLocaleString('en-GB')}</span>`; d.style.left = s[0] + 'px'; d.style.top = s[1] + 'px'; tags.push(d); }
    }
  });
  if (first) {
    svg += handle('f', first, 'first');
    if (mHover) svg += triangle(first, mHover, true);
  }
  // The laser following the pointer: placed where it is with a click.
  if (mLive && mode === 'measure' && mKind === 'laser') {
    for (const arm of mLive.arms || []) { svg += line(mLive.at, arm.to, 'laser rubber', AXIS_COLOURS[arm.k]); tag(`<b>${mm(arm.d)}</b>`, mLive.at, arm.to, 'axis' + arm.k + ' rubber'); }
    svg += handle('f', mLive.at, 'first laser');
  }
  return { svg, tags };
}
/** Where a point is on the screen, or null when it is behind. */
const project = p => { const q = p.clone().project(camera()); return q.z > 1 || q.z < -1 ? null : [(q.x + 1) / 2 * width, (1 - q.y) / 2 * height]; };
const EDGES = [[0, 1], [2, 3], [4, 5], [6, 7], [0, 2], [1, 3], [4, 6], [5, 7], [0, 4], [1, 5], [2, 6], [3, 7]];
const cornersOf = b => Array.from({ length: 8 }, (_, n) => V(n & 1 ? b.max.x : b.min.x, n & 2 ? b.max.y : b.min.y, n & 4 ? b.max.z : b.min.z));
/** The outline a cut makes in the box round everything. */
function outline(cut) {
  const c = cornersOf(whole), d = cut.n.dot(cut.at), points = [];
  for (const [a, b] of EDGES) { const u = cut.n.dot(c[a]) - d, v = cut.n.dot(c[b]) - d; if (u * v < 0) points.push(c[a].clone().lerp(c[b], u / (u - v))); }
  if (points.length < 3) return null;
  const middle = points.reduce((sum, p) => sum.add(p), V()).divideScalar(points.length), x = points[0].clone().sub(middle).normalize(), y = cut.n.clone().cross(x);
  const turn = p => { const o = p.clone().sub(middle); return Math.atan2(o.dot(y), o.dot(x)); };
  return points.sort((a, b) => turn(a) - turn(b));
}
function arrow(id, at, n, on) {
  const far = parallel ? reach : at.clone().sub(eye.position).dot(ahead()), a = project(at), b = a && project(at.clone().addScaledVector(n, far * tangent * 0.12));
  if (!b) return '';
  const dx = b[0] - a[0], dy = b[1] - a[1], long = Math.hypot(dx, dy), name = `class="grip mark${on ? ' on' : ''}" data-grip="${id}"`;
  const hub = `<circle class="hub" cx="${a[0]}" cy="${a[1]}" r="13"/><circle class="pip" cx="${a[0]}" cy="${a[1]}" r="4.5"/>`;
  // Seen end on: a ringed disc to take hold of.
  if (long < 9) return `<g ${name}><circle class="area" cx="${a[0]}" cy="${a[1]}" r="28"/><circle class="halo" cx="${a[0]}" cy="${a[1]}" r="21"/>${hub}</g>`;
  // A section marker: a disc on the cut, a bold line through it, and a circle at each end holding an arrow that points the way the cut moves.
  const x = dx / long, y = dy / long, L = 50, R = 15;
  const bubble = s => { const cx = a[0] + x * L * s, cy = a[1] + y * L * s, tx = cx + x * 8 * s, ty = cy + y * 8 * s, bx = cx - x * 6 * s, by = cy - y * 6 * s;
    return `<circle class="bubble" cx="${cx}" cy="${cy}" r="${R}"/><path class="head" d="M${tx} ${ty}L${bx - y * 8} ${by + x * 8}L${bx + y * 8} ${by - x * 8}Z"/>`; };
  return `<g ${name}><line class="area" x1="${a[0] - x * (L + R)}" y1="${a[1] - y * (L + R)}" x2="${a[0] + x * (L + R)}" y2="${a[1] + y * (L + R)}"/>`
    + `<line class="shaft" x1="${a[0] - x * (L - R)}" y1="${a[1] - y * (L - R)}" x2="${a[0] + x * (L - R)}" y2="${a[1] + y * (L - R)}"/>${bubble(1)}${bubble(-1)}${hub}</g>`;
}
function drawOver() {
  let svg = '';
  for (const index of few) {
    const b = new T.Box3(V().fromArray(boxes, index * 6), V().fromArray(boxes, index * 6 + 3)), seen = cornersOf(b).map(project);
    if (seen.includes(null)) continue;
    const x = seen.map(p => p[0]), y = seen.map(p => p[1]), x0 = Math.min(...x), y0 = Math.min(...y);
    svg += `<rect x="${x0 - 6}" y="${y0 - 6}" width="${Math.max(...x) - x0 + 12}" height="${Math.max(...y) - y0 + 12}" rx="3"/>`;
  }
  let grips = '';
  cuts.forEach((cut, index) => {
    const on = active === cut, points = on && outline(cut), seen = points && points.map(project);
    if (seen && !seen.includes(null)) svg += `<polygon points="${seen.map(p => p.join(',')).join(' ')}"/>`;
    grips += arrow('p' + index, cut.at, cut.n, on);
  });
  if (box) {
    const seen = cornersOf(box).map(project);
    for (const [a, b] of EDGES) if (seen[a] && seen[b]) svg += `<line class="box" x1="${seen[a][0]}" y1="${seen[a][1]}" x2="${seen[b][0]}" y2="${seen[b][1]}"/>`;
    for (let side = 0; side < 6; side++) { const s = sideOf(side); grips += arrow('s' + side, s.at, s.n, active && active.side === side); }
  }
  const ms = drawMeasures(), g = drawGizmo(), pl = drawPlacing(), cl = drawClash();
  $('lines').innerHTML = luxDots() + svg + cl.svg + ms.svg + drawBox() + grips + g.svg + pl.svg + drawPts();
  $('tags').replaceChildren(...ms.tags, ...cl.tags, ...g.tags, ...pl.tags);
}

// ============================================================ drawing

let stale = true, nearAt = null; // stale: what throws shadows has changed; nearAt: what the finer shadow map is round

/** The shadow maps hold still while the view moves. The finer one, round what is looked at, is made again when the view stands somewhere else. */
function sunlit(sharp) {
  const sun = light.uniforms.sun.value, draw = map => { gl.setRenderTarget(map.target); gl.render(scene, map.camera); };
  if (whole.isEmpty()) return;
  const middle = target(), radius = Math.max(1, reach * tangent * Math.max(1, width / height) * 1.5), big = whole.getSize(V()).length() / 2;
  const wants = radius < big * 0.6, moved = wants !== !!nearAt || wants && (nearAt.radius < radius * 0.8 || nearAt.radius > radius * 1.6 || nearAt.middle.distanceTo(middle) > nearAt.radius * 0.25);
  if (!stale && !(sharp && moved)) return;
  ghosts.visible = glass.visible = false;
  scene.overrideMaterial = shadeLook;
  if (stale) { light.far.fit(sun, whole); draw(light.far); }
  if (sharp && moved) nearAt = wants ? { middle, radius } : null;
  if (nearAt) { light.near.fit(sun, whole, nearAt.middle, nearAt.radius); draw(light.near); }
  light.uniforms.nearOn.value = !!nearAt;
  light.uniforms.dotOf.value.set(light.far.dot, light.near.dot);
  scene.overrideMaterial = null;
  gl.setRenderTarget(null);
  stale = false;
}

function render(sharp) {
  const c = camera(), others = shared.ghost.value > 0 && chosen.size + solo.size > 0;
  if (style === 'real' || style === 'lux') {
    lampsLit(stale);
    if (style === 'real' && set.shadows) sunlit(sharp);
    if (parallel) light.uniforms.eyeAt.value.set(...ahead().negate(), 0); else light.uniforms.eyeAt.value.set(...eye.position, 1);
  }
  ghosts.visible = others;
  glass.visible = style === 'real' || style === 'texture' || style === 'shade';
  if (style === 'real') {
    gl.render(scene, c);
    // Shadows on the ground, seen from over it.
    const level = set.shadows && !whole.isEmpty() && light.ground(whole);
    if (level !== false && (parallel ? ahead().y < 0 : eye.position.y > level)) { gl.autoClear = false; gl.render(light.groundScene, c); gl.autoClear = true; }
    // The light sources glow where they are.
    if (set.lamps && glowCount) { gl.autoClear = false; gl.render(light.glowScene, c); gl.autoClear = true; }
    drawLuxMarks(c);
    stale = false;
  }
  else if (style !== 'line') { gl.render(scene, c); if (style === 'lux') { stale = false; drawLuxMarks(c); } }
  else {
    // Hidden line with shadows: how much sun reaches each point is drawn first, and the white is shaded by it.
    const shady = set.lineShadows && !whole.isEmpty();
    if (shady) { sunlit(sharp); if (parallel) light.uniforms.eyeAt.value.set(...ahead().negate(), 0); else light.uniforms.eyeAt.value.set(...eye.position, 1); }
    solids.visible = false;
    gl.render(scene, c); // the see-through others, or only a clean sheet
    solids.visible = true;
    ghosts.visible = false;
    inked(c, sharp, false, shady);
  }
  // Edges over the Shaded, Textured and Realistic displays, when asked for.
  if (set.edges && (style === 'shade' || style === 'texture' || style === 'real')) { ghosts.visible = glass.visible = false; inked(c, sharp, true, false); }
  ghosts.visible = glass.visible = true;
}
/** The lines of hidden line, drawn over what is there: with the white (and the sun on it), or bare, the lines alone. */
function inked(c, sharp, bare, shady) {
  const size = gl.getDrawingBufferSize(new T.Vector2()), fine = sharp && size.x * size.y < 5e6 && set.edgeWidth <= 2 ? 2 : 1;
  if (drawn.width !== size.x * fine || drawn.height !== size.y * fine) drawn.setSize(size.x * fine, size.y * fine);
  const was = scene.overrideMaterial;
  if (bare) scene.overrideMaterial = looks.line;
  gl.setRenderTarget(drawn);
  gl.render(scene, c);
  if (shady) {
    if (sunTarget.width !== drawn.width || sunTarget.height !== drawn.height) sunTarget.setSize(drawn.width, drawn.height);
    scene.overrideMaterial = sunMask;
    light.uniforms.shadesOn.value = true; // its own Shadows tick, whatever Realistic's is
    gl.setRenderTarget(sunTarget);
    gl.render(scene, c);
    light.uniforms.shadesOn.value = set.shadows;
  }
  scene.overrideMaterial = was;
  gl.setRenderTarget(null);
  const u = ink.uniforms;
  u.fine.value = fine; u.parallel.value = parallel; u.dotSize.value = 2 * tangent * (parallel ? reach : 1) / size.y;
  u.width.value = Math.min(4, Math.max(1, set.edgeWidth)); u.bare.value = bare; u.sunOn.value = !!shady;
  gl.autoClear = false;
  gl.render(sheetScene, c);
  gl.autoClear = true;
}

let before = performance.now(), ran = false; // ran: the last frame was drawn too
/** Keeps the view running smoothly: fewer dots when frames take long one after another, and more again when there is time to spare. */
function pace(took) {
  slow = took > 28 ? slow + 1 : 0; quick = took < 18 ? quick + 1 : 0;
  if (slow >= 5 && ease > 0.5) { ease = Math.max(0.5, ease * 0.8); slow = 0; }
  else if (quick >= 90 && ease < 1) { ease = Math.min(1, ease * 1.15); quick = 0; }
}
function frame(now) {
  requestAnimationFrame(frame);
  const took = now - before, passed = Math.min(0.1, took / 1000);
  before = now;
  if (glide) {
    const t = Math.min(1, (performance.now() - glide.at) / 300), s = t * t * (3 - 2 * t);
    eye.position.lerpVectors(glide.p0, glide.p1, s);
    eye.quaternion.slerpQuaternions(glide.q0, glide.q1, s);
    reach = glide.r0 + (glide.r1 - glide.r0) * s;
    if (t >= 1) glide = null;
    dirty = true;
  }
  const on = (...names) => names.some(name => keys.has(name)) ? 1 : 0;
  const k = set.keys, forward = on(k.forward, 'arrowup') - on(k.back, 'arrowdown'), across = on(k.right, 'arrowright') - on(k.left, 'arrowleft'), rise = mode === 'walk' ? 0 : on(k.up) - on(k.down);
  if (forward || across || rise) {
    // The speed of the number keys, Shift three times it, Alt a third.
    const speed = SPEEDS[set.speed - 1] * (keys.has('shift') ? 3 : 1) * (keys.has('alt') ? 1 / 3 : 1) * passed;
    const front = ahead().setY(0);
    if (front.lengthSq() < 1e-6) front.set(0, 1, 0).applyQuaternion(eye.quaternion).setY(0);
    front.normalize();
    const side = V(1, 0, 0).applyQuaternion(eye.quaternion).setY(0).normalize();
    const step = V().addScaledVector(front, forward * speed).addScaledVector(side, across * speed);
    if (mode === 'walk') walkAlong(step); else eye.position.add(step).addScaledVector(up, rise * speed);
    dirty = true;
  }
  if (mode === 'walk' && total && gravity(passed)) dirty = true;
  const settling = !dirty && still && now - still > 150;
  if (!dirty && !settling) { ran = false; return; }
  if (dirty && ran && set.ease) pace(took);
  ran = dirty;
  const less = dirty && ease < 1;
  if (less !== easy || less && Math.abs(gl.getPixelRatio() - Math.min(devicePixelRatio, 2) * ease) > 1e-3) { easy = less; resize(); }
  still = dirty && (style === 'line' || style === 'real' || style === 'lux' || easy) ? now : 0;
  dirty = false;
  if (!total) { gl.clear(); $('lines').innerHTML = ''; $('tags').replaceChildren(); return; }
  sync();
  render(settling);
  extras.render(gl, camera());
  // Lux values are taken once and kept; only their colours and sizes follow the settings.
  if (luxBake || set.luxSpots && !luxPoints.length && settling && (style === 'real' || style === 'lux')) sampleLux();
  else if (luxAgain) buildLuxMarks();
  drawOver();
  // The page's up is down, so the second row and column change sign.
  const m = eye.matrixWorldInverse.elements;
  $('box').style.transform = `matrix3d(${[m[0], -m[1], m[2], 0, -m[4], m[5], -m[6], 0, m[8], -m[9], m[10], 0, 0, 0, 0, 1].map(v => v.toFixed(5)).join(',')})`;
}
canvas.addEventListener('webglcontextlost', e => { e.preventDefault(); $('wait').hidden = false; $('wait').classList.remove('slim'); $('waitText').textContent = 'The graphics card ran out of memory. Close the viewer, then open fewer models at once.'; $('waitBar').hidden = true; });

// Models dropped on the page: the page never learns where they are, the app does.
addEventListener('dragover', e => e.preventDefault());
addEventListener('drop', e => { e.preventDefault(); if (host && e.dataTransfer.files.length) host.postMessageWithAdditionalObjects({ type: 'drop' }, e.dataTransfer.files); });

function hear(message) {
  switch (message.type) {
    case 'theme': document.body.classList.toggle('light', message.light); document.body.classList.toggle('dark', !message.light); break;
    case 'load': { const { type, ...m } = message; m.again = models.has(m.key); if (m.again) drop(models.get(m.key)); queue.push(m); next(); break; }
    case 'remove': remove(message.key); break;
    case 'places': for (const one of message.places) { const m = models.get(one.key); if (m) { m.at = one.at; if (one.how !== undefined) m.how = one.how; place(m); } } whole = bounds(null); fillModels(); redraw(); go('home'); break;
    case 'at': if (loading && loading.key === message.key && loading.columns) putUp(loading, message.at, message.how); break;
    case 'drawings': { const m = models.get(message.key) || queue.find(one => one.key === message.key) || (loading && loading.key === message.key ? loading : null); if (m) { m.drawings = message.drawings; drawings.fill(); } break; }
    case 'ground': ground = message.height; showCuts(); break;
    case 'idle': idle = message; if (!loading) settle(); break;
    case 'camera': {
      // Revit's camera is taken when the live view opens. After that the view stays where it is, whatever changes (Auto Sync, an edit,
      // a coordination issue), unless following Revit's camera is on and Revit's camera itself moved.
      const same = camera_ && ['eye', 'ahead', 'up'].every(k => message[k].every((v, n) => Math.abs(v - camera_[k][n]) < 1e-3)) && !!message.parallel === !!camera_.parallel && Math.abs((message.half || 0) - (camera_.half || 0)) < 1e-3;
      const opening = !camera_;
      camera_ = message;
      if (opening && models.size) fitAll();
      else if (!opening && follow && !same) aim(message);
      break;
    }
    case 'liveOn': famsLive(true); $('sync').hidden = false; $('undoBar').hidden = false; liveOn = true; $('front').hidden = $('debugTop').hidden = false; showFront(); break;
    case 'liveOff': extras.clear(); famsLive(false); $('undoBar').hidden = true; liveOn = false; showFront(); $('sync').hidden = true; $('sectionBox').hidden = true; rbox = null; liveOn = false; liveShown = false; tool = null; camera_ = null; $('front').hidden = $('debugTop').hidden = true; editBar(); redraw(); break;
    case 'answer': heardAnswer(message); break;
    case 'family': settings({ family: message.path }); if (issueAfterBrowse) { issueAfterBrowse = false; issue(true); } break;
    case 'live': heardLive(message); break;
    case 'extras': extras.list(message.list || []); break;
  }
}

// ============================================================ Revit's camera (CoordScape)

// Off unless chosen (the ⌖ button beside the live model): the view never moves by itself.
let follow = false, camera_ = null;
try { follow = localStorage.getItem('followRevit') === '1'; } catch { /* the usual */ }
/** Looks the way Revit does: eye, ahead and up in the page's metres, and for a parallel view the half height of what is seen. */
function aim(c, jump) {
  const ahead_ = V(...c.ahead).normalize(), top = V(...c.up).normalize();
  if (ahead_.lengthSq() < 0.5) return;
  // The viewer keeps its own projection (perspective, unless chosen otherwise): a parallel Revit view is looked at from as far back as shows the same.
  let at = V(...c.eye), far = reach;
  if (c.parallel) {
    // Revit gives the middle of the screen: the eye goes back along the line of sight, as far as fits what is seen.
    far = c.half > 0 ? c.half / tangent : reach;
    at = at.addScaledVector(ahead_, -far);
  } else if (!whole.isEmpty()) far = Math.max(1, whole.getCenter(V()).sub(at).dot(ahead_));
  const turn = new T.Quaternion().setFromRotationMatrix(new T.Matrix4().lookAt(V(0, 0, 0), ahead_, top));
  if (jump) { glide = null; eye.position.copy(at); eye.quaternion.copy(turn); reach = far; redraw(); return; }
  glide ={ at: performance.now(), p0: eye.position.clone(), q0: eye.quaternion.clone(), r0: reach, p1: at, q1: turn, r1: far };
  redraw();
}
// ============================================================ the model tree folds away to the left

{
  const panel = $('panel');
  let open = '';
  const fold = (on, quick) => {
    if (quick) panel.style.transition = 'none';
    if (on) { open = panel.style.width; panel.style.width = '34px'; } else panel.style.width = open || '';
    panel.classList.add('folding');
    panel.classList.toggle('folded', on);
    setTimeout(() => panel.classList.remove('folding'), 300);
    if (quick) { void panel.offsetWidth; panel.style.transition = ''; }
    try { localStorage.setItem('folded', on ? '1' : '0'); } catch { /* not remembered */ }
  };
  $('fold').onclick = () => fold(true);
  $('unfold').onclick = () => fold(false);
  // Folded away every time it opens, whatever it was left as: the view has the room.
  fold(true, true);
}

// ============================================================ Auto Sync and Revit's section box (CoordScape)

let auto = false, rbox = null, rboxShown = true, rboxOn = false, rboxSent = false, liveUpdate = 0;
try { rboxShown = localStorage.getItem('sectionBox') !== '0'; } catch { /* shown */ }
const rboxAt = (b, n) => V(...b.o).addScaledVector(V(...b.axes[0]), n[0]).addScaledVector(V(...b.axes[1]), n[1]).addScaledVector(V(...b.axes[2]), n[2]);
/** The box as it is pulled now: Revit's, with what has been pulled since. */
function rboxNow() {
  const d = rbox.pulled, low = rbox.low.map((v, i) => v + d[i]), high = rbox.high.map((v, i) => v + d[i + 3]);
  return { low, high };
}
/** Side 0-5: min X, Y, Z, then max X, Y, Z, along the box's own axes. Its middle, and the way out of the box. */
function rboxSide(side) {
  const { low, high } = rboxNow(), axis = side % 3, top = side > 2, mid = low.map((v, i) => (v + high[i]) / 2);
  mid[axis] = top ? high[axis] : low[axis];
  const n = V(...rbox.axes[axis]).normalize().multiplyScalar(top ? 1 : -1);
  return { at: rboxAt(rbox, mid), n, axis, top };
}
function heardLive(m) {
  auto = !!m.auto;
  if (m.axes) liveAxes = m.axes;
  if (m.zero) liveZero = m.zero;
  extras.place(liveAxes, liveZero);
  $('sync').classList.toggle('on', auto); $('sync').classList.remove('wait');
  $('sync').lastElementChild.textContent = auto ? 'ON' : 'OFF';
  $('sync').title = auto ? 'Auto Sync is on: every change in Revit comes here by itself. Click to stop it.' : 'Auto Sync: every change in Revit comes here by itself, as soon as Revit is idle: the model, the view and its camera';
  // A new box from Revit takes the place of the one being pulled; the same update told again leaves it.
  if (m.update !== liveUpdate || !m.box) { rboxSent = false; if (rbox) rbox.pulled = [0, 0, 0, 0, 0, 0]; }
  liveUpdate = m.update;
  if (m.box) { const pulled = rbox && !rboxSent ? rbox.pulled : [0, 0, 0, 0, 0, 0]; rbox = { ...m.box, pulled }; } else { rbox = null; rboxOn = false; }
  $('sectionBox').hidden = !rbox;
  $('sectionBox').classList.toggle('on', !!rbox && rboxShown);
  redraw();
}
$('sync').onclick = () => { $('sync').classList.add('wait'); $('sync').lastElementChild.textContent = auto ? 'STOPPING' : 'STARTING'; tell({ type: 'auto', on: !auto }); };
$('sectionBox').onclick = () => {
  rboxShown = !rboxShown; if (!rboxShown) rboxOn = false;
  $('sectionBox').classList.toggle('on', rboxShown);
  try { localStorage.setItem('sectionBox', rboxShown ? '1' : '0'); } catch { /* not remembered */ }
  if (rboxShown && rboxOn === false) hint('Click the section box outline to pull its faces. Revit takes the new box when you let go.');
  redraw();
};
/** An arrow out of a face with a ring round it in the face, coloured by the box's axis. */
function ring(id, s, on) {
  const far = parallel ? reach : s.at.clone().sub(eye.position).dot(ahead()), size = far * tangent * 0.075;
  if (far <= 0) return '';
  const u = V(...rbox.axes[(s.axis + 1) % 3]).normalize(), w = V(...rbox.axes[(s.axis + 2) % 3]).normalize(), dots = [];
  for (let k = 0; k < 28; k++) { const a = k / 28 * Math.PI * 2, p = project(s.at.clone().addScaledVector(u, Math.cos(a) * size).addScaledVector(w, Math.sin(a) * size)); if (!p) return ''; dots.push(p.join(',')); }
  const tip = s.at.clone().addScaledVector(s.n, size * 2.4), a = project(s.at), b = project(tip);
  if (!a || !b) return '';
  const dx = b[0] - a[0], dy = b[1] - a[1], long = Math.max(1, Math.hypot(dx, dy)), x = dx / long, y = dy / long;
  // A bold shaft out of the face's disc, ending in a circle that holds the arrow; a dot marks the face's middle.
  const R = 15, cx = b[0] + x * R * 0.6, cy = b[1] + y * R * 0.6, tx = cx + x * 8, ty = cy + y * 8, bx = cx - x * 6, by = cy - y * 6;
  const head = long > 10 ? `<line class="shaft" x1="${a[0]}" y1="${a[1]}" x2="${cx - x * R}" y2="${cy - y * R}"/><circle class="bubble" cx="${cx}" cy="${cy}" r="${R}"/><path class="head" d="M${tx} ${ty}L${bx - y * 8} ${by + x * 8}L${bx + y * 8} ${by - x * 8}Z"/>` : '';
  return `<g class="grip ring ${'xyz'[s.axis]}${on ? ' on' : ''}" data-grip="${id}"><polygon class="area" points="${dots.join(' ')}"/><line class="area" x1="${a[0]}" y1="${a[1]}" x2="${cx}" y2="${cy}"/><circle class="area" cx="${cx}" cy="${cy}" r="${R + 6}"/><polygon class="disc" points="${dots.join(' ')}"/>${head}<circle class="hub" cx="${a[0]}" cy="${a[1]}" r="7"/></g>`;
}
/** What is drawn of Revit's section box over the model. */
function drawBox() {
  if (!rbox || !rboxShown) return '';
  const { low, high } = rboxNow(), seen = Array.from({ length: 8 }, (_, n) => project(rboxAt(rbox, [n & 1 ? high[0] : low[0], n & 2 ? high[1] : low[1], n & 4 ? high[2] : low[2]])));
  let svg = '';
  const look = 'rbox' + (rboxOn ? ' on' : '') + (rboxSent ? ' sent' : '');
  for (const [a, b] of EDGES) if (seen[a] && seen[b]) svg += `<line class="${look}" x1="${seen[a][0]}" y1="${seen[a][1]}" x2="${seen[b][0]}" y2="${seen[b][1]}"/><line class="rboxHit" data-rbox="1" x1="${seen[a][0]}" y1="${seen[a][1]}" x2="${seen[b][0]}" y2="${seen[b][1]}"/>`;
  if (rboxOn && !rboxSent) for (let side = 0; side < 6; side++) svg += ring('r' + side, rboxSide(side), grip && grip.one.rbox === side);
  return svg;
}
/** Takes hold of a face of Revit's box. */
function holdBox(side, e) {
  const s = rboxSide(side), step = reach * 0.02, a = project(s.at), b = project(s.at.clone().addScaledVector(s.n, step));
  if (!a || !b) return;
  const edge = canvas.getBoundingClientRect(), far = parallel ? reach : s.at.clone().sub(eye.position).dot(ahead()), metre = height / (2 * far * tangent);
  let way = [(b[0] - a[0]) / step, (b[1] - a[1]) / step];
  if (Math.hypot(...way) < metre * 0.2) way = [0, -metre];
  grip = { one: { rbox: side }, way, x: e.clientX - edge.left, y: e.clientY - edge.top };
  canvas.setPointerCapture(e.pointerId);
  redraw();
}
/** A face pulled out of the box by so many metres; never through the face across from it. */
function pullBox(side, by) {
  const axis = side % 3, top = side > 2, { low, high } = rboxNow(), least = 0.05;
  // by is out of the box: the max face goes up its axis, the min face down it.
  const d = Math.max(by, low[axis] + least - high[axis]);
  rbox.pulled[side] += top ? d : -d;
  redraw();
}
/** Let go: Revit is given the new box, and sends the view again. */
function letGoBox() {
  if (!rbox || rbox.pulled.every(v => Math.abs(v) < 1e-4)) return;
  rboxSent = true;
  tell({ type: 'sectionbox', by: rbox.pulled });
  hint('The new section box has gone to Revit. The view comes again with it.');
}
// ============================================================ walking: held to the floor, stopped by walls (CoordScape 1.2)

// What holds you up, and what stops you, by Revit category: doors let you through (as in BIMx and Enscape's walk mode).
const FLOOR = /^(floors|roofs|stairs|runs|landings|ramps|structural foundations|toposolid|topography|ceilings|slab edges)$/i;
const WALL = /^(walls|curtain panels|curtain wall mullions|curtain systems|columns|structural columns|windows|railings|top rails|stairs|runs)$/i;
const ray = new T.PerspectiveCamera(1, 1, 0.01, 1000);
/** The first thing of the wanted categories along a line from a point, within so far: {place, index, distance}, or null. Others are looked through. */
function probe(from, way, far, wanted, through) {
  if (!total) return null;
  const dir = way.clone().normalize(), out = new Float32Array(4);
  let start = from.clone();
  ghosts.visible = glass.visible = false;
  try {
    for (let n = 0; n < (through ? 12 : 5); n++) {
      const gone = start.distanceTo(from);
      if (gone >= far) return null;
      ray.position.copy(start);
      ray.up.set(...(Math.abs(dir.y) > 0.99 ? [0, 0, 1] : [0, 1, 0]));
      ray.lookAt(start.clone().add(dir));
      ray.near = 0.005; ray.far = far - gone + 0.01;
      ray.updateProjectionMatrix(); ray.updateMatrixWorld();
      scene.overrideMaterial = pickLook; gl.setRenderTarget(spot); gl.render(scene, ray); gl.readRenderTargetPixels(spot, 0, 0, 1, 1, out);
      if (out[3] <= 0) return null;
      const place = V(out[0], out[1], out[2]), index = Math.round(out[3]) - 1, distance = place.distanceTo(from);
      if (distance > far) return null;
      if (home[index] && wanted.test(cell(index, CATEGORY)) && !(through && through.has(index))) return { place, index, distance };
      start = place.addScaledVector(dir, 0.02);
    }
    return null;
  } finally {
    gl.setRenderTarget(null); scene.overrideMaterial = null; ghosts.visible = glass.visible = true;
  }
}
let falling = 0, walked = false, floorWait = 0;
/** A step while walking: taken if no wall is in the way at the knee or the head; else along the wall, if that is free. */
function walkAlong(step) {
  const free = d => {
    if (d.lengthSq() < 1e-10) return false;
    for (const below of [set.eyeHeight - 0.45, 0.15]) { const from = eye.position.clone(); from.y -= below; if (probe(from, d, d.length() + 0.3, WALL)) return false; }
    return true;
  };
  if (step.lengthSq() > 1e-10) lastStep = step.clone().setY(0).normalize();
  if (free(step)) eye.position.add(step);
  else { const x = V(step.x, 0, 0), z = V(0, 0, step.z); if (free(x)) eye.position.add(x); else if (free(z)) eye.position.add(z); }
  walked = true;
}
/**
 * Walking: the eye falls to the floor below and stays the eye height above it. Stairs and steps (up to 60 cm) are taken smoothly: the floor
 * just ahead is looked at too, so the climb starts before the step, and the eye eases to its height rather than jumping. True when it moved.
 */
var lastStep = null, floorWant = null;
function gravity(passed) {
  floorWait -= passed;
  const easing = floorWant !== null && Math.abs(floorWant - eye.position.y) > 0.002;
  if (!walked && !falling && !easing && floorWait > 0) return false;
  if (walked || falling || floorWait <= 0) {
    walked = false; floorWait = 0.1;
    const hit = probe(eye.position, V(0, -1, 0), 500, FLOOR);
    if (!hit) { falling = 0; floorWant = null; return false; }
    let floor = hit.place.y;
    // The floor a stride ahead: on a stair going up, the climb begins on the way to the step and runs on evenly.
    if (lastStep) {
      const ahead_ = eye.position.clone().addScaledVector(lastStep, 0.45);
      const next = probe(ahead_, V(0, -1, 0), set.eyeHeight + 0.7, FLOOR);
      if (next && next.place.y > floor + 0.01 && next.place.y - floor < 0.6) floor = (floor + next.place.y) / 2;
    }
    floorWant = floor + set.eyeHeight;
  }
  if (floorWant === null) return false;
  const want = floorWant, y = eye.position.y;
  // A drop of more than a step: falling, as gravity has it. A step down or up: eased.
  if (y > want + 0.6) { falling = Math.min(40, falling + 9.81 * passed); eye.position.y = Math.max(want, y - Math.max(falling, 1) * passed); return true; }
  falling = 0;
  if (Math.abs(y - want) <= 0.002) { eye.position.y = want; return false; }
  if (y < want - 0.6) return false; // a wall or a higher floor, not a step
  eye.position.y = y + (want - y) * Math.min(1, passed * 9);
  return true;
}

// ============================================================ changing the model in Revit from here (CoordScape 1.2)

let liveOn = false, liveShown = false, liveAxes = null, asked = 0, can = '', canFor = 0, tool = null, pts = null, pending = null, waiting = 0;
const selIds = new Set(); // what was selected of the live model, by element id: selected again when Revit sends the parts again
const edit = { offset: [0, 0, 0], axis: -1, angle: 0 };
const isLive = i => !!(home[i] && home[i].group);
const isLinked = i => /\(linked\)$/.test(cell(i, NAME) || '');
const idOf = i => isLinked(i) ? 'l' + cell(i, ID) : cell(i, ID);
const pageLog = [];
function note(text) { pageLog.push(new Date().toTimeString().slice(0, 8) + ' ' + text); if (pageLog.length > 200) pageLog.shift(); }
function askRevit(verb, more) {
  const message = { type: 'edit', verb, number: ++asked, ...more };
  note('asked ' + verb + ' ' + asked + ' ' + JSON.stringify(more).slice(0, 300));
  tell(message);
  return asked;
}
/** Host elements selected, for Revit: none when one of them is linked. */
/** Revit's Undo or Redo (CoordScape 1.10), from the buttons at the top right or Ctrl + Z and Ctrl + Y: what it puts back comes here. */
let undoAt = 0;
function undoRedo(verb) {
  if (!liveOn) { hint('Undo and redo are for the live model from Revit.'); return; }
  undoAt = performance.now();
  // Revit comes to the front for a moment to do it; this comes back when Revit is idle again.
  frontPaused = true;
  askRevit(verb, { ids: [] });
  hint(verb === 'undo' ? 'Undoing the last change in Revit...' : 'Redoing in Revit...');
}
$('undoButton').onclick = () => undoRedo('undo');
$('redoButton').onclick = () => undoRedo('redo');
function hostIds() { const ids = new Set(); for (const i of sel) { if (!isLive(i) || isLinked(i)) return null; ids.add(cell(i, ID)); } return [...ids]; }

/** What is selected changed: the edit bar follows, and Revit is asked what the elements allow. */
function selected() {
  const live = [...sel].filter(isLive);
  if (live.length || !sel.size) { selIds.clear(); for (const i of live) selIds.add(idOf(i)); }
  if (!pending) { edit.offset = [0, 0, 0]; edit.angle = 0; }
  if (tool && tool !== 'split') setTool(null);
  ribbonShut = false;
  can = ''; canFor = 0; insertAt = null;
  const ids = hostIds();
  if (liveOn && ids && ids.length) canFor = askRevit('can', { ids });
  editBar();
}
/** The live model's parts came again: what was selected is selected again, by element id. */
function reselect() {
  if (!selIds.size) return;
  sel.clear();
  let last = -1;
  each(i => { if (isLive(i) && selIds.has(idOf(i))) { sel.add(i); last = i; } });
  picked = last;
  // Revit has made the change and sent it: what was drawn of it goes, and the gizmo is round where the elements are now.
  if (pending && !waiting) donePending(); else if (pending) partsCame = true;
  // Asked once the parts have stopped coming (a view loads in dozens of parts, and each used to ask Revit again).
  clearTimeout(canSoon);
  canSoon = setTimeout(() => { if (liveOn && !canFor) { const ids = hostIds(); if (ids && ids.length) canFor = askRevit('can', { ids }); } }, 500);
  paint(); editBar(); redraw();
}
let partsCame = false, pendingEnd = 0, canSoon = 0;
/** What was drawn of a change ends: the gizmo is round the elements where they are now, from nought. */
function donePending() { clearTimeout(pendingEnd); pending = null; partsCame = false; edit.offset = [0, 0, 0]; edit.angle = 0; setTimeout(ptsNext); }
function editBar() {
  const show = liveOn && sel.size > 0 && [...sel].some(isLive);
  $('edit').hidden = !show;
  const ribbonOn = show && !ribbonShut;
  $('ribbon').hidden = !ribbonOn; document.body.classList.toggle('ribbon', ribbonOn);
  if (!show) return;
  const n = sel.size, ids = hostIds(), has = can.split(',');
  const rotate = has.find(one => one.startsWith('rotate:'));
  $('editWhat').textContent = n === 1 ? (cell(picked, CATEGORY) + ': ' + (cell(picked, NAME) || cell(picked, ID))) : n + ' elements selected';
  $('editMove').disabled = !has.includes('move'); $('editCopy').disabled = !has.includes('copy');
  $('editRotate').disabled = !rotate; $('editSplit').disabled = !has.includes('split');
  $('editRejoin').disabled = !has.includes('rejoin') || !!waiting;
  for (const b of document.querySelectorAll('#ribbonTools button')) b.disabled = !ids || !ids.length || !!waiting;
  $('editShow').disabled = !ids || !ids.length;
  $('editIssue').disabled = false;
  for (const [id, name] of [['editMove', 'move'], ['editCopy', 'copy'], ['editRotate', 'rotate'], ['editSplit', 'split']]) $(id).classList.toggle('on', tool === name);
  const why = $('editWhy');
  if (waiting) { why.textContent = 'Revit is doing it...'; why.classList.remove('alert'); }
  else if (!ids) { why.textContent = 'Linked elements are changed in their own model. Coordination issue still works.'; why.classList.remove('alert'); }
  else if (canFor) { why.textContent = 'Asking Revit what these allow...'; why.classList.remove('alert'); }
  else if (!why.dataset.kept) { why.textContent = can ? (tool ? toolHelp() : 'Ctrl + click selects more.') : 'Revit allows no changes to these from here.'; why.classList.remove('alert'); }
  $('editType').hidden = !(tool === 'move' || tool === 'copy' || tool === 'rotate');
  if (!$('editType').hidden) {
    const r = tool === 'rotate', axes = r ? (rotate || 'rotate:').slice(7) : 'xyz';
    $('editLabel').textContent = r ? '° about X Y Z' : 'mm X Y Z';
    [$('editA'), $('editB'), $('editC')].forEach((input, k) => { input.disabled = !axes.includes('xyz'[k]); if (document.activeElement !== input) input.value = r ? (edit.axis === k ? Math.round(edit.angle * 1800 / Math.PI) / 10 : 0) : Math.round(edit.offset[k] * 1000); });
  }
}
function toolHelp() {
  return { move: 'Move (MV): click the point to move from, then where it goes; Shift keeps it straight along X or Y at the same height. Or drag an arrow.',
    copy: 'Copy (CC): click the point to copy from, then each click makes a copy there, until Esc. Shift keeps it straight along X or Y at the same height.',
    rotate: 'Rotate (RO): turns about Z through the middle. Click to start the angle, click again to end it, or type the degrees and Enter. Shift: 15° steps.', split: 'Click the selected element where it is to be split (' + set.gap + ' mm gap, in Settings).' }[tool] || '';
}
function setTool(to) {
  tool = to;
  pts = to === 'move' || to === 'copy' || to === 'rotate' ? { kind: to, base: null, to: null, num: '', queue: [], made: 0 } : null;
  if (pts) setTimeout(() => hint(toolHelp(), true));
  if (!pending) { edit.offset = [0, 0, 0]; edit.angle = 0; edit.axis = -1; }
  delete $('editWhy').dataset.kept;
  if (to === 'split') hint(toolHelp(), true); else hint('');
  editBar(); redraw();
}
for (const [id, name] of [['editMove', 'move'], ['editCopy', 'copy'], ['editRotate', 'rotate'], ['editSplit', 'split']]) $(id).onclick = () => { setTool(tool === name ? null : name); canvas.focus(); };
$('editApply').onclick = () => {
  const v = [$('editA'), $('editB'), $('editC')].map(input => +input.value || 0);
  if (pending) return;
  if (tool === 'rotate') { const k = v.findIndex((a, n) => a && !$(['editA', 'editB', 'editC'][n]).disabled); if (k >= 0) { edit.axis = k; edit.angle = v[k] * Math.PI / 180; send('rotate', { numbers: [k, edit.angle] }); } }
  else if ((tool === 'move' || tool === 'copy') && v.some(mm => Math.abs(mm) > 1e-3)) { edit.offset = v.map(mm => mm / 1000); send(tool, { numbers: [...edit.offset] }); }
};
for (const input of [$('editA'), $('editB'), $('editC')]) {
  input.oninput = () => {
    if (pending) return;
    const v = [$('editA'), $('editB'), $('editC')].map(one => +one.value || 0);
    if (tool === 'rotate') { const k = v.findIndex((a, n) => a && !$(['editA', 'editB', 'editC'][n]).disabled); edit.axis = k; edit.angle = k >= 0 ? v[k] * Math.PI / 180 : 0; }
    else if (tool === 'move' || tool === 'copy') edit.offset = v.map(mm => mm / 1000);
    redraw();
  };
  input.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); $('editApply').click(); } else if (e.key === 'Escape') { input.blur(); setTool(null); } });
}
/** A change goes to Revit: what the viewer shows of it stays until Revit sends the changed parts. */
function send(verb, more) {
  const ids = hostIds();
  if (!ids || !ids.length) return;
  waiting = askRevit(verb, { ids, ...more });
  pending = verb; partsCame = false; clearTimeout(pendingEnd);
  delete $('editWhy').dataset.kept;
  editBar(); redraw();
}
/** A click with Split on: the place clicked on the selected element goes to Revit. */
function clickTool(was) {
  if (tool !== 'split' || !was.hit) return false;
  if (!sel.has(was.hit.index)) { hint('Click the selected element where it is to be split. Esc stops.', true); return true; }
  send('split', { point: was.hit.place.toArray(), numbers: [set.gap] });
  setTool(null);
  return true;
}

// The gizmo: arrows and rings round the middle of what is selected, along Revit's X, Y and Z (red, green, blue).
function selBox() { return bounds([...sel]); }
function gizmoMiddle() { const b = selBox(); return b.isEmpty() ? null : b.getCenter(V()); }
/** Where the arrows are: a family's insertion point (as Revit has it), when moving or copying; else the middle of what is selected. */
function gizmoHub() { return (tool === 'move' || tool === 'copy') && insertAt && !pending ? insertAt.clone() : gizmoMiddle(); }
const axisV = k => V(...liveAxes[k]).normalize();
function shiftNow() { const s = V(); if (liveAxes) for (let k = 0; k < 3; k++) s.addScaledVector(axisV(k), edit.offset[k]); return s; }
function drawGizmo() {
  if (!tool || tool === 'split' || !liveAxes || !sel.size || !liveOn) return { svg: '', tags: [] };
  const middle = gizmoMiddle(), hub = gizmoHub();
  if (!middle) return { svg: '', tags: [] };
  const c = hub.clone().add(shiftNow()), far = parallel ? reach : Math.max(0.5, c.clone().sub(eye.position).dot(ahead()));
  const size = far * tangent * 0.22, cs = project(c);
  if (!cs) return { svg: '', tags: [] };
  let svg = '';
  // Where it will be: the boxes of what is selected, moved or turned.
  const turn = tool === 'rotate' && edit.axis >= 0 ? new T.Quaternion().setFromAxisAngle(axisV(edit.axis), edit.angle) : null;
  const some = [...sel].slice(0, 40), boxesOf = some.length < sel.size ? [selBox()] : some.map(i => new T.Box3(V().fromArray(boxes, i * 6), V().fromArray(boxes, i * 6 + 3)));
  const moved = shiftNow(), changed = turn || moved.lengthSq() > 1e-10;
  if (changed || pending) for (const b of boxesOf) {
    const seen = cornersOf(b).map(p => { const q = p.clone(); if (turn) q.sub(middle).applyQuaternion(turn).add(middle); return project(q.add(moved)); });
    for (const [a, z] of EDGES) if (seen[a] && seen[z]) svg += `<line class="ghostbox" x1="${seen[a][0]}" y1="${seen[a][1]}" x2="${seen[z][0]}" y2="${seen[z][1]}"/>`;
  }
  if (pending) return { svg, tags: [] };
  const has = can.split(','), rotate = (has.find(one => one.startsWith('rotate:')) || 'rotate:').slice(7);
  for (let k = 0; k < 3; k++) {
    const a = axisV(k), cls = 'gizmo ' + 'xyz'[k] + (grip && grip.one.gizmo === k ? ' on' : '');
    if (tool === 'rotate') {
      if (!rotate.includes('xyz'[k])) continue;
      const u = axisV((k + 1) % 3), w = axisV((k + 2) % 3), dots = [];
      for (let n = 0; n <= 48; n++) { const t = n / 48 * Math.PI * 2, p = project(c.clone().addScaledVector(u, Math.cos(t) * size * 0.9).addScaledVector(w, Math.sin(t) * size * 0.9)); if (p) dots.push(p.join(',')); }
      if (dots.length > 10) svg += `<g class="${cls}" data-gizmo="${k}"><polyline class="area" points="${dots.join(' ')}"/><polyline class="knob" points="${dots.join(' ')}"/></g>`;
    } else {
      const tip = project(c.clone().addScaledVector(a, size));
      if (!tip) continue;
      const dx = tip[0] - cs[0], dy = tip[1] - cs[1], long = Math.max(1, Math.hypot(dx, dy)), x = dx / long, y = dy / long;
      svg += `<g class="${cls}" data-gizmo="${k}"><line class="area" x1="${cs[0]}" y1="${cs[1]}" x2="${tip[0]}" y2="${tip[1]}"/><line class="knob" x1="${cs[0] + x * 8}" y1="${cs[1] + y * 8}" x2="${tip[0] - x * 10}" y2="${tip[1] - y * 10}"/>` +
             `<path class="tip" d="M${tip[0] + x * 4} ${tip[1] + y * 4}L${tip[0] - x * 13 - y * 7} ${tip[1] - y * 13 + x * 7}L${tip[0] - x * 13 + y * 7} ${tip[1] - y * 13 - x * 7}Z"/></g>`;
    }
  }
  svg += `<circle class="hub" cx="${cs[0]}" cy="${cs[1]}" r="5"/>`;
  const tags = [];
  if (changed) {
    const text = (tool === 'rotate' ? 'XYZ'[edit.axis] + ' ' + (edit.angle * 180 / Math.PI).toFixed(1) + '°' : ['X', 'Y', 'Z'].map((n, k) => edit.offset[k] ? n + ' ' + Math.round(edit.offset[k] * 1000) + ' mm' : '').filter(Boolean).join('  ')) + (grip && grip.snapped ? '   on ' + grip.snapped : '');
    const tag = make('div', 'edit', text); tag.style.left = cs[0] + 'px'; tag.style.top = (cs[1] - 18) + 'px'; tags.push(tag);
  }
  return { svg, tags };
}
function holdGizmo(k, e) {
  if (pending) return;
  const middle = gizmoHub();
  if (!middle) return;
  const c = middle.clone().add(shiftNow()), edge = canvas.getBoundingClientRect(), x = e.clientX - edge.left, y = e.clientY - edge.top, cs = project(c);
  if (!cs) return;
  if (tool === 'rotate') {
    // Turning seen from the side the axis points to is the right way round; from behind, the other way.
    const toEye = parallel ? ahead().negate() : eye.position.clone().sub(c);
    grip = { one: { gizmo: k }, turn: true, cs, from: Math.atan2(y - cs[1], x - cs[0]), sign: axisV(k).dot(toEye) >= 0 ? -1 : 1, start: edit.axis === k ? edit.angle : 0 };
    if (edit.axis !== k) edit.angle = 0;
    edit.axis = k;
  } else {
    const step = reach * 0.02, b = project(c.clone().addScaledVector(axisV(k), step));
    if (!b) return;
    let way = [(b[0] - cs[0]) / step, (b[1] - cs[1]) / step];
    if (Math.hypot(...way) < 1) way = [0, -height / (2 * reach * tangent)];
    const t0 = alongAxis(c, axisV(k), x, y);
    grip = { one: { gizmo: k }, way, x, y, base: c, t0, start: edit.offset[k], snaps: contacts(k), snapped: '' };
  }
  canvas.setPointerCapture(e.pointerId);
  redraw();
}
function slideGizmo(x, y, shiftKey) {
  const k = grip.one.gizmo;
  if (grip.turn) {
    let d = Math.atan2(y - grip.cs[1], x - grip.cs[0]) - grip.from;
    d = Math.atan2(Math.sin(d), Math.cos(d));
    const stepAngle = (shiftKey ? 15 : 1) * Math.PI / 180;
    edit.angle = Math.round((grip.start + grip.sign * d) / stepAngle) * stepAngle;
  } else {
    // Where the mouse ray passes nearest the arrow's line: the elements stay under the cursor, near or far. Seen end on, by the screen.
    const t = grip.t0 === null ? null : alongAxis(grip.base, axisV(k), x, y);
    if (t !== null) grip.raw = grip.start + T.MathUtils.clamp(t - grip.t0, -500, 500);
    else {
      const { way } = grip, by = ((x - grip.x) * way[0] + (y - grip.y) * way[1]) / (way[0] ** 2 + way[1] ** 2);
      grip.raw = (grip.raw === undefined ? edit.offset[k] : grip.raw) + by;
    }
    grip.x = x; grip.y = y;
    const stepLength = shiftKey ? 0.05 : 0.001;
    edit.offset[k] = Math.round(grip.raw / stepLength) * stepLength;
    // Near the first surface it comes up against, going this way: it stops on it (a cabinet's base on the floor, its back on the wall).
    grip.snapped = '';
    const moved = edit.offset[k] - grip.start, s = moved >= 0 ? 1 : -1, near = grip.snaps && grip.snaps[s];
    if (near && Math.abs(Math.abs(moved) - near.d) < Math.max(0.015, 16 * pixelAt(grip.base))) { edit.offset[k] = grip.start + s * near.d; grip.snapped = near.what.toLowerCase(); }
  }
  editBar(); redraw();
}
/**
 * How far what is selected can go along Revit's axis k, each way, before it meets something: looked for from the middle and near the corners
 * of its side facing that way, through what is selected itself. {1: {d, what}, -1: ...}, null for a way with nothing within 60 m.
 */
function contacts(k) {
  const b = selBox();
  if (b.isEmpty()) return null;
  b.translate(shiftNow());
  const a = axisV(k), u = axisV((k + 1) % 3), w = axisV((k + 2) % 3), c = b.getCenter(V()), h = b.getSize(V()).multiplyScalar(0.5);
  const reachOf = v => Math.abs(h.x * v.x) + Math.abs(h.y * v.y) + Math.abs(h.z * v.z);
  const ea = reachOf(a), eu = reachOf(u) * 0.8, ew = reachOf(w) * 0.8, out = {};
  for (const s of [1, -1]) {
    const dir = a.clone().multiplyScalar(s);
    let best = null;
    for (const [fu, fw] of [[0, 0], [1, 1], [1, -1], [-1, 1], [-1, -1]]) {
      const from = c.clone().addScaledVector(dir, ea - 0.005).addScaledVector(u, fu * eu).addScaledVector(w, fw * ew);
      const hit = probe(from, dir, 60, /./, sel);
      if (hit && (!best || hit.distance < best.d)) best = { d: Math.max(0, hit.distance - 0.005), what: cell(hit.index, CATEGORY) };
    }
    out[s] = best;
  }
  return out;
}
/** Space: what is selected turns 90° about Z in Revit, each about its own middle. */
function turnSelected() {
  if (pending || waiting) { hint('Revit is still doing the last change.'); return; }
  const rotate = can.split(',').find(one => one.startsWith('rotate:'));
  if (!rotate || !rotate.includes('z')) { hint(canFor ? 'Asking Revit what these allow: press Space again in a moment.' : 'Revit does not allow these to turn about Z from here' + (editWhy.textContent ? ': ' + editWhy.textContent : '.')); return; }
  edit.axis = 2; edit.angle = Math.PI / 2;
  send('rotate', { numbers: [2, Math.PI / 2, 1] });
  hint('Turning ' + (sel.size === 1 ? 'it' : 'each') + ' 90° about its middle...');
}
/** How far along a line (from a point, one way) the mouse ray at x, y passes nearest it; null when the line runs along the ray. */
function alongAxis(from, way, x, y) {
  const ray = new T.Raycaster();
  ray.setFromCamera(new T.Vector2(x / width * 2 - 1, 1 - y / height * 2), camera());
  const o = ray.ray.origin, d = ray.ray.direction, w = from.clone().sub(o);
  const b = way.dot(d), denom = 1 - b * b;
  if (denom < 0.02) return null; // within about 8 degrees of end on
  return (b * w.dot(d) - w.dot(way)) / denom;
}
/** Esc while dragging an arrow or a ring: it goes back to where it was, and nothing goes to Revit. */
function dropGizmo() {
  if (!grip || grip.one.gizmo === undefined) return false;
  if (grip.turn) edit.angle = grip.start; else edit.offset[grip.one.gizmo] = grip.start;
  grip = null; editBar(); redraw();
  return true;
}
/** Let go of the gizmo: the move, copy or turn goes to Revit. */
function letGoGizmo() {
  if (tool === 'rotate') { if (Math.abs(edit.angle) > 1e-6) send('rotate', { numbers: [edit.axis, edit.angle] }); }
  else if (edit.offset.some(v => Math.abs(v) > 1e-6)) send(tool, { numbers: [...edit.offset] });
}

// Move, copy and rotate by points, as in Revit (MV, CC, RO, or the buttons). Move and copy: a click for the point it goes from, then
// one for where it goes (Shift: straight along Revit's X or Y, at the same height); copy goes on making copies from the same point until
// Esc. Rotate: about Z through the middle of what is selected; a click starts the angle and a second click ends it. A number typed then
// Enter does it too: millimetres the way the pointer is, or degrees (anticlockwise seen from above, as in Revit). (pts is declared with tool.)
/** Where the mouse ray at x, y meets the level plane at height h. */
function planeAt(x, y, h) {
  const ray = new T.Raycaster();
  ray.setFromCamera(new T.Vector2(x / width * 2 - 1, 1 - y / height * 2), camera());
  const o = ray.ray.origin, d = ray.ray.direction;
  if (Math.abs(d.y) < 1e-4) return null;
  const t = (h - o.y) / d.y;
  return t > 0 ? o.clone().addScaledVector(d, t) : null;
}
/** The point under the pointer: on what is there, else (or flat) on the level through the first point, or through the selection's middle. */
function ptAt(x, y, flat) {
  if (!flat) { const hit = under(x, y, true); if (hit) return hit.place.clone(); }
  const m = gizmoMiddle();
  return planeAt(x, y, pts.base ? pts.base.y : m ? m.y : ground);
}
/** The angle of a point about the selection's middle, in Revit's plan (X towards Y). */
function angOf(p) { const d = p.clone().sub(gizmoMiddle()); return Math.atan2(d.dot(axisV(1)), d.dot(axisV(0))); }
function startPoints(kind) {
  const ids = hostIds();
  if (!liveOn || !sel.size || !ids || !ids.length) { hint('Select elements of the live model first, then ' + { move: 'MV', copy: 'CC', rotate: 'RO' }[kind] + '.'); return; }
  const has = can.split(','), ok = kind === 'rotate' ? (has.find(one => one.startsWith('rotate:')) || '').includes('z') : has.includes(kind);
  if (!ok) { hint(canFor ? 'Asking Revit what these allow: try again in a moment.' : 'Revit does not allow these to ' + kind + ' from here.'); return; }
  if (mode !== 'orbit' && mode !== 'pan') setMode('orbit');
  setTool(kind);
}
function ptsAim(x, y, shiftKey) {
  if (!pts || pending && pts.kind !== 'copy') return;
  pts.mouse = { x, y }; pts.shift = shiftKey;
  if (pts.kind === 'rotate') {
    const m = gizmoMiddle(), p = m && planeAt(x, y, m.y);
    if (!p) return;
    pts.to = p;
    if (pts.base && !pts.num) { const step = (shiftKey ? 15 : 1) * Math.PI / 180; let d = angOf(p) - angOf(pts.base); d = Math.atan2(Math.sin(d), Math.cos(d)); edit.axis = 2; edit.angle = Math.round(d / step) * step; }
  } else if (pts.base) {
    const p = ptAt(x, y, shiftKey);
    if (!p) return;
    const d = p.sub(pts.base), off = [0, 1, 2].map(k => d.dot(axisV(k)));
    if (shiftKey) { off[2] = 0; if (Math.abs(off[0]) >= Math.abs(off[1])) off[1] = 0; else off[0] = 0; }
    if (!pts.num) edit.offset = off.map(v => Math.round(v * 1000) / 1000);
  } else pts.to = ptAt(x, y, false);
  editBar(); redraw();
}
/** A click on the model while moving, copying or rotating by points. */
function ptsClick(x, y, shiftKey) {
  if (pending && pts.kind !== 'copy') { hint('Revit is still doing the last change.'); return; }
  if (!pts.base) {
    pts.base = pts.kind === 'rotate' ? (() => { const m = gizmoMiddle(); return m && planeAt(x, y, m.y); })() : ptAt(x, y, false);
    if (!pts.base) return;
    edit.offset = [0, 0, 0]; edit.angle = 0; edit.axis = pts.kind === 'rotate' ? 2 : -1;
    hint(pts.kind === 'rotate' ? 'Now click where the angle ends, or type the angle in degrees and Enter. Shift: 15° steps.' : 'Now click where it goes (Shift: straight along X or Y, same height), or type the distance in mm and Enter.', true);
    ptsAim(x, y, shiftKey);
    return;
  }
  ptsAim(x, y, shiftKey);
  ptsGo();
}
/** The change goes to Revit: a copy stays ready for the next one, from the same point. */
function ptsGo() {
  if (pts.kind === 'rotate') {
    if (Math.abs(edit.angle) < 1e-6) return;
    send('rotate', { numbers: [2, edit.angle] });
    pts = null; hint('');
    return;
  }
  if (!edit.offset.some(v => Math.abs(v) > 1e-6)) return;
  if (pts.kind === 'move') { send('move', { numbers: [...edit.offset] }); pts = null; hint(''); return; }
  if (pending || waiting) pts.queue.push([...edit.offset]); else send('copy', { numbers: [...edit.offset] });
  pts.num = ''; pts.made++;
  hint(pts.made + ' cop' + (pts.made === 1 ? 'y' : 'ies') + ' made. Click for another, Esc when done.', true);
}
/** The next copy that was clicked while Revit was making the last one. */
function ptsNext() { if (pts && pts.queue.length && !pending && !waiting) { const off = pts.queue.shift(); edit.offset = off; send('copy', { numbers: off }); } }
/** A key while moving, copying or rotating by points: a number, Backspace, Enter. True when it took it. */
function ptsKey(e) {
  if (!pts || !(pts.base || pts.kind === 'rotate')) return false;
  if (/^[0-9.]$/.test(e.key) || e.key === '-' && !pts.num) pts.num += e.key;
  else if (e.key === 'Backspace' && pts.num) pts.num = pts.num.slice(0, -1);
  else if (e.key === 'Enter' && pts.num) {
    const v = parseFloat(pts.num);
    if (!isFinite(v)) { pts.num = ''; return true; }
    if (pts.kind === 'rotate') { edit.axis = 2; edit.angle = v * Math.PI / 180; }
    else {
      const long = Math.hypot(...edit.offset);
      if (long < 1e-6) { hint('Move the pointer the way it is to go first, then type the distance.', true); return true; }
      edit.offset = edit.offset.map(o => Math.round(o / long * v) / 1000);
    }
    pts.num = '';
    ptsGo(); editBar(); redraw();
    return true;
  } else return false;
  if (pts.num) hint((pts.kind === 'rotate' ? 'Angle: ' + pts.num + '°' : 'Distance: ' + pts.num + ' mm') + '   Enter to ' + pts.kind + ', Backspace to correct.', true);
  return true;
}
/** What is drawn of a move, copy or rotate by points: the points, and the line between. */
function drawPts() {
  if (!pts || !tool) return '';
  const dot = (p, cls) => { const q = p && project(p); return q ? `<circle class="ptsDot ${cls}" cx="${q[0]}" cy="${q[1]}" r="${cls === 'pivot' ? 7 : 5.5}"/>` : ''; };
  const line = (a, b) => { const p = a && project(a), q = b && project(b); return p && q ? `<line class="ptsLine" x1="${p[0]}" y1="${p[1]}" x2="${q[0]}" y2="${q[1]}"/>` : ''; };
  if (pts.kind === 'rotate') {
    const m = gizmoMiddle();
    if (!m) return '';
    let end = pts.to;
    if (pts.base && end) { const r = pts.base.clone().sub(m), turned = r.applyAxisAngle(axisV(2), edit.angle); end = m.clone().add(turned); }
    return (pts.base ? line(m, pts.base) : '') + (end ? line(m, end) : '') + dot(m, 'pivot') + dot(pts.base, 'base') + (pts.base ? dot(end, 'to') : '');
  }
  if (!pts.base) return dot(pts.to, 'to');
  const end = pts.base.clone().add(shiftNow());
  return line(pts.base, end) + dot(pts.base, 'base') + dot(end, 'to');
}

// Coordination issue: where the selected elements meet (their boxes' overlap), or else the middle of them all.
$('editIssue').onclick = () => issue(false);
let issueWaiting = null;
function issue(mayLoad) {
  if (!sel.size) return;
  const all = [...sel], each_ = all.map(i => new T.Box3(V().fromArray(boxes, i * 6), V().fromArray(boxes, i * 6 + 3)));
  const meet = each_.reduce((a, b) => a.clone().intersect(b));
  const at = (!meet.isEmpty() ? meet : selBox()).getCenter(V());
  const about = all.slice(0, 12).map(i => cell(i, CATEGORY) + ' ' + cell(i, ID) + (isLinked(i) ? ' (linked)' : '')).join(' vs ') + (all.length > 12 ? ' and ' + (all.length - 12) + ' more' : '');
  issueWaiting = { mayLoad };
  waiting = askRevit('issue', { ids: [], point: at.toArray(), numbers: [mayLoad ? 1 : 0], text: set.family, about });
  pending = null;
  editBar();
}
/** A question in the viewer, with one answer to go on: the other is Cancel. */
function askUser(text, yes, does) {
  $('askText').textContent = text; $('askYes').textContent = yes;
  $('ask').hidden = false;
  $('askYes').onclick = () => { $('ask').hidden = true; does(); };
  $('askNo').onclick = () => { $('ask').hidden = true; };
  $('askYes').focus();
}
function heardAnswer(m) {
  note('answer ' + m.verb + ' ' + m.number + ' ' + (m.ok ? 'ok' : 'not') + ' [' + (m.can || '').slice(0, 80) + '] ' + (m.lines && m.lines.length > 20 ? m.lines.length + ' lines' : m.text));
  if (m.verb === 'families') { gotFamilies(m); return; }
  if (m.verb === 'previews') { gotPictures(m); return; }
  if (m.verb === 'place') { placed(m); return; }
  // A tool started from the ribbon is done in Revit: back here, Always in front as it was.
  if (m.verb === 'ran') { if (frontPaused) { frontPaused = false; showFront(); } hint(performance.now() - undoAt < 20000 ? 'Done in Revit: what changed comes here.' : 'Back from Revit: the tool is done. Its changes come here.'); return; }
  if (m.verb === 'undo' || m.verb === 'redo') { if (!m.ok && frontPaused) { frontPaused = false; showFront(); } hint(m.text, !m.ok); return; }
  // A parameter changed from the properties (CoordScape 1.9): they come back as they are now.
  if (m.verb === 'param') { if (m.number !== paramAsk) return; paramAsk = 0; if (m.lines && m.lines.length) showProps(m.lines); hint(m.text || (m.ok ? 'Changed in Revit.' : 'Revit did not change it.'), !m.ok); return; }
  if (m.verb === 'can') {
    if (m.number !== canFor) return;
    canFor = 0; can = m.can || '';
    insertFrom(can);
    if (m.lines && m.lines.length) showProps(m.lines);
    $('editWhy').textContent = can ? (m.text ? 'Some changes are not offered: ' + m.text + '.' : 'Ctrl + click selects more.') : (m.text || 'Revit allows no changes to these from here.') + (can ? '' : '.');
    $('editWhy').dataset.kept = '1';
    editBar(); redraw();
    return;
  }
  if (m.number === waiting) waiting = 0;
  const why = $('editWhy');
  why.textContent = m.text; why.dataset.kept = '1'; why.classList.toggle('alert', !m.ok);
  hint(m.text);
  // Clash spheres (CoordScape 1.10): placed and grouped, or the family is to be loaded first.
  if (m.verb === 'spheres') {
    if (m.number !== sphereAsk) return;
    sphereAsk = 0;
    hint(m.text, !m.ok);
    if (m.can === 'nofamily') {
      const file = set.family, list = sphereWaiting && sphereWaiting.list;
      if (file) askUser(m.text + ' Load it from ' + file + ' and place the clash spheres?', 'Load and place', () => placeSpheres(true, list));
      else askUser(m.text + ' Choose the family file (.rfa) in Settings, Coordination issue family, then place them again.', 'Settings', () => { $('settings').hidden = false; });
    }
    return;
  }
  if (m.verb === 'issue' && m.can === 'nofamily') {
    const file = set.family;
    if (file && !issueWaiting?.mayLoad) askUser(m.text + ' Load it into the project from ' + file + ' and place the coordination issue?', 'Load and place', () => issue(true));
    else askUser(m.text + ' Choose the family file (.rfa): it is kept in Settings.', 'Browse...', () => { issueAfterBrowse = true; tell({ type: 'browseFamily', now: file }); });
  }
  // Split: the second half is selected with the first, ready to rejoin.
  if (m.verb === 'split' && m.ok && /^made:\d+$/.test(m.can || '')) selIds.add(m.can.slice(5));
  if (!m.ok) donePending();
  else if (pending) {
    // Revit made it: the parts it sends may have come already, or come in a moment, or none (nothing seen changed).
    if (partsCame) donePending();
    else { clearTimeout(pendingEnd); pendingEnd = setTimeout(() => { if (pending && !waiting) { donePending(); editBar(); redraw(); } }, 8000); }
  }
  // A change that was made: what was drawn of it stays until Revit sends the changed parts (heardLive).
  editBar(); redraw();
}
let issueAfterBrowse = false;
$('editRejoin').onclick = () => { setTool(null); send('rejoin', {}); };

// ============================================================ the ribbon: RevoBIM tools in Revit on what is selected here (CoordScape 1.4)

// Each: its words, the panel and button it has on Revit's RevoBIM tab (its command), its icon (the add-in's), whether it wants clicks in
// Revit (then Revit comes to the front), and what it does. Revit is given the selection first, as when you select there and press the button.
var RIBBON = [
  ['Nudge', [
    ['Nudge Up', 'Coordination%RevoBIM_Routines', 'RevoBIM_NudgeUp', 'NudgeUp', 0, 'Nudge Up: moves the selection up by the Nudge step (Nudge Settings in Revit)'],
    ['Nudge Down', 'Coordination%RevoBIM_Routines', 'RevoBIM_NudgeDown', 'NudgeDown', 0, 'Nudge Down: moves the selection down by the Nudge step'],
  ]],
  ['Match Offset', [
    ['Bottom', 'Coordination%RevoBIM_Routines', 'RevoBIM_MatchOffsetBottom', 'MatchOffsetBottom', 1, 'Match Offset Bottom, in Revit: click the element to take the bottom offset from, then each to put on it. Escape finishes'],
    ['Middle', 'Coordination%RevoBIM_Routines', 'RevoBIM_MatchOffsetMiddle', 'MatchOffsetMiddle', 1, 'Match Offset Middle, in Revit: click the element to take the middle offset from, then each to put on it'],
    ['Top', 'Coordination%RevoBIM_Routines', 'RevoBIM_MatchOffsetTop', 'MatchOffsetTop', 1, 'Match Offset Top, in Revit: click the element to take the top offset from, then each to put on it'],
    ['Slope', 'Coordination%RevoBIM_Routines', 'RevoBIM_MatchOffsetSlope', 'MatchOffsetSlope', 1, 'Match Offset Slope, in Revit: click the main, then each branch to put on its fall'],
  ]],
  ['Model Tools', [
    ['3D Align', 'Coordination%RevoBIM_ModelTools', 'RevoBIM_Align3D', 'Align3D', 1, '3D Align, in Revit: the selected element is the first; click the one to centre on it'],
    ['3D Extend', 'Coordination%RevoBIM_ModelTools', 'RevoBIM_Extend3D', 'Extend3D', 1, '3D Extend, in Revit: the selected runs are extended; click the run they are to reach'],
    ['Riser Link', 'Coordination%RevoBIM_ModelTools', 'RevoBIM_MepRiserLink', 'MepLinkRiser', 1, 'Riser Link, in Revit: link two level runs on one line at different heights with a riser'],
    ['Corner Link', 'Coordination%RevoBIM_ModelTools', 'RevoBIM_MepCornerLink', 'MepLinkCorner', 1, 'Corner Link, in Revit: join two runs at a corner'],
    ['Centreline Snap', 'Coordination%RevoBIM_ModelTools', 'RevoBIM_MepCentrelineSnap', 'MepLinkSnap', 1, 'Centreline Snap, in Revit: put a run on another one\'s centreline'],
  ]],
  ['System Offset', [
    ['System Offset', 'Coordination%RevoBIM_ModelTools', 'RevoBIM_SystemOffset', 'SystemOffset', 1, 'System Offset, in Revit: offset a run round an obstruction'],
    ['Offset Break', 'Coordination%RevoBIM_ModelTools', 'RevoBIM_OffsetBreak', 'OffsetBreak', 1, 'Offset Break, in Revit: click where to cut the run and offset it'],
    ['Click System', 'Coordination%RevoBIM_ModelTools', 'RevoBIM_ClickSystem', 'ClickSystem', 1, 'Click System, in Revit'],
    ['Clash Offset', 'Coordination%RevoBIM_ModelTools', 'RevoBIM_ClashOffset', 'ClashOffset', 1, 'Clash Offset, in Revit: offset a run round what it clashes with'],
    ['Service Spacing', 'Coordination%RevoBIM_ModelTools', 'RevoBIM_ServiceSpacing', 'ServiceSpacing', 1, 'Service Spacing, in Revit: space runs apart'],
  ]],
];
var ribbonShut = false, frontPaused = false;
$('ribbonTools').replaceChildren(...RIBBON.map(([name, tools]) => {
  const panel = make('div', 'rpanel'), row = make('div', 'rbtns');
  for (const [words, panelId, button, picture, clicks, about] of tools) {
    const b = make('button', 'big', '', about);
    const img = document.createElement('img'); img.src = 'tools/' + picture + '.png'; img.alt = '';
    b.append(img, make('span', '', words));
    b.onclick = () => runTool(words, panelId + '|' + button, clicks);
    row.append(b);
  }
  panel.append(row, make('div', 'rname', name));
  return panel;
}));
/** A RevoBIM tool runs in Revit on the selection here. One that wants clicks there brings Revit to the front until you come back here. */
function runTool(words, command, clicks) {
  const ids = hostIds();
  if (!ids || !ids.length) return;
  setTool(null);
  waiting = askRevit('run', { ids, text: command, about: words, numbers: [clicks ? 1 : 0] });
  if (clicks) frontPaused = true;
  hint(clicks ? words + ' is starting in Revit, zoomed in on the selection: finish it there, and CoordScape comes back when it is done.' : words + '...');
  editBar();
}
$('ribbonShut').onclick = () => { ribbonShut = true; editBar(); };
/** Show in 3D view: Revit's 3D view zoomed in on the selection and brought to the front; Always in front goes off, so Revit stays over this. */
function showInRevit() {
  const ids = hostIds();
  if (!ids || !ids.length) return;
  if (front) { front = false; try { localStorage.setItem('front', '0'); } catch { /* not remembered */ } showFront(); }
  frontPaused = false;
  askRevit('show', { ids, about: 'Show in 3D view' });
  hint('Showing the selection in the 3D view in Revit. Always in front is off.');
}
$('editShow').onclick = showInRevit;
// Back here after a tool in Revit: Always in front again, as it was.
addEventListener('focus', () => { if (frontPaused) { frontPaused = false; showFront(); } });

// ============================================================ the families: the project's types, ready to place here (CoordScape 1.5)

// Revit lists every type that places at a point (as the Family Viewer lists them), with how it places and what it usually goes on, and
// draws each type's picture on request. Placing is smart about where: wall devices go on the face of the wall clicked, turned with it;
// duct and pipe accessories break into the run clicked; equipment clicked against a wall stands on the floor below, its back to the wall;
// light fittings and air terminals clicked on a floor go up to the ceiling above; anything else sits where it is clicked, on its face.
var famLevels = [];
var fams = [], famsAsked = 0, famsAskedAt = 0, famPics = new Map(), famPicFor = 0, famOpen = new Set(), placing = null, liveZero = null, insertAt = null;
const FT = 0.3048;
const famKey = row => row.category;
const BADGE = { break: ['Breaks in', 'break'], wall: ['On walls', 'wall'], ceiling: ['Ceilings', ''], floor: ['Floor', ''] };
/** A point Revit gives (feet, its coordinates) on the page. */
function fromRevit(p) {
  if (!liveZero || !liveAxes) return null;
  const v = V(...liveZero);
  for (let k = 0; k < 3; k++) v.addScaledVector(axisV(k), p[k] * FT);
  return v;
}
function askFamilies() { if (!liveOn) return; famsAskedAt = performance.now(); famsAsked = askRevit('families', { ids: [] }); $('famNote').textContent = 'Asking Revit for the families...'; }
// Filed as the Family Catalogue docked in Revit files them: by discipline (Tags, Mechanical & Plumbing, Electrical, Hangers ... as Transfer
// Single heads them), then category, family and type, with the catalogue's own symbols and colours, which Revit sends with the list.
const FCOL = { bText: '#e8ebf0', bBlue: '#4fa3e3', bOrange: '#f29b38', bYellow: '#e8b12d', bPurple: '#9b6bd6', bRed: '#e0554f', bGreen: '#3fa75a', bTeal: '#2ec4b6', bMuted: '#8a94a6' };
const ALL_TILES = 'M 1.5,1.5 L 7,1.5 L 7,7 L 1.5,7 Z M 9,1.5 L 14.5,1.5 L 14.5,7 L 9,7 Z M 1.5,9 L 7,9 L 7,14.5 L 1.5,14.5 Z M 9,9 L 14.5,9 L 14.5,14.5 L 9,14.5 Z';
var famDiscInfo = new Map(), famCatIcon = new Map(), famDisc = '';
try { famDisc = localStorage.getItem('famDisc') || ''; } catch { /* all */ }
const svgEsc = s => String(s).replace(/[<>"&]/g, '');
/** A catalogue symbol (16 x 16, filled, holes cut out) in its colour. */
function famSymbol(path, colour) {
  const span = make('span', 'fsym');
  span.innerHTML = `<svg viewBox="0 0 16 16"><path fill-rule="evenodd" fill="${svgEsc(colour)}" d="${svgEsc(path || ALL_TILES)}"/></svg>`;
  return span.firstChild;
}
const discColour = name => FCOL[(famDiscInfo.get(name) || {}).colour] || FCOL.bMuted;
function gotFamilies(m) {
  if (m.number !== famsAsked) return;
  famsAsked = 0;
  const nums = text => text ? text.split(',').map(Number) : null;
  famDiscInfo = new Map(); famCatIcon = new Map(); famLevels = [];
  const rows = [];
  for (const line of m.lines || []) {
    const c = line.split('\t');
    if (c[0] === '#disc') { famDiscInfo.set(c[1], { path: c[2], colour: c[3], order: +c[4] || 0 }); continue; }
    if (c[0] === '#cat') { famCatIcon.set(c[1], c[2]); continue; }
    if (c[0] === '#level') { famLevels.push({ name: c[1], z: +c[2] }); continue; }
    rows.push({ id: c[0], family: c[1], type: c[2], category: c[3], places: c[4], usual: c[5], count: +c[6] || 0, box: nums(c[7]), facing: nums(c[8]), domain: c[9] || '', discipline: c[10] || 'Misc', elev: c[11] === undefined || c[11] === '' ? null : +c[11] });
  }
  for (const row of rows) if (!famDiscInfo.has(row.discipline)) famDiscInfo.set(row.discipline, { path: ALL_TILES, colour: 'bMuted', order: 99 });
  fams = rows.sort((a, b) => a.category.localeCompare(b.category) || a.family.localeCompare(b.family) || a.type.localeCompare(b.type, undefined, { numeric: true }));
  $('famCount').textContent = fams.length.toLocaleString('en-GB') + ' types';
  $('famNote').textContent = m.ok ? 'Click a type, then where it goes. Space turns it 90°, Esc stops.' : m.text;
  fillFams();
}
/** One type: its picture, name, how many are placed and how it places. Click to place it. */
function famRow(row) {
  const r = make('div', 'frow' + (placing && placing.row === row ? ' on' : ''));
  const pic = famPics.get(row.id);
  const img = pic ? make('img') : make('i');
  if (pic) { img.src = 'https://model.example/' + pic; img.alt = ''; }
  img.dataset.pic = row.id;
  const words = make('div', 'fname');
  words.append(make('div', '', row.type), make('div', 'small', row.count ? row.count + ' placed' : 'none placed yet'));
  const badge = BADGE[row.usual] || [row.places === 'hosted' ? 'Hosted' : row.places === 'face' ? 'On faces' : 'Level', ''];
  r.append(img, words, make('span', 'fbadge ' + badge[1], badge[0]));
  r.title = row.family + ' : ' + row.type + '\n' + howItPlaces(row);
  r.onclick = () => { if (placing && placing.row === row) stopPlacing(); else startPlacing(row); };
  return r;
}
/** The tiles, the line under them, and the list: disciplines; in one, its categories; opened, their families and types. */
function fillFams() {
  const find = $('famFind').value.trim().toLowerCase(), show = $('famShow').value, sort = $('famSort').value, list = $('famList');
  const keep = row => (show === 'all' || show === 'placed' && row.count > 0 || show === 'unplaced' && !row.count || show === 'wall' && row.usual === 'wall' || show === 'break' && row.usual === 'break')
    && (!find || (row.family + ' ' + row.type + ' ' + row.category + ' ' + row.discipline).toLowerCase().includes(find));
  const matched = fams.filter(keep);
  const discs = [...famDiscInfo.entries()].filter(([name]) => fams.some(row => row.discipline === name)).sort((a, b) => a[1].order - b[1].order || a[0].localeCompare(b[0]));
  if (famDisc && !discs.some(([name]) => name === famDisc)) famDisc = '';
  const familiesIn = rows => new Set(rows.map(row => row.category + '|' + row.family)).size;
  // The tiles: all disciplines, then each, as the catalogue has them.
  const tile = (name, info) => {
    const b = make('button', name === famDisc ? 'on' : '');
    b.append(famSymbol(info ? info.path : ALL_TILES, info ? FCOL[info.colour] || FCOL.bMuted : FCOL.bBlue));
    const count = familiesIn(fams.filter(row => !name || row.discipline === name));
    b.title = (name || 'All disciplines') + ' · ' + count + ' families';
    b.onclick = () => { famDisc = name; try { localStorage.setItem('famDisc', famDisc); } catch { /* not remembered */ } fillFams(); };
    return b;
  };
  $('famDiscs').replaceChildren(tile('', null), ...discs.map(([name, info]) => tile(name, info)));
  const inDisc = matched.filter(row => !famDisc || row.discipline === famDisc);
  const where = $('famWhere');
  where.replaceChildren(document.createTextNode(famDisc || 'All disciplines'), make('span', '', ' · ' + familiesIn(inDisc).toLocaleString('en-GB') + ' families' + (find || show !== 'all' ? ', ' + inDisc.length + ' types' : '')));
  const out = [];
  const byFamily = rows => {
    const fam = new Map();
    for (const row of rows) { if (!fam.has(row.family)) fam.set(row.family, []); fam.get(row.family).push(row); }
    const placed = rs => rs.reduce((s, row) => s + row.count, 0);
    return [...fam.entries()].sort((a, b) => sort === 'za' ? b[0].localeCompare(a[0]) : sort === 'most' ? placed(b[1]) - placed(a[1]) || a[0].localeCompare(b[0]) : sort === 'least' ? placed(a[1]) - placed(b[1]) || a[0].localeCompare(b[0]) : a[0].localeCompare(b[0]));
  };
  if (!famDisc && !find && show === 'all') {
    // All disciplines: one line each, with its symbol and how many families; a click goes into it.
    for (const [name, info] of discs) {
      const rows = inDisc.filter(row => row.discipline === name);
      if (!rows.length) continue;
      const d = make('div', 'fdisc');
      d.append(famSymbol(info.path, FCOL[info.colour] || FCOL.bMuted), make('b', '', name), make('span', '', familiesIn(rows)), make('i', '', '›'));
      d.title = 'Open ' + name;
      d.onclick = () => { famDisc = name; try { localStorage.setItem('famDisc', famDisc); } catch { /* not remembered */ } fillFams(); };
      out.push(d);
    }
  } else {
    if (famDisc) { const back = make('div', 'fback', '‹ All disciplines'); back.onclick = () => { famDisc = ''; try { localStorage.setItem('famDisc', ''); } catch { /* not remembered */ } fillFams(); }; out.push(back); }
    const cats = [...new Set(inDisc.map(row => row.category))].sort((a, b) => sort === 'za' ? b.localeCompare(a) : a.localeCompare(b));
    for (const cat of cats) {
      const rows = inDisc.filter(row => row.category === cat), open = !!find || show !== 'all' || famOpen.has(cat);
      const head = make('div', 'fcat' + (open ? ' open' : ''));
      head.append(famSymbol(famCatIcon.get(cat), discColour(rows[0].discipline)), make('b', '', cat), make('span', '', familiesIn(rows)), make('i', '', '›'));
      head.onclick = () => { if (famOpen.has(cat)) famOpen.delete(cat); else famOpen.add(cat); fillFams(); };
      out.push(head);
      if (!open) continue;
      for (const [family, types] of byFamily(rows)) {
        out.push(make('div', 'ffam', family));
        for (const row of types.sort((a, b) => a.type.localeCompare(b.type, undefined, { numeric: true }))) out.push(famRow(row));
      }
    }
  }
  if (!out.length) out.push(make('div', 'small', fams.length ? 'Nothing matches.' : liveOn ? 'No families yet.' : ''));
  list.replaceChildren(...out);
  morePictures();
}function howItPlaces(row) {
  return { break: 'Click a ' + (row.domain || 'duct or pipe') + ' to break it in there, as in Revit, or anywhere to place it on its own.',
    wall: 'Click a wall: it goes on the wall face, turned with the wall. Space turns it 90° first.',
    ceiling: 'Click a ceiling (or the floor below one): it goes on the ceiling.', floor: 'Click a floor, or a wall to stand it against it, its back to the wall.' }[row.usual]
    || (row.places === 'hosted' ? 'Needs a host: click a wall.' : 'Click where it goes: it sits on the face clicked.');
}
/** The pictures of the types on show, a few at a time, as Revit draws them. */
let famPicAt = 0;
function morePictures() {
  if ((famPicFor && performance.now() - famPicAt < 20000) || !liveOn) return;
  famPicAt = performance.now();
  const want = [...$('famList').querySelectorAll('[data-pic]')].map(e => e.dataset.pic).filter(id => !famPics.has(id)).slice(0, 24);
  if (want.length) famPicFor = askRevit('previews', { ids: want });
}
function gotPictures(m) {
  if (m.number !== famPicFor) return;
  famPicFor = 0;
  for (const line of m.lines || []) {
    const [id, file] = line.split('\t');
    famPics.set(id, file || '');
    if (!file) continue;
    for (const e of $('famList').querySelectorAll(`[data-pic="${id}"]`)) {
      if (e.tagName === 'IMG') continue;
      const img = make('img'); img.src = 'https://model.example/' + file; img.alt = ''; img.dataset.pic = id; e.replaceWith(img);
    }
  }
  if (m.ok) morePictures();
}
{
  const panel = $('fams');
  const fold = on => {
    panel.classList.toggle('folded', on);
    try { localStorage.setItem('famsFolded', on ? '1' : '0'); } catch { /* not remembered */ }
    // Not asked yet, or asked and never answered (Revit was busy, or closed a dialog): asked now.
    if (!on && !fams.length && (!famsAsked || performance.now() - famsAskedAt > 20000)) askFamilies();
    if (!on) morePictures();
  };
  $('famsOpen').onclick = () => fold(false);
  $('famsFold').onclick = () => fold(true);
  $('famsRefresh').onclick = () => { famPics.clear(); askFamilies(); };
  $('famFind').oninput = fillFams;
  $('famSort').onchange = $('famShow').onchange = fillFams;
  $('famsCollapse').onclick = () => { famOpen.clear(); famDisc = ''; try { localStorage.setItem('famDisc', ''); } catch { /* not remembered */ } $('famFind').value = ''; $('famShow').value = 'all'; fillFams(); };
  $('famsShut').onclick = () => fold(true);
  $('treeShut').onclick = () => $('fold').click();
  $('famList').addEventListener('scroll', () => morePictures());
}
// The tool bar keeps clear of the display buttons at the bottom left, however many there are (Lights on, Lux values).
new ResizeObserver(() => { $('bar').style.left = Math.max(200, $('displayRow').getBoundingClientRect().right - stage.getBoundingClientRect().left + 14) + 'px'; }).observe($('displayRow'));
// The panels keep out of each other's way: the tool box and the cuts share a column at the left, between the ribbon and the display
// buttons (the cuts at its foot), each giving way to the other; the ones at the right stop above the bars at the foot.
{
  const column = make('div'); column.id = 'stackL'; stage.append(column); column.append($('edit'), $('cutter'));
  const room = () => {
    const s = stage.getBoundingClientRect(), d = $('display').getBoundingClientRect(), b = $('bar').getBoundingClientRect(), r = $('ribbon');
    stage.style.setProperty('--dispTop', Math.round(s.bottom - d.top + 10) + 'px');
    stage.style.setProperty('--barTop', Math.round(s.bottom - b.top + 10) + 'px');
    stage.style.setProperty('--ribbonFoot', Math.round(r.hidden ? 12 : r.getBoundingClientRect().bottom - s.top + 10) + 'px');
  };
  const watch = new ResizeObserver(room);
  for (const one of [stage, $('display'), $('bar'), $('ribbon')]) watch.observe(one);
  new MutationObserver(() => requestAnimationFrame(room)).observe($('ribbon'), { attributes: true, attributeFilter: ['hidden'] });
  room();
}
function famsLive(on) {
  $('fams').hidden = !on;
  if (!on) { stopPlacing(); return; }
  // Folded every time CoordScape opens, whatever it was left as: the view has the room. Opened, it asks Revit for the families.
  $('fams').classList.add('folded');
}

// ---------------------------------------------------------------- placing

function startPlacing(row) {
  if (!liveOn) return;
  setTool(null);
  if (mode !== 'orbit') setMode('orbit');
  placing = { row, angle: 0, at: null, mouse: null, done: null, height: null, lock: true, elev: startElevation(row) };
  canvas.style.cursor = 'copy';
  hint('Placing ' + row.family + ' : ' + row.type + '. ' + howItPlaces(row) + ' Space turns it 90°, Esc stops.', true);
  showPlacePrompt();
  fillFams(); redraw();
}
// The floating prompt while placing (CoordScape 1.9): the elevation the type is locked at, above the level below where it is clicked, and
// the way it faces. The elevation starts at the family's Default Elevation; where that is 0, at 2000 mm, or 450 mm for data devices,
// electrical fixtures and communication devices (sockets and outlets).
const LOW_KINDS = /^(data devices|electrical fixtures|communication devices)$/i;
function startElevation(row) {
  const own = row.elev !== null && row.elev !== undefined && isFinite(row.elev) ? Math.round(row.elev * FT * 1000) : 0;
  return own > 0 ? own : LOW_KINDS.test(row.category) ? 450 : 2000;
}
function showPlacePrompt() {
  const box = $('placePrompt');
  if (!placing) { box.hidden = true; return; }
  const row = placing.row, own = row.elev ? Math.round(row.elev * FT * 1000) : 0, breaks = row.usual === 'break';
  const head = make('div', 'head'), title = make('b', '', row.family + ' : ' + row.type, row.family + ' : ' + row.type), shut = make('button', 'plain', '\u2715', 'Stop placing (Esc)');
  shut.onclick = stopPlacing; head.append(title, shut);
  const lockLine = make('label', 'line'), lock = make('input', ''); lock.type = 'checkbox'; lock.checked = placing.lock && !breaks; lock.disabled = breaks;
  lock.onchange = () => { placing.lock = lock.checked; elev.disabled = !lock.checked; placing.done = null; redraw(); };
  lockLine.append(lock, ' Lock the elevation');
  const elevLine = make('div', 'line'), elev = make('input', ''); elev.type = 'number'; elev.step = 50; elev.value = placing.elev; elev.disabled = !lock.checked;
  elev.oninput = () => { placing.elev = +elev.value || 0; placing.done = null; redraw(); };
  elevLine.append(make('span', '', 'Elevation'), elev, make('span', 'small', 'mm above the level'));
  const turnLine = make('div', 'line'), turn = make('input', ''); turn.type = 'number'; turn.step = 15; turn.id = 'placeTurn';
  turn.value = Math.round(((placing.angle * 180 / Math.PI) % 360 + 360) % 360);
  turn.oninput = () => { placing.angle = (+turn.value || 0) * Math.PI / 180; placing.done = null; redraw(); };
  turnLine.append(make('span', '', 'Orientation'), turn, make('span', 'small', '°'));
  for (const d of [0, 90, 180, 270]) { const b = make('button', 'mini', d + '°', 'Turned ' + d + '°'); b.onclick = () => { placing.angle = d * Math.PI / 180; turn.value = d; placing.done = null; redraw(); }; turnLine.append(b); }
  const why = make('div', 'small', breaks ? 'It breaks into the duct or pipe clicked, at its height.' : 'Family Default Elevation: ' + own.toLocaleString('en-GB') + ' mm' + (own > 0 ? '.' : ', so ' + (LOW_KINDS.test(row.category) ? '450' : '2,000') + ' mm (' + (LOW_KINDS.test(row.category) ? 'outlets and devices' : 'the usual') + ').') + ' Click where it goes; it keeps placing until Esc.');
  box.replaceChildren(head, lockLine, elevLine, turnLine, why);
  box.hidden = false;
}
/** The level below a point on the page, as Revit has its levels: {name, z} (feet), or null. */
function levelBelow(p) {
  if (!famLevels.length || !liveZero || !liveAxes) return null;
  const z = p.clone().sub(V(...liveZero)).dot(axisV(2)) / FT;
  let best = null;
  for (const l of famLevels) if (l.z <= z + 0.01 && (!best || l.z > best.z)) best = l;
  return best || famLevels[0];
}
function stopPlacing() {
  if (!placing) return;
  placing = null;
  $('placePrompt').hidden = true;
  setMode(mode);
  hint('');
  fillFams(); redraw();
}
/** Metres a screen pixel is, at a point. */
function pixelAt(p) { const deep = parallel ? reach : Math.max(0.2, p.clone().sub(eye.position).dot(ahead())); return 2 * deep * tangent / height; }
const DUCTS = /^(ducts|flex ducts)$/i, PIPES = /^(pipes|flex pipes)$/i;
/**
 * Where the type would go for the pointer at x, y: the point, the face's normal (towards the eye), how (free, face, break), the element it
 * goes on, and what that is. Worked out as the type usually goes (its category), from what is under the pointer.
 */
function aimAt(x, y) {
  const row = placing.row, hit = under(x, y, true);
  const out = { p: null, n: null, how: 'free', host: null, on: '', way: null, bad: '' };
  const hostOf = i => isLive(i) && !isLinked(i) ? cell(i, ID) : null;
  if (!hit) {
    // In the air: on the level where the last one went, or the ground.
    const ray = new T.Raycaster();
    ray.setFromCamera(new T.Vector2(x / width * 2 - 1, 1 - y / height * 2), camera());
    const level = placing.height !== null ? placing.height : ground, d = ray.ray.direction;
    if (Math.abs(d.y) < 1e-4) return null;
    const t = (level - ray.ray.origin.y) / d.y;
    if (t <= 0) return null;
    out.p = ray.ray.origin.clone().addScaledVector(d, t); out.n = up.clone(); out.on = 'the level';
    if (row.places === 'hosted') out.bad = 'needs a wall';
    return out;
  }
  const cat = cell(hit.index, CATEGORY);
  let n = hit.face ? hit.face.clone() : up.clone();
  const toEye = parallel ? ahead().negate() : eye.position.clone().sub(hit.place);
  if (n.dot(toEye) < 0) n.negate();
  const level = n.y > 0.7, under_ = n.y < -0.7, side = !level && !under_;
  out.p = hit.place.clone(); out.n = n; out.on = cat;
  const host = hostOf(hit.index);
  if (row.usual === 'break' && (row.domain === 'duct' ? DUCTS : row.domain === 'pipe' ? PIPES : /^(ducts|pipes)$/i).test(cat)) {
    // On the run's centre line: the long way of its box, through its middle.
    const b = new T.Box3(V().fromArray(boxes, hit.index * 6), V().fromArray(boxes, hit.index * 6 + 3)), c = b.getCenter(V()), s = b.getSize(V());
    const k = s.x >= s.y && s.x >= s.z ? 'x' : s.y >= s.z ? 'y' : 'z';
    out.p = c.clone(); out.p[k] = hit.place[k];
    out.way = V(k === 'x' ? 1 : 0, k === 'y' ? 1 : 0, k === 'z' ? 1 : 0);
    out.n = out.way.clone();
    if (host) { out.how = 'break'; out.host = host; out.on = cat.replace(/s$/, '').toLowerCase() + ' (breaks in)'; }
    else out.on += ' (linked: placed beside it)';
    return out;
  }
  if (row.usual === 'floor' && side) {
    // Equipment against a wall: on the floor below, its back to the wall.
    const foot = probe(hit.place.clone().addScaledVector(n, 0.05), V(0, -1, 0), 30, /./);
    if (foot) { out.p = foot.place.clone().addScaledVector(n, 0.002); out.on = cell(foot.index, CATEGORY) + ', against the ' + cat.toLowerCase(); out.n = V(n.x, 0, n.z).normalize(); return out; }
  }
  if (row.usual === 'ceiling' && level) {
    // A light fitting or air terminal clicked on a floor: on the ceiling above.
    const top = probe(hit.place.clone().addScaledVector(up, 0.05), up, 12, /./);
    if (top) {
      out.p = top.place.clone(); out.n = V(0, -1, 0); out.on = cell(top.index, CATEGORY) + ' above';
      const h = hostOf(top.index);
      if (h && row.places !== 'level') { out.how = 'face'; out.host = h; }
      return out;
    }
  }
  if ((row.places === 'face' || row.places === 'hosted') && host) { out.how = 'face'; out.host = host; }
  else if (row.places === 'hosted') out.bad = isLinked(hit.index) ? 'a linked wall cannot host it' : 'needs a wall';
  return out;
}
/** The box the type will take, on the page, as its corners (the order cornersOf has): from one placed already, else a small cube. */
function placeCorners(a) {
  const row = placing.row, b = row.box || [-0.5, -0.5, 0, 0.5, 0.5, 1];
  let X, Y, Z;
  if (a.how === 'break' && a.way) {
    X = a.way.clone(); Z = Math.abs(X.y) > 0.9 ? axisV(0) : up.clone(); Y = Z.clone().cross(X).normalize(); Z = X.clone().cross(Y).normalize();
    const half = Math.max(b[3] - b[0], b[4] - b[1], b[5] - b[2]) / 2;
    const q = [-half, -half, -half, half, half, half];
    return Array.from({ length: 8 }, (_, n) => a.p.clone().addScaledVector(X, (n & 1 ? q[3] : q[0]) * FT).addScaledVector(Y, (n & 2 ? q[4] : q[1]) * FT).addScaledVector(Z, (n & 4 ? q[5] : q[2]) * FT));
  }
  if (a.how === 'face' && row.places === 'face') {
    // A face based family: its Z out of the face, its X along it (level, on a wall), turned in the face.
    Z = a.n.clone();
    X = Math.abs(Z.y) < 0.9 ? up.clone().cross(Z).normalize() : axisV(0);
    X.applyAxisAngle(Z, placing.angle);
    Y = Z.clone().cross(X);
  } else {
    // Level based: upright, turned about Z so it faces away from a wall it is against, then the quarter turns.
    const f = row.facing || [0, 1, 0], R = [axisV(0), axisV(1)];
    let phi = placing.angle;
    if (a.n && Math.abs(a.n.y) < 0.5) { const want = a.n.clone().setY(0).normalize(); phi += Math.atan2(want.dot(R[1]), want.dot(R[0])) - Math.atan2(f[1], f[0]); }
    X = R[0].clone().multiplyScalar(Math.cos(phi)).addScaledVector(R[1], Math.sin(phi));
    Y = R[0].clone().multiplyScalar(-Math.sin(phi)).addScaledVector(R[1], Math.cos(phi));
    Z = axisV(2);
  }
  return Array.from({ length: 8 }, (_, n) => a.p.clone().addScaledVector(X, (n & 1 ? b[3] : b[0]) * FT).addScaledVector(Y, (n & 2 ? b[4] : b[1]) * FT).addScaledVector(Z, (n & 4 ? b[5] : b[2]) * FT));
}
/** What is drawn of the type where it would go: its box, its insertion point and the face's normal, and a tag of what it goes on. */
function drawPlacing() {
  if (!placing || !liveAxes) return { svg: '', tags: [] };
  if (placing.mouse && placing.done !== placing.mouse) { placing.done = placing.mouse; placing.at = lockHeight(aimAt(placing.mouse.x, placing.mouse.y)); }
  const a = placing.at;
  if (!a || !a.p) return { svg: '', tags: [] };
  const seen = placeCorners(a).map(project), p = project(a.p);
  let svg = `<g class="place${a.bad ? ' bad' : ''}">`;
  for (const [i, j] of EDGES) if (seen[i] && seen[j]) svg += `<line x1="${seen[i][0]}" y1="${seen[i][1]}" x2="${seen[j][0]}" y2="${seen[j][1]}"/>`;
  if (p) {
    const tip = a.n && a.how !== 'break' ? project(a.p.clone().addScaledVector(a.n, 40 * pixelAt(a.p))) : null;
    if (tip) svg += `<line class="normal" x1="${p[0]}" y1="${p[1]}" x2="${tip[0]}" y2="${tip[1]}"/>`;
    svg += `<circle cx="${p[0]}" cy="${p[1]}" r="4.5"/>`;
  }
  svg += '</g>';
  const tags = [];
  if (p) {
    const turn = Math.round(((placing.angle * 180 / Math.PI) % 360 + 360) % 360);
    const tag = make('div', 'placetag', placing.row.type + (a.bad ? ': ' + a.bad : ' on ' + a.on) + (turn ? '  ' + turn + '°' : ''));
    tag.style.left = p[0] + 'px'; tag.style.top = (p[1] - 22) + 'px'; tags.push(tag);
  }
  return { svg, tags };
}
/** The point taken up or down to the locked elevation above the level below it (not for a run broken into). */
function lockHeight(a) {
  if (!a || !a.p || !placing || !placing.lock || a.how === 'break' || placing.row.usual === 'break') return a;
  const l = levelBelow(a.p);
  if (!l) return a;
  const now = a.p.clone().sub(V(...liveZero)).dot(axisV(2)) / FT, want = l.z + placing.elev / 1000 / FT;
  a.p = a.p.clone().addScaledVector(axisV(2), (want - now) * FT);
  a.on += ', ' + placing.elev.toLocaleString('en-GB') + ' mm above ' + l.name;
  return a;
}
/** A click while placing: Revit places it there. Placing goes on, for the next one. */
function placeHere() {
  const a = placing && placing.at;
  if (!a || !a.p) return;
  if (a.bad) { hint(placing.row.family + ' ' + a.bad + '.'); return; }
  const row = placing.row, toward = a.p.clone().add(a.n || up);
  const locked = placing.lock && a.how !== 'break' && row.usual !== 'break';
  askRevit('place', { ids: a.host ? [row.id, a.host] : [row.id], point: a.p.toArray(), point2: toward.toArray(), numbers: [placing.angle, locked ? placing.elev / 1000 / FT : -1e9], text: a.how, about: row.family + ' : ' + row.type });
  if (a.how !== 'break' && Math.abs((a.n || up).y) > 0.7) placing.height = a.p.y;
  hint('Placing ' + row.type + ' in Revit...', true);
}
function placed(m) {
  hint(m.text, !m.ok);
  if (!m.ok) return;
  const id = placing && placing.row.id, row = fams.find(one => m.text.includes(one.family + ' : ' + one.type)) || fams.find(one => one.id === id);
  if (row) { row.count++; fillFams(); }
  // Revit sends the new element with the next update; Auto Sync off, the update comes because of the change.
}
// The live model's insertion point and Revit's origin, for the gizmo.
function insertFrom(can) {
  const at = (can || '').split(',').find(one => one.startsWith('at:'));
  insertAt = at ? fromRevit(at.slice(3).split(';').map(Number)) : null;
}

// ============================================================ icons on the tools (CoordScape 1.3)

// var, not const: settings() runs before this part of the page has, and finds these not yet there.
var ICONS = {
  orbit: '<ellipse cx="10" cy="10" rx="8.2" ry="3.4"/><circle cx="10" cy="10" r="2.4"/><path d="M14.8 4.4l2.9 2-3.3 1"/>',
  pan: '<path d="M7 11V4.6a1.2 1.2 0 0 1 2.4 0V10M9.4 9.6V3.4a1.2 1.2 0 0 1 2.4 0V10M11.8 10V4.6a1.2 1.2 0 0 1 2.4 0V11M14.2 11V7a1.2 1.2 0 0 1 2.4 0v5c0 3.3-2.4 6-5.8 6h-.6c-2 0-3.3-.9-4.4-2.5l-2.4-3.7a1.3 1.3 0 0 1 2-1.6L7 12"/>',
  window: '<path d="M2.5 6V2.5H6M10 2.5h1.5M2.5 10v1.5"/><circle cx="11.5" cy="11.5" r="4.5"/><path d="M14.8 14.8L18 18M9.5 11.5h4M11.5 9.5v4"/>',
  walk: '<circle cx="11.5" cy="3.4" r="1.7"/><path d="M11 6.4L9.6 11.5l3 2.6V18M9.6 11.5L7.4 17.6M10.6 7.2L7 9.2v2.4M11.4 7.4l2.6 2.6 2 .4"/>',
  measure: '<path d="M2.3 13.7L13.7 2.3l4 4L6.3 17.7z"/><path d="M5.6 10.4l1.6 1.6M8 8l2 2M10.4 5.6l1.6 1.6"/>',
  cut: '<path d="M10 2.5l7 4v7l-7 4-7-4v-7z"/><path d="M1 10.5h18" stroke-dasharray="2 2"/>',
  mp2p: '<circle cx="4" cy="10" r="2.2"/><circle cx="16" cy="10" r="2.2"/><path d="M6.2 10h7.6M4 6.5v-2M16 6.5v-2"/>',
  mlaser: '<path d="M3 15.5l5.5-5.5 3 3L6 18.5z"/><path d="M11.5 8.5l1.5-1.5M14 3v2.5M16.5 5.5h-2.5M17 1.5l-1.5 1.5M18.5 8.5H16"/>',
  mpos: '<circle cx="10" cy="10" r="2"/><path d="M10 2v4M10 14v4M2 10h4M14 10h4"/>',
  mnear: '<path d="M3 3v14M17 3v14"/><path d="M6 10h8" stroke-dasharray="1.6 1.6"/><path d="M6 10l2-2M6 10l2 2M14 10l-2-2M14 10l-2 2"/>',
  colour: '<path d="M10 2.5c-4.4 0-8 3.2-8 7.2 0 3.3 2.6 5.3 5.2 5.3 1.4 0 1.6 1 1.6 1.7 0 .9.6 1.8 1.9 1.8 4.1 0 7.3-3.5 7.3-7.8 0-4.6-3.6-8.2-8-8.2z"/><circle cx="6" cy="9" r="1.2"/><circle cx="9" cy="5.8" r="1.2"/><circle cx="13" cy="6.3" r="1.2"/><circle cx="14.3" cy="10" r="1.2"/>',
  uncolour: '<path d="M10 2.5c-4.4 0-8 3.2-8 7.2 0 3.3 2.6 5.3 5.2 5.3 1.4 0 1.6 1 1.6 1.7 0 .9.6 1.8 1.9 1.8 4.1 0 7.3-3.5 7.3-7.8 0-4.6-3.6-8.2-8-8.2z"/><path d="M3 17L17 3"/>',
  clash: '<circle cx="7.5" cy="10" r="5"/><circle cx="12.5" cy="10" r="5"/><path d="M10 6.2v7.6" stroke-width="2.4"/>',
  box: '<path d="M10 2l7 4v8l-7 4-7-4V6z"/><path d="M3 6l7 4 7-4M10 10v8"/>',
  uncut: '<path d="M10 2l7 4v8l-7 4-7-4V6z"/><path d="M7.2 8l5.6 5.6M12.8 8l-5.6 5.6"/>',
  section: '<path d="M4 6l6-3.5L16 6v8l-6 3.5L4 14z" stroke-dasharray="2.2 1.6"/><circle cx="10" cy="2.5" r="1.4"/><circle cx="16" cy="10" r="1.4"/><circle cx="4" cy="10" r="1.4"/>',
  hide: '<path d="M2 10s3-5.5 8-5.5S18 10 18 10s-3 5.5-8 5.5S2 10 2 10z"/><circle cx="10" cy="10" r="2.4"/><path d="M3.5 17L16.5 3"/>',
  show: '<path d="M2 10s3-5.5 8-5.5S18 10 18 10s-3 5.5-8 5.5S2 10 2 10z"/><circle cx="10" cy="10" r="2.4"/>',
  fit: '<path d="M2.5 7V2.5H7M13 2.5h4.5V7M17.5 13v4.5H13M7 17.5H2.5V13"/><rect x="7" y="7" width="6" height="6" rx="1"/>',
  home: '<path d="M2.5 9.5L10 3l7.5 6.5M4.5 8v9h11V8M8.3 17v-4.6h3.4V17"/>',
  perspective: '<path d="M2 17.5L7.5 3h5L18 17.5z"/><path d="M4.4 11.2h11.2M10 3v14.5"/>',
  parallel: '<rect x="3" y="3" width="14" height="14" rx="1"/><path d="M3 10h14M10 3v14"/>',
  move: '<path d="M10 2v16M2 10h16M7.5 4.5L10 2l2.5 2.5M7.5 15.5L10 18l2.5-2.5M4.5 7.5L2 10l2.5 2.5M15.5 7.5L18 10l-2.5 2.5"/>',
  copy: '<rect x="7" y="7" width="10.5" height="10.5" rx="1.5"/><path d="M13 7V4a1.5 1.5 0 0 0-1.5-1.5h-7A1.5 1.5 0 0 0 3 4v7a1.5 1.5 0 0 0 1.5 1.5H7"/>',
  rotate: '<path d="M16.5 10a6.5 6.5 0 1 1-2.2-4.9"/><path d="M16.5 2.5v4h-4"/>',
  split: '<path d="M2 10h6M12 10h6M8 5.5v9M12 5.5v9"/>',
  rejoin: '<path d="M2 10h16"/><path d="M7 6l3-3 3 3M7 14l3 3 3-3"/>',
  revit: '<path d="M8 3.5L2.5 6.5v7L8 16.5l5.5-3v-2"/><path d="M2.5 6.5L8 9.5l2.5-1.4M8 9.5v7"/><path d="M11.5 2.5h6v6M17.5 2.5l-6.5 6.5"/>',
  heatmap: '<rect x="2.5" y="2.5" width="15" height="15" rx="2"/><path d="M5 15c1-4 3-6 5-6s4 2 5 6M7 15c.6-2 1.8-3 3-3s2.4 1 3 3"/>',
  issue: '<circle cx="10" cy="10" r="7.5"/><circle cx="10" cy="10" r="3.5"/><path d="M10 1v3M10 16v3M1 10h3M16 10h3"/>',
  luxdots: '<circle cx="5" cy="5.5" r="2.2"/><circle cx="5" cy="14.5" r="2.2"/><path d="M9.5 5.5h8M9.5 14.5h6"/>',
  lamp: '<path d="M7 13.3a5.5 5.5 0 1 1 6 0V15H7z"/><path d="M8 17.6h4M10 15v-3.5"/>',
};
ICONS.isolate = '<rect x="2.5" y="2.5" width="15" height="15" rx="2" stroke-dasharray="2 2"/><path d="M10 5.5l4 2.3v4.4L10 14.5l-4-2.3V7.8z"/>';
ICONS.whole = '<path d="M10 2.5l6 2.5v4.5c0 4-2.6 6.6-6 8-3.4-1.4-6-4-6-8V5z"/><path d="M7.2 10l2 2 3.8-4"/>';
function icon(name) { return '<svg class="icon" viewBox="0 0 20 20" aria-hidden="true">' + (ICONS && ICONS[name] || '') + '</svg>'; }
/** A button's words, kept beside its icon. */
function label(b, text, name) {
  if (!b.querySelector('svg.icon')) { b.innerHTML = icon(name) + '<span></span>'; }
  else if (name) b.firstElementChild.outerHTML = icon(name);
  b.lastElementChild.textContent = text;
}
for (const b of document.querySelectorAll('[data-mode]')) label(b, b.textContent, b.dataset.mode);
for (const [id, name] of [['boxCut', 'box'], ['uncut', 'uncut'], ['sectionBox', 'section'], ['hide', 'hide'], ['show', 'show'], ['fit', 'fit'], ['home', 'home'],
  ['editMove', 'move'], ['editCopy', 'copy'], ['editRotate', 'rotate'], ['editSplit', 'split'], ['editRejoin', 'rejoin'], ['editIssue', 'issue'], ['editShow', 'revit']]) label($(id), $(id).textContent, name);
$('recolourReset').onclick = resetColours;
label($('ortho'), parallel ? 'Parallel' : 'Perspective', parallel ? 'parallel' : 'perspective');

// ============================================================ Always in front (CoordScape 1.3)

let front = true;
try { front = localStorage.getItem('front') !== '0'; } catch { /* on */ }
/** Blue while off, green while on; the app keeps the window over all others while the live view is open and it is on. */
function showFront() {
  const b = $('front');
  b.classList.toggle('on', front);
  b.lastElementChild.textContent = front ? 'ON' : 'OFF';
  b.title = front ? 'Always in front: CoordScape stays over Revit and every other window. Click to let other windows go over it' : 'Always in front is off: other windows can go over CoordScape. Click to keep it in front';
  tell({ type: 'front', on: front && liveOn });
}
showKeys();
$('front').onclick = () => { front = !front; try { localStorage.setItem('front', front ? '1' : '0'); } catch { /* not remembered */ } showFront(); };

// ============================================================ the keys for moving about, in Settings (CoordScape 1.3)

var KEYS = [['forward', 'Forward'], ['back', 'Back'], ['left', 'Left'], ['right', 'Right'], ['up', 'Up'], ['down', 'Down']];
var keyWanted = null;
const keyName = key => key === ' ' ? 'Space' : key.length === 1 ? key.toUpperCase() : key.replace(/^arrow/, '') .replace(/^./, c => c.toUpperCase());
function showKeys() {
  if (!KEYS) return;
  $('keyList').replaceChildren(...KEYS.map(([name, title]) => {
    const l = make('label', '', title), b = make('button', keyWanted === name ? 'wait' : '', keyWanted === name ? '...' : keyName(set.keys[name]), 'Click, then press the key for ' + title.toLowerCase());
    b.onclick = e => { e.preventDefault(); keyWanted = keyWanted === name ? null : name; showKeys(); };
    l.append(b);
    return l;
  }));
}
/** The key pressed after a key's button was clicked takes its place. One that another already had swaps with it. Esc leaves it as it was. */
function takeKey(e) {
  const key = e.key.toLowerCase(), name = keyWanted;
  if (/^(shift|alt|control|meta|tab|capslock)$/.test(key)) return false;
  e.preventDefault();
  keyWanted = null;
  if (key === 'escape' || key === ' ' || /^[1-9]$/.test(key) || /^arrow/.test(key)) { showKeys(); if (key !== 'escape') hint('Space walks, the number keys set the speed and the arrows always move: choose another key.'); return true; }
  const keys_ = { ...set.keys }, other = Object.keys(keys_).find(one => keys_[one] === key && one !== name);
  if (other) keys_[other] = keys_[name];
  keys_[name] = key;
  settings({ keys: keys_ });
  hint(keyName(key) + ' is now ' + KEYS.find(one => one[0] === name)[1].toLowerCase() + (other ? '; ' + keyName(keys_[other]) + ' is ' + KEYS.find(one => one[0] === other)[1].toLowerCase() : '') + '.');
  return true;
}

// ============================================================ Revit's properties of the element clicked, with favourites (CoordScape 1.3)

const shutGroups = new Set();
try { for (const name of JSON.parse(localStorage.getItem('shutGroups') || '[]')) shutGroups.add(name); } catch { /* all open */ }
let propLines = null;
/** Clicked: a live element of the host model has its properties from Revit (with the answer to what it allows); others only what the model carries. */
function props(index) {
  propLines = null;
  const live = index >= 0 && liveOn && sel.size >= 1 && [...sel].every(i => isLive(i) && !isLinked(i));
  $('propFind').hidden = !live;
  $('infoProps').replaceChildren(...(live ? [make('div', 'wait', 'Reading the properties from Revit...')] : index >= 0 && isLive(index) && isLinked(index) ? [make('div', 'wait', 'The properties of a linked element are in its own model.')] : []));
}
function showProps(lines) {
  propLines = lines.filter(line => line.includes('\t')).map(line => { const [group, name, value, type, edit, id, choices] = line.split('\t'); return { group: group || 'Other', name: name || '', value: value || '', type: type === '1', edit: edit || '', id: id || '', choices: choices ? choices.split('|').map(c => { const k = c.indexOf('='); return [c.slice(0, k), c.slice(k + 1)]; }) : null }; });
  propsOf = sel.size;
  fillProps();
}
function fillProps() {
  if (!propLines) return;
  const words = $('propFind').value.trim().toLowerCase(), favs = new Set(set.favourites), groups = new Map();
  const fits_ = p => !words || (p.name + ' ' + p.value + ' ' + p.group).toLowerCase().includes(words);
  // Favourites first, in the order they were starred, and always open; each stays in its own group too (CoordScape 1.10: always shown, with
  // how to add one while there are none).
  const order = new Map(set.favourites.map((name, k) => [name, k]));
  const favourites = propLines.filter(p => favs.has(p.name) && fits_(p)).sort((x, y) => order.get(x.name) - order.get(y.name));
  if (!words || favourites.length) groups.set('★ Favourites', favourites);
  for (const p of propLines) if (fits_(p)) { if (!groups.has(p.group)) groups.set(p.group, []); groups.get(p.group).push(p); }
  const out = [...groups].map(([name, some]) => {
    const fav = name.startsWith('★'), g = make('div', 'group' + (shutGroups.has(name) && !words && !fav ? ' shut' : '') + (fav ? ' fav' : '')), head = make('div', 'name', name);
    if (fav && !some.length) g.append(make('div', 'favnone', 'Click the star beside a property to keep it here, at the top, for every element that has it.'));
    head.append(make('span', 'small', '(' + some.length + ')'));
    head.onclick = () => { if (fav) return; if (!shutGroups.delete(name)) shutGroups.add(name); try { localStorage.setItem('shutGroups', JSON.stringify([...shutGroups])); } catch { /* not remembered */ } g.classList.toggle('shut', shutGroups.has(name)); };
    g.append(head, ...some.map(p => {
      const row = make('div', 'param'), star = make('button', 'star' + (favs.has(p.name) ? ' on' : ''), favs.has(p.name) ? '★' : '☆', favs.has(p.name) ? 'Take it out of the favourites' : 'Add to the favourites: shown first, for every element that has it');
      star.onclick = e => { e.stopPropagation(); settings({ favourites: favs.has(p.name) ? set.favourites.filter(one => one !== p.name) : [...set.favourites, p.name] }); fillProps(); };
      const name_ = make('b', '', p.name, p.name);
      if (p.type) name_.append(make('i', '', 'type'));
      const value = make('span', p.edit ? 'edit' + (p.edit === 'w' ? ' list' : '') : '', p.value, p.edit === 'w' ? 'Click to choose another workset' + (propsOf > 1 ? ' (for all ' + propsOf + ' selected)' : '') : p.edit ? 'Click to change it in Revit' + (propsOf > 1 ? ' (on all ' + propsOf + ' selected)' : '') : '');
      if (p.edit) value.onclick = e => { e.stopPropagation(); editParam(p, value); };
      row.append(star, name_, value);
      return row;
    }));
    return g;
  });
  $('infoProps').replaceChildren(...(out.length ? out : [make('div', 'wait', 'No property fits the search.')]));
}
$('propFind').oninput = fillProps;
let paramAsk = 0, propsOf = 0;
/** A property clicked: typed in where it is shown (a yes/no is ticked), and sent to Revit with Enter. Esc leaves it as it was. */
function editParam(p, span) {
  if (!liveOn || paramAsk) return;
  const ids = hostIds();
  if (!ids || !ids.length) return;
  const go = text => { paramAsk = askRevit('param', { ids, text: p.id + '\t' + text }); span.replaceChildren(make('i', 'small', 'Revit is changing it...')); };
  if (p.edit === 'b') { go(/^(yes|1|true)$/i.test(p.value) ? '0' : '1'); return; }
  // A workset (CoordScape 1.10): chosen from the model's own worksets.
  if (p.edit === 'w' && p.choices && p.choices.length) {
    const pick_ = make('select', 'paramIn');
    if (p.value === '<varies>') { const o = make('option', '', '<varies>'); o.value = ''; pick_.append(o); }
    for (const [id, name] of p.choices) { const o = make('option', '', name); o.value = id; pick_.append(o); }
    const now = p.choices.find(c => c[1] === p.value);
    pick_.value = now ? now[0] : '';
    span.replaceChildren(pick_);
    pick_.focus();
    pick_.onchange = () => { if (pick_.value && (!now || pick_.value !== now[0])) go(pick_.value); };
    pick_.onkeydown = e => { e.stopPropagation(); if (e.key === 'Escape') { e.preventDefault(); fillProps(); } };
    pick_.onblur = () => { if (!paramAsk) setTimeout(fillProps, 150); };
    pick_.onclick = e => e.stopPropagation();
    return;
  }
  const input = make('input', 'paramIn');
  input.value = p.value === '<varies>' ? '' : p.value;
  input.placeholder = p.value === '<varies>' ? 'varies: a value for all' : '';
  span.replaceChildren(input);
  input.focus(); input.select();
  input.onkeydown = e => {
    e.stopPropagation();
    if (e.key === 'Enter') { e.preventDefault(); if (input.value !== p.value) go(input.value); else fillProps(); }
    else if (e.key === 'Escape') { e.preventDefault(); fillProps(); }
  };
  input.onblur = () => { if (!paramAsk) setTimeout(fillProps, 100); };
  input.onclick = e => e.stopPropagation();
}

// ============================================================ light fittings, in Realistic (CoordScape 1.3)

var lampList = [], lampsDirty = true, lampKey = '', glowCount = 0, lampWebs = 0;
function lampsChanged() { lampsDirty = true; redraw(); }
/** Every light source of the models on show, in the page's world, with its web's layer. */
function allLamps() {
  if (!lampsDirty) return lampList;
  lampsDirty = false;
  lampList = [];
  const webs = [];
  for (const m of models.values()) {
    if (!m.lamps || !m.at) continue;
    const turn = new T.Matrix4().makeRotationY(m.at[3]).setPosition(m.at[0], m.at[1], m.at[2]), way = new T.Matrix3().setFromMatrix4(turn);
    for (const one of m.lamps) {
      let layer = 0;
      if (one.web) { layer = webs.indexOf(one.web); if (layer < 0) layer = webs.push(one.web) - 1; }
      lampList.push({ ...one, index: m.first + one.owner, world: one.at.clone().applyMatrix4(turn), downW: one.down.clone().applyMatrix3(way).normalize(), acrossW: one.across.clone().applyMatrix3(way).normalize(), layer });
    }
  }
  light.setWebs(webs.slice(0, 64));
  lampWebs = webs.length;
  lampKey = '';
  return lampList;
}
/**
 * The light fittings nearest the eye light the model; the nearest of those throw shadows, their shadow maps made again only when the
 * fittings chosen or the model change. All of them glow.
 */
function lampsLit(staleNow) {
  const u = light.uniforms;
  if (!set.lamps && style !== 'lux') { u.lampCount.value = 0; glowCount = 0; return; }
  const on = allLamps().filter(one => shown(one.index) && (set.generic || one.web));
  const near = on.map(one => [one, one.world.distanceToSquared(eye.position)]).sort((a, b) => a[1] - b[1]).slice(0, light.LAMPS).map(pair => pair[0]);
  const shades = Math.min(set.lampShades, near.length, light.SHADES), key = near.map(one => one.index + '@' + one.world.x.toFixed(2)).join(',') + '|' + shades;
  near.forEach((one, k) => {
    const strength = one.peak, c = one.colour;
    u.lampAt.value[k].set(one.world.x, one.world.y, one.world.z, one.kind);
    u.lampDown.value[k].set(one.downW.x, one.downW.y, one.downW.z, k < shades ? k : -1);
    u.lampAcross.value[k].set(one.acrossW.x, one.acrossW.y, one.acrossW.z, 0);
    u.lampPower.value[k].set(c[0] * strength, c[1] * strength, c[2] * strength, 0);
    u.lampSpot.value[k].set(one.hot, one.spill, one.layer, one.peak);
  });
  u.lampCount.value = near.length;
  if (shades && (staleNow || key !== lampKey)) {
    ghosts.visible = glass.visible = false;
    scene.overrideMaterial = shadeLook;
    for (let k = 0; k < shades; k++) {
      const one = near[k], reach = Math.min(60, Math.max(4, Math.sqrt(one.peak * u.lampScale.value / 0.003)));
      light.lampShades[k].fit(one.world, one.downW, reach);
      gl.setRenderTarget(light.lampShades[k].target); gl.render(scene, light.lampShades[k].camera);
    }
    scene.overrideMaterial = null;
    gl.setRenderTarget(null);
    ghosts.visible = glass.visible = true;
  }
  lampKey = key;
  if (on.length !== glowCount || staleNow || key !== lampKey) light.setGlows(on, height * gl.getPixelRatio() / (2 * tangent));
  glowCount = on.length;
}
/** The Lights button, and what Settings has for the light fittings and the materials. */
function showLamps() {
  const b = $('lampsButton'), count = (lampsDirty ? allLamps() : lampList).length;
  label(b, set.lamps ? 'Lights on' : 'Lights off', 'lamp');
  b.classList.toggle('on', set.lamps);
  b.title = (set.lamps ? 'The light fittings light the model' : 'The light fittings are off') + (count ? ' (' + say(count) + ' light sources from Revit' + (lampWebs ? ', ' + lampWebs + ' photometric webs' : '') + ')' : ' (none in the models on show: light fittings come with CoordScape)') + '. Click to turn them ' + (set.lamps ? 'off' : 'on') + '. Settings has how bright';
  const u = light.uniforms;
  u.lampScale.value = set.lampBright / 100 / 350;
  u.glowOn.value = set.glow; u.bumpOn.value = set.bump;
  // How dark it is: no sun and little daylight is night, when lights and glowing materials stand out.
  u.night.value = Math.min(1, Math.max(0, 1 - 0.55 * (set.sun + set.around) / 100));
  lampKey = ''; stale = true;
  redraw();
}

// ============================================================ lighting heat map and lux values (CoordScape 1.4)

// As ElumTools, DIALux and Relux show a calculation: false colours by lux with a scale beside them, lines where one band meets the next
// (isolux lines), and the lux at points of a grid, here a grid over the screen, each point kept where it lies on the model.
var luxPoints = [], luxAgain = false, luxTarget = null, luxFaceTarget = null, luxBefore = 'real';
var luxText = v => v < 0.05 ? '0' : v < 10 ? v.toFixed(1) : Math.round(v).toLocaleString('en-GB');
/** The colour of so many lux on the scale, as the heat map draws it. */
function luxRgb(E) {
  if (E < light.uniforms.luxFloor.value) return [0.34, 0.36, 0.40];
  const v = Math.max(0, luxScaleOf(E)), n = set.luxSteps;
  if (v > 1) return light.rampColour(1).map((c, k) => c + ([1, 0.85, 1][k] - c) * Math.min(0.75, (v - 1) * 2));
  return light.rampColour(n > 20 ? v : Math.min(Math.floor(v * n), n - 1) / Math.max(n - 1, 1));
}
/** Where so many lux is on the scale, 0 to 1: by ratio (as DIALux, each band so many times the one below) or evenly, as the shader has it. */
function luxScaleOf(E) { return set.luxLog ? Math.log(Math.max(E, 1e-4) / set.luxLow) / Math.log(Math.max(set.luxMax / set.luxLow, 1.01)) : E / set.luxMax; }
/** The lux at so far up the scale (0 to 1). */
function luxAtScale(t) { return set.luxLog ? set.luxLow * Math.pow(set.luxMax / set.luxLow, t) : set.luxMax * t; }
var rgbCss = c => 'rgb(' + c.map(v => Math.round(Math.min(1, v) * 255)).join(',') + ')';
/** The scale on the right, the buttons and the shader follow the settings. */
function showLux() {
  const panel = $('luxPanel');
  if (!panel || !luxText) return; // settings() runs before this part of the page has
  const u = light.uniforms, smooth = set.luxSteps > 20, n = set.luxSteps;
  u.luxMax.value = set.luxMax; u.luxSteps.value = smooth ? 0 : n; u.luxLines.value = set.luxLines; u.luxLow.value = set.luxLow; u.luxLog.value = set.luxLog;
  const map = $('luxMapButton'); label(map, 'Heat map', 'heatmap'); map.classList.toggle('on', style === 'lux');
  $('luxLog').checked = set.luxLog; $('luxLowRow').hidden = !set.luxLog;
  if (document.activeElement !== $('luxLow')) $('luxLow').value = set.luxLow;
  panel.hidden = !(style === 'lux' || style === 'real' && set.luxSpots);
  for (const id of ['luxSpotsButton', 'luxSpotsToo']) { const b = $(id); label(b, 'Lux values', 'luxdots'); b.classList.toggle('on', set.luxSpots); }
  $('luxSteps').value = n; $('luxSteps').nextElementSibling.textContent = smooth ? 'Smooth' : n;
  if (document.activeElement !== $('luxMax')) $('luxMax').value = set.luxMax;
  $('luxLines').checked = set.luxLines;
  const rows = [];
  const band = (colour, text) => { const r = make('div', 'band'); const i = make('i'); i.style.background = rgbCss(colour); r.append(i, make('span', '', text)); return r; };
  rows.push(band(luxRgb(set.luxMax * 1.5), '> ' + luxText(set.luxMax)));
  if (smooth) {
    const bar = make('div', 'bar'), i = make('i'), words = make('div');
    i.style.background = 'linear-gradient(to top, ' + light.RAMP.map(rgbCss).join(', ') + ')';
    i.style.height = '150px';
    for (let k = 4; k >= 0; k--) words.append(make('span', '', luxText(luxAtScale(k / 4))));
    bar.append(i, words); rows.push(bar);
  } else for (let k = n - 1; k >= 0; k--) rows.push(band(luxRgb(luxAtScale((k + 0.5) / n)), k === 0 && set.luxLog ? 'under ' + luxText(luxAtScale(1 / n)) : luxText(luxAtScale(k / n)) + ' – ' + luxText(luxAtScale((k + 1) / n))));
  rows.push(band([0.34, 0.36, 0.40], 'under ' + light.uniforms.luxFloor.value + ' (no light)'));
  $('luxScale').replaceChildren(...rows);
  // Turned on: placed from the view as it is now. Off: the marks go, to be placed afresh next time.
  if (set.luxSpots && !luxWasOn) luxBake = true;
  if (!set.luxSpots && luxWasOn) luxPoints = [];
  // A new spacing: placed again, on the new grid.
  if (set.luxSpots && luxWasOn && luxPoints.length && Math.abs(set.luxGap - luxSpacing) > 1e-6) luxBake = true;
  luxWasOn = set.luxSpots;
  for (const [id, value, words] of [['luxDot', set.luxDot, set.luxDot + '%'], ['luxTextSize', set.luxText, set.luxText + '%'], ['luxGap', set.luxGap, set.luxGap.toFixed(2) + ' m'],
    ['luxDotSet', set.luxDot, set.luxDot + '%'], ['luxTextSet', set.luxText, set.luxText + '%'], ['luxGapSet', set.luxGap, set.luxGap.toFixed(2) + ' m']]) {
    const input = $(id); if (!input) continue;
    input.value = value; if (input.nextElementSibling && input.nextElementSibling.tagName === 'OUTPUT') input.nextElementSibling.textContent = words;
  }
  $('luxSizes').hidden = $('luxAgainButton').hidden = !set.luxSpots;
  luxAgain = true;
  redraw();
}
/**
 * The lux on an even grid in plan, as a calculation grid in DIALux or Relux: taken once (when Lux values is turned on, or Place again is
 * pressed) and then kept where it lies. First the view is read finely, to find the level surfaces seen (floors, slabs, the tops of
 * things) and which grid squares of each are in sight; then each level is looked at from straight above, one pixel to a grid square,
 * so every value sits on the middle of its square, the same distance apart near and far, whatever the eye's angle.
 */
const LUX_MOST = 12000;
function planAxes() {
  const up = V(0, 1, 0);
  let x = liveAxes ? axisV(0) : V(1, 0, 0);
  x = x.addScaledVector(up, -x.dot(up));
  if (x.lengthSq() < 1e-6) x = V(1, 0, 0);
  x.normalize();
  return { up, x, y: V().crossVectors(up, x).normalize() };
}
function luxRead(target, faces, cam, cols, rows) {
  if (!luxTarget) luxTarget = new T.WebGLRenderTarget(cols, rows, exact); else luxTarget.setSize(cols, rows);
  if (!luxFaceTarget) luxFaceTarget = new T.WebGLRenderTarget(cols, rows, exact); else luxFaceTarget.setSize(cols, rows);
  scene.overrideMaterial = luxSpotLook;
  gl.setRenderTarget(luxTarget); gl.setClearColor(0, 0); gl.clear(); gl.render(scene, cam);
  scene.overrideMaterial = luxFaceLook;
  gl.setRenderTarget(luxFaceTarget); gl.clear(); gl.render(scene, cam);
  gl.setRenderTarget(null); scene.overrideMaterial = null;
  gl.readRenderTargetPixels(luxTarget, 0, 0, cols, rows, target);
  gl.readRenderTargetPixels(luxFaceTarget, 0, 0, cols, rows, faces);
}
function sampleLux() {
  luxBake = false;
  if (!set.luxSpots || !(style === 'lux' || style === 'real') || !total) { luxStats(); return; }
  const wasGhosts = ghosts.visible, wasGlass = glass.visible, wasClear = gl.getClearColor(new T.Color()), wasAlpha = gl.getClearAlpha();
  ghosts.visible = glass.visible = false;
  const { up, x, y } = planAxes(), gap = set.luxGap, started = performance.now();
  // What is seen, finely: the level surfaces, by height, and the grid squares of each in sight.
  const cols = Math.max(2, Math.ceil(width / 5)), rows = Math.max(2, Math.ceil(height / 5));
  let px = new Float32Array(cols * rows * 4), faces = new Float32Array(cols * rows * 4);
  luxRead(px, faces, camera(), cols, rows);
  const levels = new Map();
  for (let a = 0; a < px.length; a += 4) {
    if (px[a + 3] < 0.5 || faces[a + 3] < 0.5) continue;
    const n = V(faces[a], faces[a + 1], faces[a + 2]);
    if (n.lengthSq() < 0.5 || n.normalize().dot(up) < 0.7) continue;
    const at = V(px[a], px[a + 1], px[a + 2]), key = Math.round(at.dot(up) / 0.25);
    let level = levels.get(key);
    if (!level) levels.set(key, level = { seen: 0, height: 0, squares: new Set() });
    level.seen++; level.height += at.dot(up);
    level.squares.add(Math.floor(at.dot(x) / gap) + ',' + Math.floor(at.dot(y) / gap));
  }
  luxPoints = [];
  const most = Math.max(...[...levels.values()].map(l => l.seen), 0);
  // Each level seen well enough, looked at from just above it: what lies within half a metre of it, one pixel to a square.
  for (const level of [...levels.values()].filter(l => l.seen >= Math.max(20, most * 0.03)).sort((p, q) => q.seen - p.seen).slice(0, 6)) {
    const h = level.height / level.seen, near = new Set();
    let i0 = Infinity, i1 = -Infinity, j0 = Infinity, j1 = -Infinity;
    for (const square of level.squares) {
      const [i, j] = square.split(',').map(Number);
      for (let di = -1; di <= 1; di++) for (let dj = -1; dj <= 1; dj++) near.add((i + di) + ',' + (j + dj));
      i0 = Math.min(i0, i - 1); i1 = Math.max(i1, i + 1); j0 = Math.min(j0, j - 1); j1 = Math.max(j1, j + 1);
    }
    const nc = Math.min(2048, i1 - i0 + 1), nr = Math.min(2048, j1 - j0 + 1);
    const cx = (i0 + nc / 2) * gap, cy = (j0 + nr / 2) * gap;
    const cam = new T.OrthographicCamera(-nc * gap / 2, nc * gap / 2, nr * gap / 2, -nr * gap / 2, 0.001, 1.0);
    cam.position.copy(V().addScaledVector(x, cx).addScaledVector(y, cy).addScaledVector(up, h + 0.5));
    cam.up.copy(y); cam.lookAt(cam.position.clone().sub(up)); cam.updateMatrixWorld(); cam.updateProjectionMatrix();
    px = new Float32Array(nc * nr * 4); faces = new Float32Array(nc * nr * 4);
    luxRead(px, faces, cam, nc, nr);
    for (let r = 0; r < nr; r++) for (let c = 0; c < nc; c++) {
      const a = (r * nc + c) * 4;
      if (px[a + 3] < 0.5 || !near.has((i0 + c) + ',' + (j0 + r))) continue;
      const n = V(faces[a], faces[a + 1], faces[a + 2]);
      if (faces[a + 3] < 0.5 || n.lengthSq() < 0.5 || n.normalize().dot(up) < 0.7) continue;
      luxPoints.push({ at: V(px[a], px[a + 1], px[a + 2]), lux: px[a + 3] - 1, n });
    }
  }
  gl.setClearColor(wasClear, wasAlpha);
  ghosts.visible = wasGhosts; glass.visible = wasGlass;
  if (luxPoints.length > LUX_MOST) { luxCut = luxPoints.length; luxPoints = luxPoints.slice(0, LUX_MOST); } else luxCut = 0;
  luxSpacing = gap;
  note('lux values: ' + luxPoints.length + ' points ' + gap + ' m apart on ' + Math.min(6, levels.size) + ' levels in ' + Math.round(performance.now() - started) + ' ms' + (luxCut ? ' (' + luxCut + ' found, cut down)' : ''));
  luxStats();
  buildLuxMarks();
}
var luxCut = 0;/** Average, least, most and uniformity (least over average) of the points with light, as a calculation summary has them. */
function luxStats() {
  const lit = luxPoints.filter(p => p.lux >= light.uniforms.luxFloor.value).map(p => p.lux);
  if (!lit.length) { $('luxStats').textContent = set.luxSpots ? (luxPoints.length ? 'No light on the points.' : 'No floor or other level surface in view: lux values go on a grid in plan, over what faces up.') : 'Lux values: the lux at points over what is seen, with average, least, most and uniformity.'; return; }
  const sum = lit.reduce((a, b) => a + b, 0), avg = sum / lit.length, least = Math.min(...lit), most = Math.max(...lit);
  $('luxStats').replaceChildren(...[['Average', luxText(avg) + ' lx'], ['Least', luxText(least) + ' lx'], ['Most', luxText(most) + ' lx'], ['Uniformity (least/avg)', (least / avg).toFixed(2)], ['Points lit', lit.length + ' of ' + luxPoints.length + (luxCut ? ' (of ' + luxCut + ': spacing too fine)' : '')], ['Grid', luxSpacing.toFixed(2) + ' m in plan']]
    .map(([k, v]) => { const r = make('div'); r.append(make('span', '', k + ': '), make('b', '', v)); return r; }));
}
// The marks: a coloured disc lying on the surface with a dark rim, and its lux printed on the surface beside it, as Relux and DIALux print
// values on a calculation surface. On floors, ceilings and other level faces the text runs along Revit's X, read as in plan; on walls and
// other upright faces it runs along the face, upright. All in one draw for the discs and one for the text (a sheet of every number).
const luxScene = new T.Scene(), luxMarks = new T.Group();
luxScene.add(luxMarks);
var luxSpacing = 1, luxBake = false, luxWasOn = false;
const LUX_CELL = [128, 32], LUX_SHEET = 2048;
function buildLuxMarks() {
  luxAgain = false;
  for (const m of luxMarks.children) { m.geometry.dispose(); if (m.material.map) m.material.map.dispose(); m.material.dispose(); }
  luxMarks.clear();
  if (!luxPoints.length) return;
  const r = luxSpacing * 0.09 * set.luxDot / 100, h = luxSpacing * 0.16 * set.luxText / 100, lift = Math.max(0.002, r * 0.04);
  const { up: zAxis, x: xAxis } = planAxes();
  const SEG = 16, disc = [], colours = [], sheet = document.createElement('canvas');
  sheet.width = sheet.height = LUX_SHEET;
  const pen = sheet.getContext('2d'), across = Math.floor(LUX_SHEET / LUX_CELL[0]), room = across * Math.floor(LUX_SHEET / LUX_CELL[1]);
  pen.font = '700 24px system-ui, sans-serif'; pen.textBaseline = 'middle'; pen.lineJoin = 'round';
  // One square of the sheet for each number written: the same number on many points shares it.
  const cells = new Map();
  const cellOf = text => {
    if (cells.has(text)) return cells.get(text);
    if (cells.size >= room) return -1;
    const k = cells.size, cx = (k % across) * LUX_CELL[0], cy = Math.floor(k / across) * LUX_CELL[1];
    pen.lineWidth = 6; pen.strokeStyle = 'rgba(0,0,0,0.8)'; pen.strokeText(text, cx + 5, cy + LUX_CELL[1] / 2);
    pen.fillStyle = '#fff'; pen.fillText(text, cx + 5, cy + LUX_CELL[1] / 2);
    cells.set(text, k);
    return k;
  };
  const words = [], wordUv = [];
  const rim = new T.Color().setRGB(0.05, 0.05, 0.06, T.SRGBColorSpace);
  const ring = []; for (let s = 0; s <= SEG; s++) ring.push([Math.cos(s / SEG * Math.PI * 2), Math.sin(s / SEG * Math.PI * 2)]);
  for (const p of luxPoints) {
    const n = p.n || zAxis;
    // Along the face: Revit's X on a level face (its Y then up the text, as in plan); on an upright face, level along it and upright.
    let right, upward;
    if (Math.abs(n.dot(zAxis)) > 0.7) { right = xAxis.clone().addScaledVector(n, -xAxis.dot(n)).normalize(); upward = V().crossVectors(n, right).normalize(); }
    else { upward = zAxis.clone().addScaledVector(n, -zAxis.dot(n)).normalize(); right = V().crossVectors(upward, n).normalize(); }
    const colour = new T.Color().setRGB(...luxRgb(p.lux).map(v => Math.min(1, v)), T.SRGBColorSpace);
    // The rim, then the disc a little over it.
    for (const [size, c, above] of [[r, rim, lift], [r * 0.8, colour, lift * 2]]) {
      const mx = p.at.x + n.x * above, my = p.at.y + n.y * above, mz = p.at.z + n.z * above;
      const ex = (k, w) => [mx + right.x * ring[k][0] * w + upward.x * ring[k][1] * w, my + right.y * ring[k][0] * w + upward.y * ring[k][1] * w, mz + right.z * ring[k][0] * w + upward.z * ring[k][1] * w];
      for (let s = 0; s < SEG; s++) {
        disc.push(mx, my, mz, ...ex(s, size), ...ex(s + 1, size));
        for (let v = 0; v < 3; v++) colours.push(c.r, c.g, c.b);
      }
    }
    const k = cellOf(luxText(p.lux));
    if (k < 0) continue;
    // A quad for its number on the face, to the right of the disc.
    const cx = (k % across) * LUX_CELL[0], cy = Math.floor(k / across) * LUX_CELL[1];
    const w = h * LUX_CELL[0] / LUX_CELL[1], o = p.at.clone().addScaledVector(n, lift * 3).addScaledVector(right, r * 1.15).addScaledVector(upward, -h / 2);
    const c0 = o, c1 = o.clone().addScaledVector(right, w), c2 = c1.clone().addScaledVector(upward, h), c3 = o.clone().addScaledVector(upward, h);
    words.push(...c0.toArray(), ...c1.toArray(), ...c2.toArray(), ...c0.toArray(), ...c2.toArray(), ...c3.toArray());
    const u0 = cx / LUX_SHEET, u1 = (cx + LUX_CELL[0]) / LUX_SHEET, v0 = 1 - (cy + LUX_CELL[1]) / LUX_SHEET, v1 = 1 - cy / LUX_SHEET;
    wordUv.push(u0, v0, u1, v0, u1, v1, u0, v0, u1, v1, u0, v1);
  }
  const flat = { side: T.DoubleSide, polygonOffset: true, polygonOffsetFactor: -2, polygonOffsetUnits: -4, toneMapped: false };
  const g = new T.BufferGeometry();
  g.setAttribute('position', new T.Float32BufferAttribute(disc, 3)); g.setAttribute('color', new T.Float32BufferAttribute(colours, 3));
  const discs = new T.Mesh(g, new T.MeshBasicMaterial({ vertexColors: true, ...flat }));
  discs.name = 'lux discs'; discs.frustumCulled = false;
  luxMarks.add(discs);
  if (words.length) {
    const texture = new T.CanvasTexture(sheet);
    texture.colorSpace = T.SRGBColorSpace; texture.anisotropy = gl.capabilities.getMaxAnisotropy(); texture.generateMipmaps = true; texture.minFilter = T.LinearMipmapLinearFilter;
    const wg = new T.BufferGeometry();
    wg.setAttribute('position', new T.Float32BufferAttribute(words, 3)); wg.setAttribute('uv', new T.Float32BufferAttribute(wordUv, 2));
    const labels = new T.Mesh(wg, new T.MeshBasicMaterial({ map: texture, transparent: true, depthWrite: false, ...flat, polygonOffsetFactor: -3, polygonOffsetUnits: -6 }));
    labels.name = 'lux numbers'; labels.frustumCulled = false; labels.renderOrder = 1;
    luxMarks.add(labels);
  }
  redraw();
}/** The marks over the drawn model, hidden by what is in front of them. */
function drawLuxMarks(c) {
  if (!luxMarks.children.length || !set.luxSpots || !(style === 'lux' || style === 'real')) return;
  gl.autoClear = false; gl.render(luxScene, c); gl.autoClear = true;
}
/** The SVG dots of before (CoordScape 1.6) are gone: the marks are in the model's space. */
function luxDots() { return ''; }
$('luxAgainButton').onclick = () => { luxBake = true; redraw(); };
$('luxDot').oninput = $('luxDotSet').oninput = e => settings({ luxDot: +e.target.value });
$('luxTextSize').oninput = $('luxTextSet').oninput = e => settings({ luxText: +e.target.value });
// The spacing is taken when the slider is let go: placing again takes a moment.
$('luxGap').oninput = $('luxGapSet').oninput = e => { e.target.nextElementSibling.textContent = (+e.target.value).toFixed(2) + ' m'; };
$('luxGap').onchange = $('luxGapSet').onchange = e => settings({ luxGap: +e.target.value });$('luxSteps').oninput = () => settings({ luxSteps: +$('luxSteps').value });
$('luxMax').onchange = () => settings({ luxMax: +$('luxMax').value });
$('luxLines').onchange = () => settings({ luxLines: $('luxLines').checked });
$('luxSpotsButton').onclick = $('luxSpotsToo').onclick = () => settings({ luxSpots: !set.luxSpots });
$('luxLog').onchange = () => settings({ luxLog: $('luxLog').checked });
$('luxLow').onchange = () => settings({ luxLow: +$('luxLow').value });
// The heat map on the surfaces, from Realistic and back: the lux in false colours over everything seen, no dots unless Lux values is on.
$('luxMapButton').onclick = () => { if (style === 'lux') setStyle(luxBefore === 'lux' ? 'real' : luxBefore); else { luxBefore = style; setStyle('lux'); } };

// ============================================================ the debug report

function debugReport() {
  const state = viewer.state;
  tell({
    type: 'debug', page: JSON.stringify(state), settings: JSON.stringify(set), selected: [...sel].slice(0, 30).map(i => cell(i, CATEGORY) + ' ' + cell(i, ID) + ' ' + (cell(i, NAME) || '')),
    camera: 'eye ' + eye.position.toArray().map(v => v.toFixed(3)).join(' ') + ', ahead ' + ahead().toArray().map(v => v.toFixed(3)).join(' ') + ', fov ' + eye.fov + (parallel ? ', parallel' : ''),
    mode: mode + (tool ? ', tool ' + tool : '') + ', speed ' + set.speed + ', live ' + liveOn + ', can [' + can + '], waiting ' + waiting + ', revit camera ' + JSON.stringify(camera_),
    lights: say(lampList.length) + ' light sources, ' + lampWebs + ' webs, lights ' + (set.lamps ? 'on' : 'off') + ', in use ' + light.uniforms.lampCount.value + ', night ' + light.uniforms.night.value.toFixed(2),
    materials: [...models.values()].map(m => m.name + ': ' + (m.finish ? m.finish.pictures + ' pictures, ' + m.finish.bumps + ' bump maps, ' + m.finish.glows + ' glowing, ' + m.finish.mirrors + ' with reflectivity' : 'plain colours')).join('; '),
    card: card.name + (card.soft ? ' (software)' : ''), cores: (navigator.hardwareConcurrency || '?') + ' (' + SPARE + ' reading models ahead)', memory: (navigator.deviceMemory || '?') + ' GB or more', size: width + ' x ' + height + ' at ' + devicePixelRatio, log: pageLog.slice(-120),
  });
}

// ============================================================ Clash Analysis (CoordScape 1.9)

// Rulesets as Navisworks' Clash Detective, Dalux and Revizto keep them: each a named list of tests, set A against set B, hard (the two run
// into each other by more than the tolerance) or clearance (nearer than the clearance), with what to leave out (pairs of the same category,
// family or model). Rulesets are kept here between sessions and can be saved to a file and opened elsewhere; the one marked master is what
// Run master runs. Each clash keeps its status from one run to the next, as Navisworks has it: New, Active (found again), Reviewed,
// Approved, and Resolved once a run no longer finds it.
const STATUSES = ['New', 'Active', 'Reviewed', 'Approved', 'Resolved'];
const IGNORES = [['cat', 'Same category'], ['fam', 'Same family'], ['model', 'Same model'], ['level', 'Same level']];
const MECH = ['Ducts', 'Duct Fittings', 'Duct Accessories', 'Flex Ducts', 'Air Terminals', 'Mechanical Equipment', 'Pipes', 'Pipe Fittings', 'Pipe Accessories', 'Flex Pipes', 'Plumbing Fixtures', 'Sprinklers'];
const ELEC = ['Cable Trays', 'Cable Tray Fittings', 'Conduits', 'Conduit Fittings', 'Electrical Equipment', 'Lighting Fixtures'];
const STRUCT = ['Structural Framing', 'Structural Columns', 'Structural Foundations', 'Floors', 'Walls', 'Roofs', 'Ceilings', 'Stairs'];
let clash = { sets: [], current: '' }, clashFound = [], clashOn = -1, clashWorker = null, clashTab = 'rules', clashRan = null, clashView = null;
// Each clash rated as it is reviewed (CoordScape 1.10): green, amber or red, with the number keys 1, 2 and 3 (0 takes it off).
const RATES = { g: 'Green', a: 'Amber', r: 'Red' }, RATE_KEYS = { 1: 'g', 2: 'a', 3: 'r' };
const ratesOf = id => { try { return JSON.parse(localStorage.getItem('clashRate.' + id) || '{}'); } catch { return {}; } };
const uid = () => Math.random().toString(36).slice(2, 10);
const anySet = () => ({ models: [], cats: [], text: '', filters: [] });
const newTest = (name, a, b, kind = 'hard', more = {}) => ({ id: uid(), name, on: true, kind, tolerance: 10, clearance: 50, a: { ...anySet(), cats: a || [] }, b: { ...anySet(), cats: b || [] }, ignore: ['fam'], ...more });
/** The rulesets to start from: building services against structure and each other, as a coordination plan usually has them. */
const TEMPLATE = () => ({ id: uid(), name: 'MEP coordination', master: false, tests: [
  newTest('Mechanical vs structure', MECH, STRUCT), newTest('Electrical vs structure', ELEC, STRUCT), newTest('Electrical vs mechanical', ELEC, MECH),
  newTest('Mechanical vs mechanical', MECH, MECH, 'hard', { ignore: ['fam'] }), newTest('Clearance: containment to services', ELEC.slice(0, 2), MECH, 'clearance', { clearance: 50 }),
] });
function clashLoad() {
  try { const kept = JSON.parse(localStorage.getItem('clashRulesets') || 'null'); if (kept && Array.isArray(kept.sets)) clash = kept; } catch { /* none */ }
  if (!clash.sets.length) { const t = TEMPLATE(); t.master = true; clash = { sets: [t], current: t.id }; }
  if (!clash.sets.some(s => s.id === clash.current)) clash.current = clash.sets[0].id;
  // The filter library (CoordScape 1.11): a few to start from, once.
  if (!Array.isArray(clash.filters)) clash.filters = [];
  if (!clash.seeded) { for (const f of STARTERS()) if (!clash.filters.some(x => x.name === f.name)) clash.filters.push(f); clash.seeded = true; clashSave(); }
}
function clashSave() { try { localStorage.setItem('clashRulesets', JSON.stringify(clash)); } catch { hint('The rulesets could not be kept: save them to a file.'); } }
const ruleset = () => clash.sets.find(s => s.id === clash.current);
const statusesOf = id => { try { return JSON.parse(localStorage.getItem('clashStatus.' + id) || '{}'); } catch { return {}; } };
const keepStatuses = (id, map) => { try { localStorage.setItem('clashStatus.' + id, JSON.stringify(map)); } catch { /* not kept */ } };
const keyOfElement = i => home[i] ? (home[i].group || home[i].key) + '|' + cell(i, ID) : '';

function openClash(open) {
  const was = !$('clashPanel').hidden;
  $('clashPanel').hidden = !open;
  $('clashButton').classList.toggle('on', open);
  if (open) {
    if (!clash.sets.length) clashLoad();
    if (!was) clashView = { p: eye.position.clone(), q: eye.quaternion.clone(), r: reach };
    showRulesets(); showClashes(); showFilters();
  } else if (was) {
    // Closed (CoordScape 1.10): the view as it was before, the clashes' isolating and selection gone.
    const looked = clashOn >= 0;
    clashOn = -1;
    if (looked) { solo.clear(); chosen.clear(); isolate(false); pick(-1); }
    if (looked && clashView) glide = { at: performance.now(), p0: eye.position.clone(), q0: eye.quaternion.clone(), r0: reach, p1: clashView.p, q1: clashView.q, r1: clashView.r };
    clashView = null;
  }
  redraw();
}
function clashTabTo(tab) {
  clashTab = tab;
  for (const b of document.querySelectorAll('[data-ctab]')) b.classList.toggle('on', b.dataset.ctab === tab);
  $('clashRules').hidden = tab !== 'rules'; $('clashResults').hidden = tab !== 'results'; $('clashFilters').hidden = tab !== 'filters';
  if (tab === 'filters') showFilters();
}
/** What the models hold: their names and categories, for the sets to choose from. */
function clashChoices() {
  const cats = new Set(), names = new Set();
  each(i => { cats.add(cell(i, CATEGORY)); names.add(home[i].group ? 'Live model' : home[i].name); });
  return { cats: [...cats].filter(Boolean).sort(), models: [...names].sort() };
}
function showRulesets() {
  const s = ruleset();
  $('ruleSet').replaceChildren(...clash.sets.map(one => { const o = make('option', '', (one.master ? '\u2605 ' : '') + one.name); o.value = one.id; return o; }));
  $('ruleSet').value = clash.current;
  const choices = clashChoices();
  $('ruleTests').replaceChildren(...(s ? s.tests.map(t => testCard(s, t, choices)) : []));
  if (s && !s.tests.length) $('ruleTests').append(make('div', 'small', 'No tests yet: Add a test.'));
  $('ruleNote').value = s && s.note || '';
  const anyOn = !!s && s.tests.some(t => t.on);
  $('testsAll').textContent = anyOn ? 'Untick all' : 'Tick all';
  $('testsAll').title = anyOn ? 'Untick every test of this ruleset: tick the ones to run' : 'Tick every test of this ruleset';
}
/** What a test does, in one line, for its folded card. */
function testSummary(t) {
  const side = one => ((one.filters || []).length ? one.filters.map(id => (filterById(id) || { name: '?' }).name).join(' or ') + (one.cats.length ? ' in ' : '') : '') + (one.cats.length ? (one.cats.length > 2 ? one.cats.slice(0, 2).join(', ') + ' +' + (one.cats.length - 2) : one.cats.join(', ')) : ((one.filters || []).length ? '' : 'Everything')) + (one.models.length ? ' in ' + one.models[0] : '') + (one.text ? ' "' + one.text + '"' : '');
  return (t.kind === 'hard' ? 'Hard, ' + t.tolerance + ' mm' : 'Clearance ' + t.clearance + ' mm') + ' · ' + side(t.a) + ' vs ' + side(t.b);
}
function testCard(s, t, choices) {
  // Folded (CoordScape 1.10): a short card with its name, what it does and its description; a click opens it to change.
  const card = make('div', 'ctest' + (t.on ? '' : ' off') + (t.open ? ' open' : '')), changed = () => { clashSave(); card.classList.toggle('off', !t.on); sum.textContent = testSummary(t); $('testsAll').textContent = s.tests.some(x => x.on) ? 'Untick all' : 'Tick all'; };
  const on = make('input', ''); on.type = 'checkbox'; on.checked = t.on; on.title = 'Run this test'; on.onchange = () => { t.on = on.checked; changed(); };
  const name = make('input', ''); name.type = 'text'; name.value = t.name; name.spellcheck = false; name.onchange = () => { t.name = name.value.trim() || 'Test'; changed(); title.textContent = t.name; };
  const title = make('b', 'title', t.name, 'Click to open the test');
  const fold = make('button', 'plain fold', t.open ? '\u25BE' : '\u25B8', t.open ? 'Fold it' : 'Open it to change');
  const flip = () => { t.open = !t.open; clashSave(); showRulesets(); };
  fold.onclick = flip; title.onclick = flip;
  const del = make('button', 'plain', '\u2715', 'Take this test out'); del.onclick = () => { if (!confirm('Take the test ' + t.name + ' out of ' + s.name + '?')) return; s.tests = s.tests.filter(one => one !== t); clashSave(); showRulesets(); };
  const top = make('div', 'top'); top.append(on, t.open ? name : title, fold, del);
  const sum = make('div', 'sum', testSummary(t));
  const note = make('textarea', 'note'); note.rows = 2; note.placeholder = 'Description: what this test is for'; note.value = t.note || ''; note.spellcheck = true;
  note.onchange = () => { t.note = note.value.trim(); changed(); };
  note.onkeydown = e => e.stopPropagation();
  if (!t.open) { card.append(top, sum); if (t.note) card.append(make('div', 'desc', t.note)); card.onclick = e => { if (e.target === card || e.target === sum || e.target.classList.contains('desc')) flip(); }; return card; }
  const kind = make('select', ''); for (const [v, text] of [['hard', 'Hard'], ['clearance', 'Clearance']]) { const o = make('option', '', text); o.value = v; kind.append(o); }
  kind.value = t.kind; kind.title = 'Hard: they run into each other. Clearance: nearer than the clearance, or running into each other';
  const num = (key, tip) => { const n = make('input', ''); n.type = 'number'; n.min = 0; n.step = 1; n.value = t[key]; n.title = tip; n.onchange = () => { t[key] = Math.max(0, +n.value || 0); changed(); }; return n; };
  const tol = num('tolerance', 'Tolerance: how far they must run into each other, mm, to count (smaller is left out)'), gap = num('clearance', 'Clearance: how near they may come, mm');
  const row = make('div', 'row');
  const shownRow = () => { row.replaceChildren(kind, make('span', 'small', t.kind === 'hard' ? 'Tolerance' : 'Clearance'), t.kind === 'hard' ? tol : gap, make('span', 'small', 'mm')); };
  kind.onchange = () => { t.kind = kind.value; changed(); shownRow(); };
  shownRow();
  const setBox = (which, label) => {
    const one = t[which], box = make('div', 'set ' + which), head = make('b', '', label);
    const cats = make('select', ''); cats.multiple = true; cats.title = 'Categories (Ctrl + click for several). None chosen: every category';
    for (const c of [...new Set([...choices.cats, ...one.cats])].sort()) { const o = make('option', '', c); o.value = c; o.selected = one.cats.includes(c); cats.append(o); }
    cats.onchange = () => { one.cats = [...cats.selectedOptions].map(o => o.value); changed(); };
    // A search over the categories (CoordScape 1.10): only those with the words are listed; those chosen stay chosen.
    const narrow = make('input', 'catFind'); narrow.type = 'search'; narrow.placeholder = 'Search categories'; narrow.spellcheck = false;
    narrow.oninput = () => { const w = narrow.value.trim().toLowerCase(); for (const o of cats.options) o.hidden = !!w && !o.value.toLowerCase().includes(w) && !o.selected; };
    narrow.onkeydown = e => e.stopPropagation();
    const mods = make('select', ''); mods.title = 'Which model';
    for (const m of ['', ...new Set([...choices.models, ...one.models])]) { const o = make('option', '', m || 'Every model'); o.value = m; mods.append(o); }
    mods.value = one.models[0] || ''; mods.onchange = () => { one.models = mods.value ? [mods.value] : []; changed(); };
    const text = make('input', ''); text.type = 'search'; text.placeholder = 'Family or type has...'; text.value = one.text; text.spellcheck = false;
    text.title = 'Only those whose family, type or name has these words (several: any of them, separated by commas)';
    text.onchange = () => { one.text = text.value.trim(); changed(); };
    // Filters from the library (CoordScape 1.11): an element in any of those chosen is in the set; the rest narrows it further.
    const fsel = make('select', 'filtersPick'); fsel.multiple = true;
    fsel.title = 'Filters from the library (Ctrl + click for several): an element in any of them is in the set. Model, categories and words below narrow it further. Make filters in the Filters tab';
    for (const f of clash.filters || []) { const o = make('option', '', f.name); o.value = f.id; o.selected = (one.filters || []).includes(f.id); o.title = filterSummary(f); fsel.append(o); }
    fsel.onchange = () => { one.filters = [...fsel.selectedOptions].map(o => o.value); changed(); };
    narrow.placeholder = 'Search filters and categories';
    const narrowCats = narrow.oninput;
    narrow.oninput = () => { narrowCats(); const w = narrow.value.trim().toLowerCase(); for (const o of fsel.options) o.hidden = !!w && !o.textContent.toLowerCase().includes(w) && !o.selected; };
    box.append(head, narrow, make('span', 'small', 'Filters'), fsel, make('span', 'small', 'or categories, model, words'), mods, cats, text);
    return box;
  };
  const sets = make('div', 'sets'); sets.append(setBox('a', 'SET A'), setBox('b', 'SET B'));
  const ign = make('div', 'ign'); ign.append(make('span', '', 'Leave out:'));
  for (const [k, text] of IGNORES) { const l = make('label', ''), c = make('input', ''); c.type = 'checkbox'; c.checked = (t.ignore || []).includes(k); c.onchange = () => { t.ignore = IGNORES.map(x => x[0]).filter(x => x === k ? c.checked : (t.ignore || []).includes(x)); changed(); }; l.append(c, ' ' + text); ign.append(l); }
  card.append(top, note, row, sets, ign);
  return card;
}
// ============================================================ Clash filters (CoordScape 1.11)

// Filters as Revit has them: categories, then rules on what the elements carry (field, operator, value), all of them or any. Kept in a library
// with the rulesets (this computer, every project), used as set A and set B of a test (an element in any of the filters chosen is in the set),
// and brought in from Excel or sent to it in bulk with the rulesets: one workbook, a sheet of filters (a row per rule) and one of rulesets
// (a row per test).
const SYSTYPE = 9, SYSNAME = 10, SYSCLASS = 11, WORKSET = 12, MARK = 13, COMMENTS = 14;
const fact = (i, c) => { const m = home[i], col = m && m.columns && m.columns[c]; return col ? String(col[i - m.first] || '') : ''; };
const FIELDS = [
  ['cat', 'Category', i => fact(i, CATEGORY)], ['fam', 'Family', i => fact(i, FAMILY)], ['type', 'Type', i => fact(i, TYPE)],
  ['famtype', 'Family and type', i => fact(i, FAMILY) + ': ' + fact(i, TYPE)], ['name', 'Name', i => fact(i, NAME)], ['level', 'Level', i => fact(i, LEVEL)],
  ['systype', 'System Type', i => fact(i, SYSTYPE)], ['sysname', 'System Name', i => fact(i, SYSNAME)], ['sysclass', 'System Classification', i => fact(i, SYSCLASS)],
  ['workset', 'Workset', i => fact(i, WORKSET)], ['mark', 'Mark', i => fact(i, MARK)], ['comments', 'Comments', i => fact(i, COMMENTS)],
  ['ifc', 'IFC class', i => fact(i, CLASS)], ['model', 'Model', i => home[i].group ? 'Live model' : home[i].name], ['id', 'Element id', i => fact(i, ID)],
];
const OPS = [['eq', 'equals'], ['ne', 'does not equal'], ['has', 'contains'], ['hasnt', 'does not contain'], ['starts', 'begins with'], ['nstarts', 'does not begin with'],
  ['ends', 'ends with'], ['nends', 'does not end with'], ['gt', 'is greater than'], ['ge', 'is greater than or equal to'], ['lt', 'is less than'], ['le', 'is less than or equal to'],
  ['set', 'has a value'], ['unset', 'has no value']];
const OP_WORDS = { '=': 'eq', '==': 'eq', '!=': 'ne', '<>': 'ne', '>': 'gt', '>=': 'ge', '<': 'lt', '<=': 'le', 'contains': 'has', 'does not contain': 'hasnt', 'not contains': 'hasnt', 'begins with': 'starts', 'starts with': 'starts', 'ends with': 'ends', 'equals': 'eq', 'is equal to': 'eq', 'does not equal': 'ne', 'is not equal to': 'ne', 'has a value': 'set', 'has no value': 'unset' };
const fieldOf = word => { const w = String(word || '').trim().toLowerCase(); const f = FIELDS.find(x => x[0] === w || x[1].toLowerCase() === w); return f ? f[0] : ''; };
const opOf = word => { const w = String(word || '').trim().toLowerCase(); const o = OPS.find(x => x[0] === w || x[1] === w); return o ? o[0] : OP_WORDS[w] || ''; };
const newFilter = (name, cats = [], rules = [], more = {}) => ({ id: uid(), name, note: '', cats, match: 'all', rules, ...more });
const STARTERS = () => [newFilter('Pipework', ['Pipes', 'Pipe Fittings', 'Pipe Accessories', 'Flex Pipes']), newFilter('Ductwork', ['Ducts', 'Duct Fittings', 'Duct Accessories', 'Flex Ducts', 'Air Terminals']),
  newFilter('Containment', ['Cable Trays', 'Cable Tray Fittings', 'Conduits', 'Conduit Fittings']), newFilter('Structure', STRUCT.slice(0, 3)),
  newFilter('Domestic water pipes', ['Pipes', 'Pipe Fittings'], [{ field: 'sysclass', op: 'has', value: 'Domestic' }])];
/** A filter made ready to try on many elements: its rules' values in lower case, and as numbers. */
function compiled(f) {
  const cats = new Set((f.cats || []).map(c => c.toLowerCase()));
  const rules = (f.rules || []).filter(r => r.field && r.op).map(r => ({ get: (FIELDS.find(x => x[0] === r.field) || [])[2], op: r.op, v: String(r.value ?? '').trim().toLowerCase(), n: parseFloat(r.value) }));
  return { cats, rules: rules.filter(r => r.get), any: f.match === 'any' };
}
function ruleHolds(r, i) {
  const raw = r.get(i), s = raw.toLowerCase();
  switch (r.op) {
    case 'eq': return s === r.v; case 'ne': return s !== r.v; case 'has': return s.includes(r.v); case 'hasnt': return !s.includes(r.v);
    case 'starts': return s.startsWith(r.v); case 'nstarts': return !s.startsWith(r.v); case 'ends': return s.endsWith(r.v); case 'nends': return !s.endsWith(r.v);
    case 'set': return s.length > 0; case 'unset': return s.length === 0;
    default: {
      const n = parseFloat(raw), cmp = isFinite(n) && isFinite(r.n) ? n - r.n : s.localeCompare(r.v, undefined, { numeric: true });
      return r.op === 'gt' ? cmp > 0 : r.op === 'ge' ? cmp >= 0 : r.op === 'lt' ? cmp < 0 : cmp <= 0;
    }
  }
}
function filterHas(c, i) {
  if (c.cats.size && !c.cats.has(fact(i, CATEGORY).toLowerCase())) return false;
  if (!c.rules.length) return true;
  return c.any ? c.rules.some(r => ruleHolds(r, i)) : c.rules.every(r => ruleHolds(r, i));
}
/** The elements a filter takes in (those on show, or all). */
function filterMembers(f, onlyShown) { const c = compiled(f), out = []; each(i => { if ((!onlyShown || shown(i)) && filterHas(c, i)) out.push(i); }); return out; }
const filterById = id => (clash.filters || []).find(f => f.id === id);
function filterSummary(f) {
  const cats = f.cats.length ? (f.cats.length > 3 ? f.cats.slice(0, 3).join(', ') + ' +' + (f.cats.length - 3) : f.cats.join(', ')) : 'Every category';
  const rules = (f.rules || []).filter(r => r.field).map(r => (FIELDS.find(x => x[0] === r.field) || ['', r.field])[1] + ' ' + (OPS.find(x => x[0] === r.op) || ['', r.op])[1] + (r.op === 'set' || r.op === 'unset' ? '' : ' "' + r.value + '"'));
  return cats + (rules.length ? ' · ' + rules.join(f.match === 'any' ? ' or ' : ' and ') : '');
}
function showFilters() {
  const list = clash.filters || [], words = $('filterFind').value.trim().toLowerCase();
  const fits = f => !words || (f.name + ' ' + (f.note || '') + ' ' + filterSummary(f)).toLowerCase().includes(words);
  $('filterList').replaceChildren(...list.filter(fits).map(filterCard));
  if (!list.length) $('filterList').append(make('div', 'small', 'No filters yet: New filter, or Library, Import from Excel.'));
  $('filterCount').textContent = list.length ? '(' + list.length + ')' : '';
}
function filterCard(f) {
  const card = make('div', 'ctest cfilter' + (f.open ? ' open' : '')), save = () => { clashSave(); sum.textContent = filterSummary(f); counted(); };
  const count = make('span', 'fcount'), counted = () => { count.textContent = total ? say(filterMembers(f).length) : ''; count.title = 'Elements in the models open now that the filter takes in'; };
  const title = make('b', 'title', f.name, 'Click to open the filter'), fold = make('button', 'plain fold', f.open ? '\u25BE' : '\u25B8', f.open ? 'Fold it' : 'Open it to change');
  const flip = () => { f.open = !f.open; clashSave(); showFilters(); };
  fold.onclick = flip; title.onclick = flip;
  const look = make('button', 'plain look', '\u25CE', 'Isolate what it takes in, in the view'); look.onclick = e => { e.stopPropagation(); const l = filterMembers(f); if (!l.length) { hint('The filter ' + f.name + ' takes in nothing here.'); return; } chosen.clear(); solo = new Set(l); isolate(false); pick(-1); hint(f.name + ': ' + say(l.length) + ' elements isolated.'); redraw(); };
  const del = make('button', 'plain', '\u2715', 'Delete this filter'); del.onclick = e => { e.stopPropagation(); if (!confirm('Delete the filter ' + f.name + '? Tests using it lose it.')) return; clash.filters = clash.filters.filter(x => x !== f); for (const s of clash.sets) for (const t of s.tests) for (const k of ['a', 'b']) if (t[k].filters) t[k].filters = t[k].filters.filter(id => id !== f.id); clashSave(); showFilters(); showRulesets(); };
  const name = make('input', ''); name.type = 'text'; name.value = f.name; name.spellcheck = false; name.onchange = () => { f.name = name.value.trim() || 'Filter'; save(); };
  name.onkeydown = e => e.stopPropagation();
  const top = make('div', 'top'); top.append(f.open ? name : title, count, look, fold, del);
  const sum = make('div', 'sum', filterSummary(f));
  counted();
  if (!f.open) { card.append(top, sum); if (f.note) card.append(make('div', 'desc', f.note)); card.onclick = e => { if (e.target === card || e.target === sum || e.target.classList.contains('desc')) flip(); }; return card; }
  const note = make('textarea', 'note'); note.rows = 2; note.placeholder = 'Description: what this filter picks out'; note.value = f.note || '';
  note.onchange = () => { f.note = note.value.trim(); save(); }; note.onkeydown = e => e.stopPropagation();
  // Categories, as Revit's filter has them first.
  const choices = clashChoices(), cats = make('select', ''); cats.multiple = true; cats.title = 'Categories (Ctrl + click for several). None chosen: every category';
  for (const c of [...new Set([...choices.cats, ...MECH, ...ELEC, ...STRUCT, ...f.cats])].sort()) { const o = make('option', '', c); o.value = c; o.selected = f.cats.includes(c); cats.append(o); }
  cats.onchange = () => { f.cats = [...cats.selectedOptions].map(o => o.value); save(); };
  const narrow = make('input', 'catFind'); narrow.type = 'search'; narrow.placeholder = 'Search categories'; narrow.spellcheck = false;
  narrow.oninput = () => { const w = narrow.value.trim().toLowerCase(); for (const o of cats.options) o.hidden = !!w && !o.value.toLowerCase().includes(w) && !o.selected; };
  narrow.onkeydown = e => e.stopPropagation();
  const match = make('select', ''); for (const [v, text] of [['all', 'All rules are true (and)'], ['any', 'Any rule is true (or)']]) { const o = make('option', '', text); o.value = v; match.append(o); }
  match.value = f.match || 'all'; match.onchange = () => { f.match = match.value; save(); };
  const rules = make('div', 'rules');
  const ruleRow = r => {
    const row = make('div', 'rule'), field = make('select', ''), op = make('select', ''), value = make('input', ''), x = make('button', 'plain', '\u2715', 'Take this rule out');
    for (const [k, text] of FIELDS) { const o = make('option', '', text); o.value = k; field.append(o); }
    for (const [k, text] of OPS) { const o = make('option', '', text); o.value = k; op.append(o); }
    field.value = r.field; op.value = r.op; value.type = 'text'; value.value = r.value ?? ''; value.spellcheck = false; value.placeholder = 'Value';
    // The values the models hold for the field, to choose from.
    const known = make('datalist', ''); known.id = 'fv' + uid(); value.setAttribute('list', known.id);
    const fillKnown = () => { const get = (FIELDS.find(q => q[0] === r.field) || [])[2], c = compiled({ cats: f.cats, rules: [] }), seen = new Set(); if (get) each(i => { if (seen.size < 300 && filterHas(c, i)) { const v = get(i); if (v) seen.add(v); } }); known.replaceChildren(...[...seen].sort().map(v => { const o = make('option', ''); o.value = v; return o; })); };
    value.onfocus = fillKnown;
    const shownValue = () => { value.hidden = r.op === 'set' || r.op === 'unset'; };
    field.onchange = () => { r.field = field.value; save(); }; op.onchange = () => { r.op = op.value; shownValue(); save(); };
    value.onchange = () => { r.value = value.value.trim(); save(); }; value.onkeydown = e => e.stopPropagation();
    x.onclick = () => { f.rules = f.rules.filter(q => q !== r); save(); showFilters(); };
    shownValue();
    row.append(field, op, value, known, x);
    return row;
  };
  rules.append(...(f.rules || []).map(ruleRow));
  const addRule = make('button', 'plain addrule', '+ Add a rule', 'A rule on what the elements carry: System Type contains Cold, Level equals Level 01 and the like');
  addRule.onclick = () => { (f.rules = f.rules || []).push({ field: 'systype', op: 'has', value: '' }); save(); showFilters(); };
  const catBox = make('div', 'set'); catBox.append(make('b', '', 'CATEGORIES'), narrow, cats);
  const ruleBox = make('div', 'set'); ruleBox.append(make('b', '', 'RULES'), match, rules, addRule);
  card.append(top, note, catBox, ruleBox);
  return card;
}
/** The elements a set takes in: those in any of its filters (if it has some), then of its categories, model and words. */
function setMembers(one, onlyShown) {
  const cats = new Set(one.cats), words = one.text ? one.text.toLowerCase().split(',').map(w => w.trim()).filter(Boolean) : [];
  const fs = (one.filters || []).map(filterById).filter(Boolean).map(compiled);
  // Filters named but none of them in the library any more: nothing, rather than everything.
  if ((one.filters || []).length && !fs.length) return [];
  const out = [];
  each(i => {
    if (onlyShown && !shown(i)) return;
    if (fs.length && !fs.some(c => filterHas(c, i))) return;
    if (cats.size && !cats.has(cell(i, CATEGORY))) return;
    if (one.models.length && !one.models.includes(home[i].group ? 'Live model' : home[i].name)) return;
    if (words.length) { const t = (cell(i, FAMILY) + ' ' + cell(i, TYPE) + ' ' + cell(i, NAME)).toLowerCase(); if (!words.some(w => t.includes(w))) return; }
    out.push(i);
  });
  return out;
}

// ------------------------------------------------------------ the library in bulk: Excel (.xlsx, or .csv) and a library file (.json)

const FILTER_HEAD = ['Filter', 'Description', 'Categories', 'Match', 'Field', 'Operator', 'Value'];
const RULESET_HEAD = ['Ruleset', 'Ruleset description', 'Master', 'Test', 'Test description', 'Run', 'Type', 'Tolerance mm', 'Clearance mm', 'Set A filters', 'Set A categories', 'Set A model', 'Set A words', 'Set B filters', 'Set B categories', 'Set B model', 'Set B words', 'Leave out'];
const LIST_SEP = '; ', splitList = text => String(text || '').split(/[;\n|]/).map(s => s.trim()).filter(Boolean);
const yes = text => /^(yes|y|true|1|x|on|\u2713)$/i.test(String(text || '').trim());
function libraryRows() {
  const fRows = [FILTER_HEAD];
  for (const f of clash.filters || []) {
    const base = [f.name, f.note || '', (f.cats || []).join(LIST_SEP), f.match === 'any' ? 'Any' : 'All'];
    const rules = (f.rules || []).filter(r => r.field);
    if (!rules.length) fRows.push([...base, '', '', '']);
    for (const r of rules) fRows.push([...base, (FIELDS.find(x => x[0] === r.field) || ['', r.field])[1], (OPS.find(x => x[0] === r.op) || ['', r.op])[1], r.value ?? '']);
  }
  const names = ids => (ids || []).map(id => (filterById(id) || {}).name).filter(Boolean).join(LIST_SEP);
  const ignored = t => IGNORES.filter(([k]) => (t.ignore || []).includes(k)).map(x => x[1]).join(LIST_SEP);
  const rRows = [RULESET_HEAD];
  for (const s of clash.sets) for (const t of s.tests.length ? s.tests : [null]) {
    if (!t) { rRows.push([s.name, s.note || '', s.master ? 'Yes' : '', '', '', '', '', '', '', '', '', '', '', '', '', '', '', '']); continue; }
    rRows.push([s.name, s.note || '', s.master ? 'Yes' : '', t.name, t.note || '', t.on ? 'Yes' : 'No', t.kind === 'hard' ? 'Hard' : 'Clearance', t.tolerance, t.clearance,
      names(t.a.filters), t.a.cats.join(LIST_SEP), t.a.models[0] || '', t.a.text || '', names(t.b.filters), t.b.cats.join(LIST_SEP), t.b.models[0] || '', t.b.text || '', ignored(t)]);
  }
  const lists = [['Fields', 'Operators', 'Leave out', 'Categories in the models open']];
  const cats = clashChoices().cats, n = Math.max(FIELDS.length, OPS.length, cats.length);
  for (let k = 0; k < n; k++) lists.push([(FIELDS[k] || [])[1] || '', (OPS[k] || [])[1] || '', (IGNORES[k] || [])[1] || '', cats[k] || '']);
  return { Filters: fRows, Rulesets: rRows, Lists: lists };
}
function download(name, blob) { const a = make('a', ''); a.href = URL.createObjectURL(blob); a.download = name; a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 5000); }
function exportLibraryExcel() {
  download('Clash library ' + new Date().toISOString().slice(0, 10) + '.xlsx', xlsxOf(libraryRows()));
  hint('The filters and rulesets are in an Excel workbook in Downloads: a sheet of filters (a row for each rule) and one of rulesets (a row for each test). Change or add rows and Import it back, here or in another project.', true);
}
function exportLibraryJson() {
  download('Clash library ' + new Date().toISOString().slice(0, 10) + '.clashlibrary.json', new Blob([JSON.stringify({ revobimClashLibrary: 1, filters: clash.filters || [], sets: clash.sets }, null, 2)], { type: 'application/json' }));
  hint('The library (every filter and ruleset) is saved in Downloads: Open a library file in another project brings it all in.', true);
}
/** Filters from rows (a header row, then a row for each rule; rows of one filter together). Those named as one already here are replaced. */
function importFilterRows(rows) {
  const head = rows[0].map(h => String(h).trim().toLowerCase()), col = name => head.indexOf(name.toLowerCase());
  const at = (row, name) => { const k = col(name); return k < 0 ? '' : String(row[k] ?? '').trim(); };
  const made = new Map(), bad = [];
  for (const row of rows.slice(1)) {
    const name = at(row, 'Filter');
    if (!name) continue;
    let f = made.get(name.toLowerCase());
    if (!f) { f = newFilter(name, splitList(at(row, 'Categories')), [], { note: at(row, 'Description'), match: /^(any|or)$/i.test(at(row, 'Match')) ? 'any' : 'all' }); made.set(name.toLowerCase(), f); }
    else { for (const c of splitList(at(row, 'Categories'))) if (!f.cats.includes(c)) f.cats.push(c); if (!f.note) f.note = at(row, 'Description'); }
    const fieldWord = at(row, 'Field');
    if (!fieldWord) continue;
    const field = fieldOf(fieldWord), op = opOf(at(row, 'Operator') || 'equals');
    if (!field || !op) { bad.push(name + ': ' + fieldWord + ' ' + at(row, 'Operator')); continue; }
    f.rules.push({ field, op, value: at(row, 'Value') });
  }
  let added = 0, replaced = 0;
  for (const f of made.values()) {
    const old = (clash.filters || []).find(x => x.name.toLowerCase() === f.name.toLowerCase());
    if (old) { Object.assign(old, { ...f, id: old.id, open: false }); replaced++; } else { clash.filters.push(f); added++; }
  }
  return { added, replaced, bad };
}
/** Rulesets from rows (a header row, then a row for each test). Filters are named; those not in the library are left out, and said. */
function importRulesetRows(rows) {
  const head = rows[0].map(h => String(h).trim().toLowerCase()), col = name => head.indexOf(name.toLowerCase());
  const at = (row, name) => { const k = col(name); return k < 0 ? '' : String(row[k] ?? '').trim(); };
  const made = new Map(), missing = new Set();
  const ids = text => splitList(text).map(n => { const f = (clash.filters || []).find(x => x.name.toLowerCase() === n.toLowerCase()); if (!f) missing.add(n); return f && f.id; }).filter(Boolean);
  const num = (text, d) => { const n = parseFloat(text); return isFinite(n) ? Math.max(0, n) : d; };
  for (const row of rows.slice(1)) {
    const name = at(row, 'Ruleset');
    if (!name) continue;
    let s = made.get(name.toLowerCase());
    if (!s) { s = { id: uid(), name, note: at(row, 'Ruleset description'), master: yes(at(row, 'Master')), tests: [] }; made.set(name.toLowerCase(), s); }
    else if (yes(at(row, 'Master'))) s.master = true;
    const test = at(row, 'Test');
    if (!test) continue;
    const side = k => ({ filters: ids(at(row, 'Set ' + k + ' filters')), cats: splitList(at(row, 'Set ' + k + ' categories')), models: at(row, 'Set ' + k + ' model') ? [at(row, 'Set ' + k + ' model')] : [], text: at(row, 'Set ' + k + ' words') });
    const leave = splitList(at(row, 'Leave out')).map(w => (IGNORES.find(x => x[1].toLowerCase() === w.toLowerCase() || x[0] === w.toLowerCase()) || [])[0]).filter(Boolean);
    s.tests.push({ ...newTest(test, [], []), note: at(row, 'Test description'), on: at(row, 'Run') ? yes(at(row, 'Run')) : true, kind: /^clear/i.test(at(row, 'Type')) ? 'clearance' : 'hard',
      tolerance: num(at(row, 'Tolerance mm'), 10), clearance: num(at(row, 'Clearance mm'), 50), a: side('A'), b: side('B'), ignore: col('Leave out') < 0 ? ['fam'] : leave });
  }
  let added = 0, replaced = 0;
  for (const s of made.values()) {
    const old = clash.sets.find(x => x.name.toLowerCase() === s.name.toLowerCase());
    if (old) { Object.assign(old, { ...s, id: old.id }); replaced++; } else { clash.sets.push(s); added++; }
  }
  const masters = [...made.values()].filter(s => s.master);
  if (masters.length) { const m = masters.at(-1); for (const s of clash.sets) s.master = s.name === m.name; }
  return { added, replaced, missing: [...missing] };
}
/** An Excel workbook, a CSV file or a library file brought in: filters first, then the rulesets that name them. */
async function importLibrary(file) {
  const name = file.name.toLowerCase(), said = [];
  if (name.endsWith('.json')) {
    const got = JSON.parse(await file.text());
    if (!got || !Array.isArray(got.filters) && !Array.isArray(got.sets)) throw new Error('it is not a clash library');
    let fa = 0, sa = 0;
    for (const f of got.filters || []) {
      const old = clash.filters.find(x => x.name.toLowerCase() === String(f.name).toLowerCase()), n = { ...newFilter(f.name), ...f, open: false };
      if (old) { const keep = old.id; Object.assign(old, n, { id: keep }); for (const s of got.sets || []) for (const t of s.tests || []) for (const k of ['a', 'b']) if (t[k] && t[k].filters) t[k].filters = t[k].filters.map(id => id === f.id ? keep : id); }
      else clash.filters.push(n);
      fa++;
    }
    for (const s of got.sets || []) {
      const n = { ...s, id: uid(), master: false, tests: (s.tests || []).map(t => ({ ...newTest('Test', [], []), ...t, id: uid(), a: { ...anySet(), ...(t.a || {}) }, b: { ...anySet(), ...(t.b || {}) } })) };
      const old = clash.sets.find(x => x.name.toLowerCase() === String(s.name).toLowerCase());
      if (old) Object.assign(old, n, { id: old.id, master: old.master }); else clash.sets.push(n);
      sa++;
    }
    said.push(fa + ' filters', sa + ' rulesets');
  } else {
    const sheets = name.endsWith('.csv') || name.endsWith('.txt') ? { csv: csvRows(await file.text()) } : await xlsxRead(await file.arrayBuffer());
    const kindOf = rows => { const h = (rows[0] || []).map(x => String(x).trim().toLowerCase()); return h.includes('filter') && h.includes('field') ? 'filters' : h.includes('ruleset') && h.includes('test') ? 'rulesets' : ''; };
    const all = Object.values(sheets).filter(r => r.length);
    let found = false;
    for (const rows of all.filter(r => kindOf(r) === 'filters')) { const r = importFilterRows(rows); found = true; said.push(r.added + ' filters added', r.replaced + ' replaced'); if (r.bad.length) said.push('rules not understood: ' + r.bad.slice(0, 5).join(', ')); }
    for (const rows of all.filter(r => kindOf(r) === 'rulesets')) { const r = importRulesetRows(rows); found = true; said.push(r.added + ' rulesets added', r.replaced + ' replaced'); if (r.missing.length) said.push('filters named but not in the library, left out: ' + r.missing.slice(0, 6).join(', ')); }
    if (!found) throw new Error('no sheet has the headings of filters (Filter, Field) or rulesets (Ruleset, Test): Export to Excel gives the layout');
  }
  clashSave(); showFilters(); showRulesets();
  hint('Brought in from ' + file.name + ': ' + said.join(', ') + '.', true);
  note('clash library from ' + file.name + ': ' + said.join(', '));
  return said;
}
function libraryMenu() {
  const r = $('libMenu').getBoundingClientRect();
  menu(r.left - 140, r.bottom + 4, ['Library: filters and rulesets',
    { text: 'Import from Excel or CSV...', icon: 'clash', does: () => { $('libFile').accept = '.xlsx,.xlsm,.csv,.txt'; $('libFile').click(); } },
    { text: 'Export to Excel', icon: 'clash', does: exportLibraryExcel },
    { text: 'Open a library file...', icon: 'clash', does: () => { $('libFile').accept = '.json'; $('libFile').click(); } },
    { text: 'Save the library to a file', icon: 'clash', does: exportLibraryJson },
    { text: 'Add the starter filters', icon: 'clash', does: () => { let n = 0; for (const f of STARTERS()) if (!clash.filters.some(x => x.name === f.name)) { clash.filters.push(f); n++; } clashSave(); showFilters(); showRulesets(); hint(n ? n + ' starter filters added.' : 'The starter filters are there already.'); } },
  ]);
}
$('libFile').onchange = async () => {
  const f = $('libFile').files[0];
  $('libFile').value = '';
  if (!f) return;
  try { await importLibrary(f); } catch (error) { hint('That file could not be brought in: ' + error.message + '.', true); note('clash library import failed: ' + error.message); }
};

// ------------------------------------------------------------ Excel workbooks without Excel: written as a plain zip, read with the browser's inflate

const CRC = (() => { const t = new Uint32Array(256); for (let n = 0; n < 256; n++) { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xEDB88320 ^ (c >>> 1) : c >>> 1; t[n] = c >>> 0; } return t; })();
const crc32 = bytes => { let c = 0xFFFFFFFF; for (let k = 0; k < bytes.length; k++) c = CRC[(c ^ bytes[k]) & 255] ^ (c >>> 8); return (c ^ 0xFFFFFFFF) >>> 0; };
function zipOf(files) {
  const enc = new TextEncoder(), parts = [], dir = [];
  let at = 0;
  for (const [name, text] of files) {
    const n = enc.encode(name), d = enc.encode(text), c = crc32(d), h = new DataView(new ArrayBuffer(30));
    h.setUint32(0, 0x04034b50, true); h.setUint16(4, 20, true); h.setUint16(6, 0x0800, true); h.setUint32(14, c, true); h.setUint32(18, d.length, true); h.setUint32(22, d.length, true); h.setUint16(26, n.length, true);
    const e = new DataView(new ArrayBuffer(46));
    e.setUint32(0, 0x02014b50, true); e.setUint16(4, 20, true); e.setUint16(6, 20, true); e.setUint16(8, 0x0800, true); e.setUint32(16, c, true); e.setUint32(20, d.length, true); e.setUint32(24, d.length, true); e.setUint16(28, n.length, true); e.setUint32(42, at, true);
    parts.push(h.buffer, n, d); dir.push(e.buffer, n);
    at += 30 + n.length + d.length;
  }
  const size = dir.reduce((s, p) => s + (p.byteLength ?? p.length), 0), end = new DataView(new ArrayBuffer(22));
  end.setUint32(0, 0x06054b50, true); end.setUint16(8, files.length, true); end.setUint16(10, files.length, true); end.setUint32(12, size, true); end.setUint32(16, at, true);
  return new Blob([...parts, ...dir, end.buffer], { type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' });
}
const xmlText = v => String(v ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;').replace(/[\u0000-\u0008\u000b\u000c\u000e-\u001f]/g, '');
const colName = k => { let s = ''; for (k++; k > 0; k = Math.floor((k - 1) / 26)) s = String.fromCharCode(65 + (k - 1) % 26) + s; return s; };
function xlsxOf(sheets) {
  const names = Object.keys(sheets), files = [];
  files.push(['[Content_Types].xml', '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>'
    + names.map((_, k) => `<Override PartName="/xl/worksheets/sheet${k + 1}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>`).join('') + '</Types>']);
  files.push(['_rels/.rels', '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>']);
  files.push(['xl/workbook.xml', '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets>'
    + names.map((n, k) => `<sheet name="${xmlText(n)}" sheetId="${k + 1}" r:id="rId${k + 1}"/>`).join('') + '</sheets></workbook>']);
  files.push(['xl/_rels/workbook.xml.rels', '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
    + names.map((_, k) => `<Relationship Id="rId${k + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet${k + 1}.xml"/>`).join('')
    + `<Relationship Id="rId${names.length + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>`]);
  files.push(['xl/styles.xml', '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font></fonts><fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FFE8590C"/></patternFill></fill></fills><borders count="1"><border/></borders><cellStyleXfs count="1"><xf/></cellStyleXfs><cellXfs count="2"><xf/><xf fontId="1" fillId="2" applyFont="1" applyFill="1"/></cellXfs></styleSheet>']);
  names.forEach((n, k) => {
    const rows = sheets[n], wide = Math.max(1, ...rows.map(r => r.length));
    const widths = Array.from({ length: wide }, (_, c) => Math.min(60, Math.max(10, ...rows.slice(0, 200).map(r => String(r[c] ?? '').length + 2))));
    const body = rows.map((r, y) => `<row r="${y + 1}">` + r.map((v, c) => {
      const ref = colName(c) + (y + 1), s = y === 0 ? ' s="1"' : '';
      return typeof v === 'number' && isFinite(v) ? `<c r="${ref}"${s}><v>${v}</v></c>` : `<c r="${ref}" t="inlineStr"${s}><is><t xml:space="preserve">${xmlText(v)}</t></is></c>`;
    }).join('') + '</row>').join('');
    files.push([`xl/worksheets/sheet${k + 1}.xml`, '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews><cols>'
      + widths.map((w, c) => `<col min="${c + 1}" max="${c + 1}" width="${w}" customWidth="1"/>`).join('') + `</cols><sheetData>${body}</sheetData>` + (rows.length > 1 ? `<autoFilter ref="A1:${colName(wide - 1)}${rows.length}"/>` : '') + '</worksheet>']);
  });
  return zipOf(files);
}
/** An Excel workbook's sheets, each as rows of cell texts. */
async function xlsxRead(buffer) {
  const v = new DataView(buffer), bytes = new Uint8Array(buffer), dec = new TextDecoder();
  let end = -1;
  for (let k = bytes.length - 22; k >= Math.max(0, bytes.length - 70000); k--) if (v.getUint32(k, true) === 0x06054b50) { end = k; break; }
  if (end < 0) throw new Error('it is not an Excel workbook (.xlsx)');
  const entries = new Map();
  let p = v.getUint32(end + 16, true);
  for (let n = v.getUint16(end + 10, true); n > 0; n--) {
    const method = v.getUint16(p + 10, true), packed = v.getUint32(p + 20, true), nameLen = v.getUint16(p + 28, true), extra = v.getUint16(p + 30, true), comment = v.getUint16(p + 32, true), local = v.getUint32(p + 42, true);
    entries.set(dec.decode(bytes.subarray(p + 46, p + 46 + nameLen)), { method, packed, local });
    p += 46 + nameLen + extra + comment;
  }
  const read = async name => {
    const e = entries.get(name);
    if (!e) return null;
    const start = e.local + 30 + v.getUint16(e.local + 26, true) + v.getUint16(e.local + 28, true), data = bytes.subarray(start, start + e.packed);
    if (e.method === 0) return dec.decode(data);
    const stream = new Blob([data]).stream().pipeThrough(new DecompressionStream('deflate-raw'));
    return dec.decode(await new Response(stream).arrayBuffer());
  };
  const xml = text => new DOMParser().parseFromString(text, 'application/xml');
  const shared = [];
  const sst = await read('xl/sharedStrings.xml');
  if (sst) for (const si of xml(sst).getElementsByTagName('si')) shared.push([...si.getElementsByTagName('t')].map(t => t.textContent).join(''));
  const wb = xml(await read('xl/workbook.xml') || '<x/>'), rels = xml(await read('xl/_rels/workbook.xml.rels') || '<x/>'), targets = new Map();
  for (const r of rels.getElementsByTagName('Relationship')) targets.set(r.getAttribute('Id'), r.getAttribute('Target'));
  const out = {};
  for (const s of wb.getElementsByTagName('sheet')) {
    const rid = s.getAttribute('r:id') || s.getAttributeNS('http://schemas.openxmlformats.org/officeDocument/2006/relationships', 'id');
    let target = targets.get(rid) || '';
    target = target.startsWith('/') ? target.slice(1) : 'xl/' + target.replace(/^\.\//, '');
    const text = await read(target);
    if (!text) continue;
    const rows = [];
    for (const row of xml(text).getElementsByTagName('row')) {
      const y = (+row.getAttribute('r') || rows.length + 1) - 1, line = rows[y] = rows[y] || [];
      for (const c of row.getElementsByTagName('c')) {
        const letters = (c.getAttribute('r') || '').replace(/\d+/g, '');
        let x = 0; for (const ch of letters) x = x * 26 + ch.charCodeAt(0) - 64; x--;
        const t = c.getAttribute('t'), val = c.getElementsByTagName('v')[0];
        line[x < 0 ? line.length : x] = t === 's' ? shared[+(val && val.textContent)] ?? '' : t === 'inlineStr' ? [...c.getElementsByTagName('t')].map(q => q.textContent).join('') : t === 'b' ? (val && val.textContent === '1' ? 'Yes' : 'No') : val ? val.textContent : '';
      }
    }
    out[s.getAttribute('name')] = Array.from(rows, r => Array.from(r || [], q => q ?? '')).filter(r => r.some(q => String(q).trim()));
  }
  return out;
}
/** Rows of a CSV file as Excel writes it: commas or semicolons, quoted cells. */
function csvRows(text) {
  text = text.replace(/^\ufeff/, '');
  const firstLine = text.split(/\r?\n/)[0] || '', sep = (firstLine.match(/;/g) || []).length > (firstLine.match(/,/g) || []).length ? ';' : firstLine.includes('\t') && !firstLine.includes(',') ? '\t' : ',';
  const rows = [];
  let row = [], cellText = '', quoted = false;
  for (let k = 0; k < text.length; k++) {
    const ch = text[k];
    if (quoted) { if (ch === '"') { if (text[k + 1] === '"') { cellText += '"'; k++; } else quoted = false; } else cellText += ch; continue; }
    if (ch === '"') quoted = true;
    else if (ch === sep) { row.push(cellText); cellText = ''; }
    else if (ch === '\n' || ch === '\r') { if (ch === '\r' && text[k + 1] === '\n') k++; row.push(cellText); rows.push(row); row = []; cellText = ''; }
    else cellText += ch;
  }
  if (cellText || row.length) { row.push(cellText); rows.push(row); }
  return rows.filter(r => r.some(q => q.trim()));
}
function runClash(s) {
  if (!s) return;
  if (clashWorker) { clashWorker.terminate(); clashWorker = null; }
  const tests = s.tests.filter(t => t.on).map(t => ({ id: t.id, name: t.name, kind: t.kind, tolerance: t.tolerance / 1000, clearance: t.clearance / 1000, a: setMembers(t.a, true), b: setMembers(t.b, true), ignore: t.ignore || [] }));
  if (!tests.length) { hint('No test is ticked.'); return; }
  if (!total) { hint('Open a model first.'); return; }
  clashTabTo('results');
  const all = new Set(); for (const t of tests) { for (const i of t.a) all.add(i); for (const i of t.b) all.add(i); }
  $('clashProgress').hidden = false; $('clashProgress').lastElementChild.textContent = 'Reading the shapes of ' + say(all.size) + ' elements...';
  $('clashProgress').querySelector('.bar div').style.width = '0%';
  setTimeout(() => {
    const tris = partTris([...all]), parts = {}, moving = [];
    for (const i of all) {
      const arr = tris.get(i);
      if (!arr) continue;
      parts[i] = { tris: arr, box: [...boxes.slice(i * 6, i * 6 + 6)], cat: cell(i, CATEGORY), fam: cell(i, FAMILY), level: cell(i, LEVEL), model: home[i].group || home[i].key };
      moving.push(arr.buffer);
    }
    const started = performance.now();
    clashWorker = new Worker('clash.js', { type: 'module' });
    clashWorker.onmessage = e => {
      const d = e.data;
      if (d.type === 'progress') { $('clashProgress').querySelector('.bar div').style.width = Math.round(d.share * 100) + '%'; $('clashProgress').lastElementChild.textContent = d.text; return; }
      if (d.type !== 'done') return;
      clashWorker.terminate(); clashWorker = null;
      $('clashProgress').hidden = true;
      clashDone(s, tests, d.clashes, performance.now() - started);
    };
    clashWorker.onerror = e => { $('clashProgress').hidden = true; hint('Clash Analysis stopped: ' + (e.message || 'an error')); note('clash error ' + e.message); };
    clashWorker.postMessage({ type: 'run', tests, parts }, moving);
  }, 30);
}
function clashDone(s, tests, found, took) {
  clashRan = s;
  const was = statusesOf(s.id), now = {}, names = new Map(tests.map(t => [t.id, t.name])), rates = ratesOf(s.id);
  clashFound = found.map(c => {
    const ka = keyOfElement(c.a), kb = keyOfElement(c.b), key = c.test + '|' + [ka, kb].sort().join('|');
    const before = was[key];
    const status = !before || before === 'Resolved' ? (before === 'Resolved' ? 'Active' : 'New') : before === 'New' ? 'Active' : before;
    now[key] = status;
    return { ...c, key, status, rate: rates[key] || '', test: c.test, testName: names.get(c.test) || '' };
  });
  // Those of these tests found before and not now are resolved: counted, and Active again should they come back.
  const ran = new Set(tests.map(t => t.id));
  for (const key of Object.keys(was)) if (!(key in now) && ran.has(key.split('|')[0])) now[key] = 'Resolved';
  keepStatuses(s.id, now);
  clashFound.sort((x, y) => x.testName.localeCompare(y.testName) || x.d - y.d || y.depth - x.depth);
  clashFound.forEach((c, n) => { c.n = n + 1; });
  const resolved = Object.entries(now).filter(([key, st]) => st === 'Resolved' && ran.has(key.split('|')[0])).length;
  $('clashSummary').textContent = s.name + ': ' + say(clashFound.length) + (clashFound.length === 1 ? ' clash' : ' clashes') + ' in ' + tests.length + (tests.length === 1 ? ' test' : ' tests') + (resolved ? ', ' + say(resolved) + ' resolved since the last run' : '') + ' (' + (took / 1000).toFixed(1) + ' s).';
  clashOn = -1;
  showClashes(); redraw();
  note('clash ' + s.name + ': ' + clashFound.length + ' in ' + Math.round(took) + ' ms');
}
const nameOf = i => home[i] ? (cell(i, FAMILY) || cell(i, CATEGORY)) + (cell(i, TYPE) ? ': ' + cell(i, TYPE) : '') : '?';
function clashListed() {
  const words = $('clashFind').value.trim().toLowerCase(), show = $('clashShow').value;
  return clashFound.filter(c => (show === 'all' || (show.startsWith('rate:') ? c.rate === show.slice(5) : show === 'open' ? c.status !== 'Resolved' && c.status !== 'Approved' : c.status === show)) && (!words || (c.testName + ' ' + nameOf(c.a) + ' ' + nameOf(c.b) + ' ' + cell(c.a, ID) + ' ' + cell(c.b, ID)).toLowerCase().includes(words)));
}
function showClashes() {
  $('clashCount').textContent = clashFound.length ? '(' + clashFound.length + ')' : '';
  const list = clashListed(), out = [];
  let group = null;
  for (const c of list.slice(0, 2000)) {
    if (c.testName !== group) { group = c.testName; out.push(make('div', 'cgroup', group)); }
    const row = make('div', 'clash' + (c.n - 1 === clashOn ? ' on' : '') + (c.rate ? ' rate-' + c.rate : ''));
    row.dataset.n = c.n - 1;
    const who = make('div', 'who'); who.innerHTML = '<i class="a">A</i> <span></span> &nbsp;<i class="b">B</i> <span></span>';
    who.children[1].textContent = nameOf(c.a); who.children[3].textContent = nameOf(c.b);
    who.title = 'A: ' + nameOf(c.a) + ' (' + cell(c.a, ID) + ')\nB: ' + nameOf(c.b) + ' (' + cell(c.b, ID) + ')';
    const st = make('select', ''); for (const s of STATUSES) { const o = make('option', '', s); st.append(o); } st.value = c.status; st.title = 'Status';
    st.onclick = e => e.stopPropagation();
    st.onchange = () => { c.status = st.value; const s = ruleset(), map = statusesOf(s.id); map[c.key] = c.status; keepStatuses(s.id, map); showClashes(); redraw(); };
    const bulb = make('button', 'bulb ' + (c.rate || 'none'), undefined, (c.rate ? RATES[c.rate] : 'Not rated') + ': click for the next colour, or 1 green, 2 amber, 3 red, 0 none');
    bulb.innerHTML = '<svg viewBox="0 0 20 20"><path d="M7 13.3a5.5 5.5 0 1 1 6 0V15H7z"/><path d="M8 17.6h4"/></svg>';
    bulb.onclick = e => { e.stopPropagation(); rateClash(c, { '': 'g', g: 'a', a: 'r', r: '' }[c.rate || '']); };
    row.append(make('span', 'n', '#' + c.n), who, make('span', 'd', c.d > 0 ? mm(c.d) + ' apart' : 'into ' + mm(c.depth)), make('span', 'st'), st, bulb);
    row.children[3].append(make('span', 'cst ' + c.status, c.status));
    row.onclick = () => focusClash(c.n - 1);
    out.push(row);
  }
  if (!list.length) out.push(make('div', 'small', clashFound.length ? 'No clash fits.' : 'Run the tests to find clashes.'));
  $('clashList').replaceChildren(...out);
  const on = $('clashList').querySelector('.clash.on');
  if (on) on.scrollIntoView({ block: 'nearest' });
  const reds = clashFound.filter(c => c.rate === 'r').length;
  $('sphereRed').nextSibling.textContent = ' only red (' + reds + ')';
  $('sphereAll').disabled = !clashListed().length;
}
/** A clash rated green, amber or red ('' none), kept with the ruleset it was found by. */
function rateClash(c, rate) {
  if (!c) return;
  c.rate = rate;
  const s = clashRan || ruleset(), map = ratesOf(s.id);
  if (rate) map[c.key] = rate; else delete map[c.key];
  try { localStorage.setItem('clashRate.' + s.id, JSON.stringify(map)); } catch { /* not kept */ }
  hint('Clash #' + c.n + (rate ? ': ' + RATES[rate] + '.' : ': not rated.') + ' The down arrow goes to the next.');
  showClashes(); redraw();
}
/** The next or the one before of the clashes listed (the arrow keys while the results are shown). */
function stepClash(by) {
  const list = clashListed();
  if (!list.length) return;
  const k = list.findIndex(c => c.n - 1 === clashOn);
  const to = k < 0 ? (by > 0 ? 0 : list.length - 1) : Math.max(0, Math.min(list.length - 1, k + by));
  focusClash(list[to].n - 1);
}
/** A clash sphere (the coordination issue family) at each clash listed, or only the red ones; those of each test one group in Revit, named for the test and the time. */
function placeSpheres(mayLoad, list) {
  if (!liveOn) { hint('Clash spheres go in the live model from Revit: open it with CoordScape.'); return; }
  list = list || ($('sphereRed').checked ? clashFound.filter(c => c.rate === 'r') : clashListed());
  if (!list.length) { hint($('sphereRed').checked ? 'No clash is rated red: 3 rates the one looked at red.' : 'No clash is listed.'); return; }
  const now = new Date(), two = n => String(n).padStart(2, '0');
  const stamp = now.getFullYear() + '.' + two(now.getMonth() + 1) + '.' + two(now.getDate()) + '.' + two(now.getHours()) + '.' + two(now.getMinutes());
  const groups = [...new Set(list.map(c => (c.testName || 'Clash') + '-' + stamp))];
  const go = () => {
    sphereWaiting = { list };
    const numbers = [mayLoad ? 1 : 0], about = [];
    for (const c of list) {
      numbers.push(...c.at);
      about.push((c.testName || 'Clash') + '-' + stamp + '\t' + 'Clash #' + c.n + ' (' + c.testName + '): ' + cell(c.a, CATEGORY) + ' ' + cell(c.a, ID) + ' vs ' + cell(c.b, CATEGORY) + ' ' + cell(c.b, ID) + (c.d > 0 ? ', ' + Math.round(c.d * 1000) + ' mm apart' : ', ' + Math.round(c.depth * 1000) + ' mm into each other') + (c.rate ? ', ' + RATES[c.rate] : ''));
    }
    sphereAsk = askRevit('spheres', { ids: [], numbers, text: set.family, about: about.join('\u001e') });
    hint('Placing ' + say(list.length) + ' clash spheres in Revit...', true);
  };
  if (mayLoad) go();
  else askUser('Place a clash sphere at each of the ' + say(list.length) + ' clashes' + ($('sphereRed').checked ? ' rated red' : ' listed') + ', grouped in Revit as ' + groups.slice(0, 3).join(', ') + (groups.length > 3 ? ' and ' + (groups.length - 3) + ' more' : '') + '?', 'Place them', go);
}
let sphereAsk = 0, sphereWaiting = null;
/** A clash looked at: the two selected, the rest pale, and the view round them. */
function focusClash(n) {
  const c = clashFound[n];
  if (!c || !home[c.a] || !home[c.b]) return;
  clashOn = n;
  chosen.clear(); solo = new Set([c.a, c.b]);
  pick(c.a); pick(c.b, true);
  isolate(false);
  const b = bounds([c.a, c.b]), size = b.getSize(V()).length();
  b.expandByScalar(Math.max(0.5, size * 0.25));
  look(b, ahead().negate());
  hint('Clash #' + c.n + ': ' + nameOf(c.a) + ' and ' + nameOf(c.b) + (c.d > 0 ? ', ' + mm(c.d) + ' apart.' : ', running ' + mm(c.depth) + ' into each other.') + (liveOn ? ' Coordination issue marks it in Revit.' : ''));
  showClashes(); redraw();
}
function drawClash() {
  if ($('clashPanel').hidden || !$('clashPins').checked || !clashFound.length) return { svg: '', tags: [] };
  let svg = '';
  const listed = new Set(clashListed().map(c => c.n - 1));
  // One pin where several would lie on top of each other: the first, with how many more are there; the one looked at always.
  const taken = new Map(), cell_ = 26, pins = [];
  clashFound.forEach((c, n) => {
    if (!listed.has(n)) return;
    const s = project(V(...c.at));
    if (!s || s[0] < -20 || s[1] < -20 || s[0] > width + 20 || s[1] > height + 20) return;
    const key = Math.round(s[0] / cell_) + ',' + Math.round(s[1] / cell_), there = taken.get(key);
    if (there && n !== clashOn) { there.more++; return; }
    const pin = { n, c, s, more: 0 };
    taken.set(key, pin); pins.push(pin);
  });
  for (const { n, c, s, more } of pins) {
    svg += `<g class="cpin ${c.status}${c.rate ? ' rate-' + c.rate : ''}${n === clashOn ? ' on' : ''}" data-grip="c${n}"><title>Clash #${c.n}${more ? ' and ' + more + ' more here' : ''}</title><circle cx="${s[0]}" cy="${s[1]}" r="11"/><text x="${s[0]}" y="${s[1]}">${c.n}</text>`
      + (more ? `<circle class="more" cx="${s[0] + 11}" cy="${s[1] - 10}" r="7"/><text class="more" x="${s[0] + 11}" y="${s[1] - 10}">+${more > 99 ? 99 : more}</text>` : '') + '</g>';
  }
  return { svg, tags: [] };
}
function clashCsv() {
  const q = v => '"' + String(v).replace(/"/g, '""') + '"';
  const lines = [['Clash', 'Test', 'Status', 'Distance mm', 'Depth mm', 'A element id', 'A category', 'A family and type', 'B element id', 'B category', 'B family and type', 'X', 'Y', 'Z'].map(q).join(',')];
  for (const c of clashFound) { const p = revitMm(V(...c.at)); lines.push([c.n, c.testName, c.status, Math.round(c.d * 1000), Math.round(c.depth * 1000), cell(c.a, ID), cell(c.a, CATEGORY), nameOf(c.a), cell(c.b, ID), cell(c.b, CATEGORY), nameOf(c.b), ...p.map(Math.round)].map(q).join(',')); }
  const a = make('a', ''); a.href = URL.createObjectURL(new Blob(['\ufeff' + lines.join('\r\n')], { type: 'text/csv' })); a.download = (ruleset() ? ruleset().name : 'Clashes') + ' clashes.csv'; a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 5000);
}
function rulesetMenu() {
  const s = ruleset(), r = $('ruleMenu').getBoundingClientRect();
  const ask = (text, now) => { const v = prompt(text, now); return v === null ? null : v.trim(); };
  menu(r.left, r.bottom + 4, ['Ruleset',
    { text: 'New, empty', icon: 'clash', does: () => { const name = ask('Name of the new ruleset', 'Ruleset ' + (clash.sets.length + 1)); if (!name) return; const n = { id: uid(), name, master: false, tests: [newTest('Test 1', [], [])] }; clash.sets.push(n); clash.current = n.id; clashSave(); showRulesets(); } },
    { text: 'New from the MEP template', icon: 'clash', does: () => { const n = TEMPLATE(); n.name = 'MEP coordination ' + (clash.sets.length + 1); clash.sets.push(n); clash.current = n.id; clashSave(); showRulesets(); } },
    ...(s ? [
      { text: 'Rename', icon: 'clash', does: () => { const name = ask('New name for ' + s.name, s.name); if (name) { s.name = name; clashSave(); showRulesets(); } } },
      { text: 'Duplicate', icon: 'clash', does: () => { const n = JSON.parse(JSON.stringify(s)); n.id = uid(); n.name = s.name + ' copy'; n.master = false; for (const t of n.tests) t.id = uid(); clash.sets.push(n); clash.current = n.id; clashSave(); showRulesets(); } },
      { text: s.master ? 'Master ruleset \u2713' : 'Make it the master ruleset', icon: 'clash', on: s.master, does: () => { for (const o of clash.sets) o.master = o === s; clashSave(); showRulesets(); hint(s.name + ' is the master ruleset: Run master runs it.'); } },
      { text: 'Save to a file...', icon: 'clash', does: () => { const a = make('a', ''); a.href = URL.createObjectURL(new Blob([JSON.stringify({ revobimClashRuleset: 1, ...s }, null, 2)], { type: 'application/json' })); a.download = s.name + '.clashrules.json'; a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 5000); } },
    ] : []),
    { text: 'Open from a file...', icon: 'clash', does: () => $('ruleFile').click() },
    ...(s && clash.sets.length > 1 ? [{ text: 'Delete ' + s.name, icon: 'hide', does: () => { if (!confirm('Delete the ruleset ' + s.name + '?')) return; clash.sets = clash.sets.filter(o => o !== s); if (s.master && clash.sets.length) clash.sets[0].master = true; clash.current = clash.sets[0].id; clashSave(); showRulesets(); } }] : []),
  ]);
}
$('ruleFile').onchange = async () => {
  const f = $('ruleFile').files[0];
  $('ruleFile').value = '';
  if (!f) return;
  try {
    const got = JSON.parse(await f.text());
    if (!got || !Array.isArray(got.tests)) throw new Error('it is not a clash ruleset');
    const n = { id: uid(), name: String(got.name || f.name.replace(/\.clashrules\.json$|\.json$/i, '')), master: false, tests: got.tests.map(t => ({ ...newTest('Test', [], []), ...t, id: uid(), a: { ...anySet(), ...(t.a || {}) }, b: { ...anySet(), ...(t.b || {}) } })) };
    clash.sets.push(n); clash.current = n.id; clashSave(); showRulesets(); hint('Ruleset ' + n.name + ' opened, with ' + n.tests.length + ' tests.');
  } catch (error) { hint('That file could not be opened: ' + error.message + '.'); }
};
$('clashButton').onclick = () => openClash($('clashPanel').hidden);
label($('clashButton'), 'Clash Analysis', 'clash');
$('sphereAll').onclick = () => placeSpheres(false);
$('sphereRed').onchange = showClashes;
$('testsAll').onclick = () => { const s = ruleset(); if (!s) return; const to = !s.tests.some(t => t.on); for (const t of s.tests) t.on = to; clashSave(); showRulesets(); };
$('ruleNote').onchange = () => { const s = ruleset(); if (!s) return; s.note = $('ruleNote').value.trim(); clashSave(); };
$('ruleNote').onkeydown = e => e.stopPropagation();
// The panel is as wide as you drag its left edge (CoordScape 1.10), and stays so.
{
  const grip_ = $('clashGrip'), panel = $('clashPanel');
  try { const w = +localStorage.getItem('clashWidth'); if (w) panel.style.width = w + 'px'; } catch { /* as it is */ }
  grip_.onpointerdown = e => {
    e.preventDefault(); grip_.setPointerCapture(e.pointerId);
    const x0 = e.clientX, w0 = panel.getBoundingClientRect().width;
    grip_.onpointermove = m => { panel.style.width = Math.max(280, Math.min(innerWidth - 360, w0 - (m.clientX - x0))) + 'px'; };
    grip_.onpointerup = () => { grip_.onpointermove = grip_.onpointerup = null; try { localStorage.setItem('clashWidth', Math.round(panel.getBoundingClientRect().width)); } catch { /* not kept */ } };
  };
}
$('clashClose').onclick = () => openClash(false);
for (const b of document.querySelectorAll('[data-ctab]')) b.onclick = () => clashTabTo(b.dataset.ctab);
$('ruleSet').onchange = () => { clash.current = $('ruleSet').value; clashSave(); showRulesets(); };
$('ruleMenu').onclick = rulesetMenu;
$('testAdd').onclick = () => { const s = ruleset(); if (!s) return; s.tests.push(newTest('Test ' + (s.tests.length + 1), [], [])); s.tests.at(-1).open = true; clashSave(); showRulesets(); $('ruleTests').scrollTop = 1e6; };
$('clashRun').onclick = () => runClash(ruleset());
$('clashMaster').onclick = () => { const m = clash.sets.find(s => s.master); if (!m) { hint('No ruleset is the master yet: Ruleset, Make it the master ruleset.'); return; } clash.current = m.id; showRulesets(); runClash(m); };
$('clashFind').oninput = $('clashShow').onchange = () => { showClashes(); redraw(); };
$('clashPins').onchange = redraw;
$('clashCsv').onclick = clashCsv;
$('libMenu').onclick = libraryMenu;
$('filterAdd').onclick = () => { clash.filters.push(newFilter('Filter ' + (clash.filters.length + 1), [], [], { open: true })); clashSave(); showFilters(); $('filterList').scrollTop = 1e6; };
$('filterFind').oninput = showFilters;
$('filterFind').onkeydown = e => e.stopPropagation();
clashLoad();

// ============================================================ DWG linework and point clouds (CoordScape 1.12)

// A click on a point of a cloud selects it, and its panel has its colouring: the scan's own colours, by height along a ramp (between two
// heights, or round and round every so many metres, which shows how level a floor is), in greys, or one colour; the size of the points,
// brightness, contrast and how see-through. Kept by the cloud's name. How many points Revit sends is asked of Revit.
let cloudMillions = 4;
try { cloudMillions = +localStorage.getItem('cloudMillions') || 4; } catch { /* the usual */ }
/** Hide and show, in the menu of a right click on nothing. */
function extraMenu() {
  const out = [];
  for (const [kind, words] of [['lines', 'DWG linework'], ['cloud', 'point clouds']]) {
    const some = [...extras.items.values()].filter(one => one.kind === kind);
    if (!some.length) continue;
    const away = some.every(one => one.set.hidden);
    out.push({ text: (away ? 'Show ' : 'Hide ') + words + ' (' + some.length + ')', icon: away ? 'show' : 'hide', does: () => { for (const one of some) extras.change(one.key, { hidden: !away }); } });
  }
  return out;
}
function showCloud() {
  const one = extras.picked, panel = $('cloudPanel');
  panel.hidden = !one || one.kind !== 'cloud';
  if (panel.hidden) return;
  const s = one.set, metres = v => (Math.round(v * 100) / 100).toString();
  $('cloudName').textContent = one.name; $('cloudName').title = one.name;
  $('cloudCount').textContent = say(one.n) + ' points' + (one.coloured ? '' : ', no colours in the scan') + (one.next ? ' (reading again...)' : '');
  $('cloudMode').value = s.mode; $('cloudRamp').value = s.ramp;
  $('cloudHeight').hidden = s.mode !== 'height'; $('cloudPlainRow').hidden = s.mode !== 'plain';
  $('cloudTone').hidden = s.mode === 'plain';
  if (document.activeElement !== $('cloudLow')) $('cloudLow').value = metres(s.low === null ? one.lowZ : s.low);
  if (document.activeElement !== $('cloudHigh')) $('cloudHigh').value = metres(s.high === null ? one.highZ : s.high);
  if (document.activeElement !== $('cloudEvery')) $('cloudEvery').value = s.every || '';
  $('cloudScale').className = 'ramp ' + s.ramp;
  $('cloudPlain').value = s.plain;
  for (const [id, name, text] of [['cloudSize', 'size', v => v + ' px'], ['cloudBright', 'bright', v => (v > 0 ? '+' : '') + v], ['cloudContrast', 'contrast', v => v + '%'], ['cloudOpacity', 'opacity', v => v + '%']]) { $(id).value = s[name]; $(id).nextElementSibling.textContent = text(s[name]); }
  $('cloudDense').value = String(cloudMillions);
  $('cloudHide').textContent = s.hidden ? 'Show' : 'Hide';
}
{
  const set_ = more => { const one = extras.picked; if (one) extras.change(one.key, more); };
  const number = id => { const v = parseFloat($(id).value); return isFinite(v) ? v : null; };
  $('cloudMode').onchange = () => set_({ mode: $('cloudMode').value });
  $('cloudRamp').onchange = () => set_({ ramp: $('cloudRamp').value });
  $('cloudLow').onchange = () => set_({ low: number('cloudLow') });
  $('cloudHigh').onchange = () => set_({ high: number('cloudHigh') });
  $('cloudEvery').onchange = () => set_({ every: Math.max(0, number('cloudEvery') || 0) });
  $('cloudWhole').onclick = () => set_({ low: null, high: null, every: 0 });
  $('cloudPlain').oninput = () => set_({ plain: $('cloudPlain').value });
  for (const [id, name] of [['cloudSize', 'size'], ['cloudBright', 'bright'], ['cloudContrast', 'contrast'], ['cloudOpacity', 'opacity']]) $(id).oninput = () => set_({ [name]: +$(id).value });
  $('cloudHide').onclick = () => { const one = extras.picked; if (one) { extras.change(one.key, { hidden: !one.set.hidden }); if (one.set.hidden) hint('Hidden. Right click on nothing: Show point clouds.'); } };
  $('cloudFit').onclick = fit;
  $('cloudUsual').onclick = () => set_({ mode: 'scan', ramp: 'rainbow', low: null, high: null, every: 0, size: 2, bright: 0, contrast: 100, opacity: 100 });
  $('cloudClose').onclick = () => extras.select(null);
  $('cloudDense').onchange = () => {
    cloudMillions = +$('cloudDense').value || 4;
    try { localStorage.setItem('cloudMillions', cloudMillions); } catch { /* not kept */ }
    tell({ type: 'cloudDensity', millions: cloudMillions });
    hint('Asked Revit for the point clouds with up to ' + cloudMillions + ' million points. They come when Revit has read them.');
  };
  // Typing in its boxes is not the view's keys.
  for (const id of ['cloudLow', 'cloudHigh', 'cloudEvery']) $(id).onkeydown = e => e.stopPropagation();
}
if (host) host.addEventListener('message', e => { if (e.data && e.data.type !== 'load') note('heard ' + e.data.type); hear(e.data); });
// For the app's own checks.
window.viewer = {
  light, drawings, settings, card, get set() { return set; }, get pace() { return { ease, easy, ratio: gl.getPixelRatio() }; }, pace_: pace, redraw, gl, keyOf: i => home[i].key, paintNow() { sync(); render(true); extras.render(gl, camera()); }, extras,
  get tintCount() { return tintCount; }, T, hear, setMode, setStyle, go, fit, under, startPoints, ptsAim, ptsClick, ptsKey, get pts() { return pts; }, get editNow() { return edit; }, get tool() { return tool; }, axisV, gizmoMiddle, project, eye, pick, cutAt, boxRound, uncut, shift, straight, hideKind, isolateKind, vanish, showAll, unIsolate, spare, cuts, models, toggle, elementMenu, menu, measure, canvas,
  get box() { return box; }, get whole() { return whole; }, get rows() { return rows; }, code: i => dots[i * 4 + 3], size: i => [...boxes.slice(i * 6, i * 6 + 6)], cell,
  stop() { if (glide) glide.at = -1e6; },
  get rbox() { return rbox; }, get auto() { return auto; }, pullBox, letGoBox, setTool, edit, letGoGizmo, issue, probe, sel, get can() { return can; }, get speed() { return set.speed; }, rboxOn(on) { rboxOn = on; redraw(); }, get fov() { return eye.fov; },
  get measures() { return measures; }, setMeasureKind, clearMeasures, partTris, nearest, get recolour() { return recolour; }, get recolourCount() { return recolourCount; }, colourOnes, colourKind, resetColours, openClash, runClash, get clash() { return clash; }, get clashFound() { return clashFound; }, focusClash, clashTabTo, showRulesets, editParam, get propLines() { return propLines; }, stopMeasure, aimLaser, get mLive() { return mLive; }, filterMembers, setMembers, importLibrary, clashSave, libraryRows, xlsxOf, xlsxRead, csvRows, showFilters, newFilter, fact, rateClash, stepClash, placeSpheres, get clashOn() { return clashOn; }, undoRedo, showProps, fillProps,
  alongAxis, sampleLux, runTool, get fams() { return fams; }, get famsAsked() { return famsAsked; }, startPlacing, stopPlacing, aimAt, placeHere, get placing() { return placing; }, contacts, turnSelected, fromRevit, get insertAt() { return insertAt; }, get frontPaused() { return frontPaused; }, get luxPoints() { return luxPoints; }, get luxMarks() { return luxMarks; }, buildLuxMarks, planAxes, get luxSpacing() { return luxSpacing; }, get mode() { return mode; }, get pending() { return pending; },
  get lamps() { return { all: allLamps().length, webs: lampWebs, used: light.uniforms.lampCount.value }; },
  get state() { const n = [0, 0, 0, 0]; each(i => n[dots[i * 4 + 3] & 3]++); return { models: models.size, total, rows: rows.length, gone: n[0], ghost: n[1], solid: n[2] + n[3], spared: count(i => dots[i * 4 + 3] & 4), cuts: cuts.length, boxed: !!box, style }; },
};
settings();
let kept = null;
try { kept = localStorage.getItem('display'); } catch { /* not remembered */ }
setStyle(kept || 'category');
setMode('orbit');
showCuts(); fillModels(); fill();
resize();
requestAnimationFrame(frame);
tell({ type: 'ready' });
