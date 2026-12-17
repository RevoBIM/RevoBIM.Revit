// Reads an IFC with web-ifc, off the page's own thread: its shapes, in lumps the graphics card can take whole, and the list of its elements with
// the same columns as loader.js gives for what Revit or Navisworks has read. A big file is shaped on several cores: this worker shares its
// element classes out to helpers (this same file, as "part"), each opening the file for itself and shaping its share, and puts their lumps
// together in one numbering and one place. web-ifc itself runs on one thread.

const MOST = 400000, FOOT = 0.3048; // MOST: corners in one lump
const INF = () => [Infinity, Infinity, Infinity, -Infinity, -Infinity, -Infinity];
let points, normals, owners, coats, triangles, corners, used, box, glass;

function fresh(size) {
  points = new Float32Array(size * 3); normals = new Int8Array(size * 4); owners = new Uint32Array(size); coats = new Uint8Array(size * 4); triangles = new Uint32Array(size * 3);
  corners = used = 0; box = INF(); glass = false;
}
const post = lump => postMessage({ type: 'lump', lump }, [lump.points.buffer, lump.normals.buffer, lump.owners.buffer, lump.coats.buffer, lump.triangles.buffer]);
let sink = post; // where a finished lump goes: on to the page, or kept to be put in place first
function send() {
  if (!used) return;
  sink({ box, glass, points: points.slice(0, corners * 3), normals: normals.slice(0, corners * 4), owners: owners.slice(0, corners), coats: coats.slice(0, corners * 4), triangles: triangles.slice(0, used) });
  corners = used = 0; box = INF(); glass = false;
}
const tell = share => postMessage({ type: 'progress', share });

async function read(url) {
  const answer = await fetch(url, { cache: 'no-store' });
  if (!answer.ok) throw new Error('The file could not be opened (' + answer.status + ')');
  const size = +answer.headers.get('content-length') || 0;
  if (!size) return new Uint8Array(await answer.arrayBuffer());
  const bytes = new Uint8Array(size), reader = answer.body.getReader();
  let at = 0, told = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    bytes.set(value, at);
    at += value.length;
    if (at - told > size / 50) tell((told = at) / size * 0.1);
  }
  return bytes.subarray(0, at);
}

const text = value => value && value.value !== undefined && value.value !== null ? String(value.value) : '';
const number = value => value === null || value === undefined ? null : typeof value === 'object' ? (value.value === null || value.value === undefined ? null : +value.value) : +value;
const many = value => Array.isArray(value) ? value : value ? [value] : [];

/** All lines of one class, or none: a file can have a line that cannot be read, and that must cost only itself. */
function* lines(api, model, code) {
  const ids = api.GetLineIDsWithType(model, code);
  for (let n = 0; n < ids.size(); n++) {
    let one = null;
    try { one = api.GetLine(model, ids.get(n)); } catch { /* left out */ }
    if (one) yield one;
  }
}

/** kinds: by IFC class in capitals, its name as it is spelt and the Revit category it becomes. */
function list(web, api, model, ids, kinds) {
  const parent = new Map(), level = new Map(), typeName = new Map(), types = new Map();
  for (const [code, whole, parts] of [[web.IFCRELAGGREGATES, 'RelatingObject', 'RelatedObjects'], [web.IFCRELNESTS, 'RelatingObject', 'RelatedObjects'], [web.IFCRELCONTAINEDINSPATIALSTRUCTURE, 'RelatingStructure', 'RelatedElements']])
    for (const one of lines(api, model, code)) for (const part of many(one[parts])) if (one[whole]) parent.set(part.value, one[whole].value);
  for (const one of lines(api, model, web.IFCBUILDINGSTOREY)) level.set(one.expressID, text(one.Name) || text(one.LongName) || 'Level ' + one.expressID);
  for (const one of lines(api, model, web.IFCRELDEFINESBYTYPE)) {
    if (!one.RelatingType) continue;
    const id = one.RelatingType.value;
    if (!typeName.has(id)) { try { typeName.set(id, text(api.GetLine(model, id).Name)); } catch { typeName.set(id, ''); } }
    for (const part of many(one.RelatedObjects)) types.set(part.value, typeName.get(id));
  }
  const levelOf = id => { for (let n = 0; id !== undefined && n < 50; n++, id = parent.get(id)) if (level.has(id)) return level.get(id); return ''; };
  const columns = Array.from({ length: 8 }, () => new Array(ids.length));
  ids.forEach((id, n) => {
    let one = {};
    try { one = api.GetLine(model, id) || {}; } catch { /* only its shape, then */ }
    const code = String(api.GetNameFromTypeCode(api.GetLineType(model, id)) || 'IFC'), [name, category] = kinds[code.toUpperCase()] || [code, code];
    const tag = text(one.Tag), type = types.get(id) || text(one.ObjectType);
    // What Revit exports has its element's id for a tag.
    [/^\d+$/.test(tag) ? tag : '#' + id, category, '', type, text(one.Name) || type || name, name, levelOf(id), text(one.GlobalId)].forEach((value, c) => { columns[c][n] = value; });
    if (n % 2000 === 0) tell(0.9 + 0.1 * n / ids.length);
  });
  return columns;
}

/** How many metres a length of the file is. */
function metres(web, api, model, unit) {
  const prefix = { EXA: 1e18, PETA: 1e15, TERA: 1e12, GIGA: 1e9, MEGA: 1e6, KILO: 1e3, HECTO: 100, DECA: 10, DECI: 0.1, CENTI: 0.01, MILLI: 1e-3, MICRO: 1e-6, NANO: 1e-9 };
  if (unit.type === web.IFCSIUNIT) return prefix[text(unit.Prefix)] || 1;
  if (!unit.ConversionFactor) return 1;
  const factor = api.GetLine(model, unit.ConversionFactor.value), base = api.GetLine(model, factor.UnitComponent.value);
  return (number(factor.ValueComponent) || 1) * metres(web, api, model, base);
}

/** Where the file's origin is on the map (east, north, height, feet) and the way its X points there, when it says so (IfcMapConversion). Otherwise its own coordinates are taken for the shared ones. */
function shared(web, api, model) {
  const none = [0, 0, 0, 1, 0];
  try {
    const ids = api.GetLineIDsWithType(model, web.IFCMAPCONVERSION);
    if (!ids.size()) return none;
    const map = api.GetLine(model, ids.get(0));
    let unit = null;
    const crs = map.TargetCRS && api.GetLine(model, map.TargetCRS.value);
    if (crs && crs.MapUnit) unit = metres(web, api, model, api.GetLine(model, crs.MapUnit.value));
    if (unit === null) {
      unit = 1;
      for (const all of lines(api, model, web.IFCUNITASSIGNMENT)) for (const ref of many(all.Units)) { const one = api.GetLine(model, ref.value); if (text(one.UnitType) === 'LENGTHUNIT') unit = metres(web, api, model, one); }
    }
    const x = number(map.XAxisAbscissa), y = number(map.XAxisOrdinate), long = Math.hypot(x === null ? 1 : x, y || 0) || 1;
    const out = [...[map.Eastings, map.Northings, map.OrthogonalHeight].map(one => (number(one) || 0) * unit / FOOT), (x === null ? 1 : x) / long, (y || 0) / long];
    return out.every(Number.isFinite) ? out : none;
  } catch { return none; }
}

async function start(web, bytes) {
  const api = new web.IfcAPI();
  api.SetWasmPath(new URL('./lib/', import.meta.url).href, true);
  await api.Init(undefined, true);
  api.SetLogLevel(6);
  const model = api.OpenModelFromCallback((from, count) => bytes.subarray(from, from + count), { COORDINATE_TO_ORIGIN: true, CIRCLE_SEGMENTS: 12, MEMORY_LIMIT: 3758096384 });
  if (model < 0) throw new Error('This kind of IFC is not understood');
  return { api, model };
}

/**
 * Shapes the elements of the given IFC classes (all, when none are given), numbered from first in the order they come; lumps go to sink.
 * Everything is measured from the first corner (away), as numbers far from nought lose their small digits on the graphics card; web-ifc
 * has moved the model near nought first (moved), so its real place is away - moved.
 */
function mesh(api, model, types, first, progress, into, startAway) {
  const ids = [], boxes = [];
  let away = startAway || null, told = 0, faces = 0;
  sink = into;
  fresh(MOST);
  const one = (mesh, at, all) => {
    const own = INF(), placed = mesh.geometries, count = placed.size();
    let some = false;
    for (let g = 0; g < count; g++) {
      const one = placed.get(g), shape = api.GetGeometry(model, one.geometryExpressID);
      const v = api.GetVertexArray(shape.GetVertexData(), shape.GetVertexDataSize()), t = api.GetIndexArray(shape.GetIndexData(), shape.GetIndexDataSize());
      shape.delete();
      const n = v.length / 6;
      if (!n || !t.length) continue;
      some = true;
      if (corners + n > points.length / 3 || used + t.length > triangles.length) {
        send();
        const need = Math.max(MOST, n, Math.ceil(t.length / 3));
        if (need > points.length / 3 || points.length / 3 > MOST) fresh(need);
      }
      const m = one.flatTransformation, skin = [one.color.x, one.color.y, one.color.z, one.color.w].map(value => Math.round(Math.max(0, Math.min(1, value)) * 255));
      if (skin[3] < 250) glass = true;
      if (!away) away = [m[0] * v[0] + m[4] * v[1] + m[8] * v[2] + m[12], m[1] * v[0] + m[5] * v[1] + m[9] * v[2] + m[13], m[2] * v[0] + m[6] * v[1] + m[10] * v[2] + m[14]];
      for (let i = 0; i < n; i++) {
        const a = v[i * 6], b = v[i * 6 + 1], c = v[i * 6 + 2], p = corners + i;
        const x = m[0] * a + m[4] * b + m[8] * c + m[12] - away[0], y = m[1] * a + m[5] * b + m[9] * c + m[13] - away[1], z = m[2] * a + m[6] * b + m[10] * c + m[14] - away[2];
        points[p * 3] = x; points[p * 3 + 1] = y; points[p * 3 + 2] = z;
        if (x < own[0]) own[0] = x; if (y < own[1]) own[1] = y; if (z < own[2]) own[2] = z;
        if (x > own[3]) own[3] = x; if (y > own[4]) own[4] = y; if (z > own[5]) own[5] = z;
        const d = v[i * 6 + 3], f = v[i * 6 + 4], h = v[i * 6 + 5];
        const nx = m[0] * d + m[4] * f + m[8] * h, ny = m[1] * d + m[5] * f + m[9] * h, nz = m[2] * d + m[6] * f + m[10] * h, long = 127 / (Math.hypot(nx, ny, nz) || 1);
        normals[p * 4] = nx * long; normals[p * 4 + 1] = ny * long; normals[p * 4 + 2] = nz * long;
        owners[p] = first + ids.length;
        coats[p * 4] = skin[0]; coats[p * 4 + 1] = skin[1]; coats[p * 4 + 2] = skin[2]; coats[p * 4 + 3] = skin[3];
      }
      for (let i = 0; i < t.length; i++) triangles[used + i] = t[i] + corners;
      corners += n; used += t.length; faces += t.length / 3;
      for (let i = 0; i < 3; i++) { box[i] = Math.min(box[i], own[i]); box[i + 3] = Math.max(box[i + 3], own[i + 3]); }
    }
    if (some) { ids.push(mesh.expressID); boxes.push(...own); }
    const now = Date.now();
    if (now - told > 150) { told = now; progress((at + 1) / all); }
  };
  if (types) api.StreamMeshes(model, types, one); else api.StreamAllMeshes(model, one);
  send();
  points = normals = owners = coats = triangles = null;
  sink = post;
  const moved = api.GetCoordinationMatrix(model);
  return { ids, boxes, faces, away, moved: [moved[12], moved[13], moved[14]] };
}

/** How many cores shape a file of this size: none extra for a small one, and as many as memory allows (each opens the file whole). */
function partsFor(size, asked) {
  if (asked) return asked;
  if (size < 8e6 || size > 250e6) return 1;
  const cores = navigator.hardwareConcurrency || 2, memory = (navigator.deviceMemory || 4) * 1e9;
  return Math.max(1, Math.min(4, cores - 2, Math.floor(memory / (size * 20))));
}

/**
 * The elements StreamAllMeshes would shape (those of the element classes, but openings and spaces), dealt out in turn into k groups, so
 * that each has some of every class and about as much work; null when there are too few to be worth it.
 */
function share(web, api, model, k) {
  const out = new Set([web.IFCOPENINGELEMENT, web.IFCSPACE, web.IFCOPENINGSTANDARDCASE]), groups = Array.from({ length: k }, () => []);
  let n = 0;
  for (const type of api.GetAllTypesOfModel(model).map(one => one.typeID)) {
    if (out.has(type) || !api.IsIfcElement(type)) continue;
    const ids = api.GetLineIDsWithType(model, type);
    for (let i = 0; i < ids.size(); i++) groups[n++ % k].push(ids.get(i));
  }
  return n >= k * 50 ? groups : null;
}

/**
 * A helper on a core of its own: it opens its own copy of the file at the same time as this worker does, works out the same groups and
 * shapes group n of k. Its lumps are kept until their numbers are known.
 */
function helper(bytes, k, n, report) {
  const types = { k, n };
  const worker = new Worker(new URL('./ifc.js', import.meta.url), { type: 'module' }), lumps = [];
  const done = new Promise(resolve => {
    const end = got => { worker.terminate(); resolve(got); };
    worker.onmessage = e => {
      const got = e.data;
      if (got.type === 'lump') lumps.push(got.lump);
      else if (got.type === 'progress') report(got.share);
      else if (got.type === 'part') end({ ...got, lumps });
      else if (got.type === 'failed') end({ failed: got.text, types });
    };
    worker.onerror = e => { e.preventDefault(); end({ failed: e.message || 'stopped', types }); };
  });
  const copy = bytes.slice();
  worker.postMessage({ type: 'part', bytes: copy, k, n }, [copy.buffer]);
  return { done, stop() { worker.terminate(); } };
}

onmessage = async e => {
  const d = e.data;
  if (d.type === 'part') {
    // A helper: its share, numbered from nought; the worker that asked puts it in its place.
    try {
      const web = await import('./lib/web-ifc-api.js'), { api, model } = await start(web, d.bytes);
      d.bytes = null;
      const groups = share(web, api, model, d.k);
      const began = Date.now(), got = groups ? mesh(api, model, groups[d.n], 0, at => postMessage({ type: 'progress', share: at }), post) : { ids: [], boxes: [], faces: 0, away: null, moved: [0, 0, 0] };
      postMessage({ type: 'part', ids: got.ids, boxes: got.boxes, faces: got.faces, away: got.away, moved: got.moved, took: Date.now() - began });
    } catch (error) { postMessage({ type: 'failed', text: String(error && error.message || error) }); }
    return;
  }
  try {
    const { url, first, kinds } = d, web = await import('./lib/web-ifc-api.js');
    let bytes = await read(url);
    if (!new TextDecoder('latin1').decode(bytes.subarray(0, 400)).includes('ISO-10303-21')) throw new Error('It is not an IFC file, or it is damaged.');
    tell(0.12);
    // The helpers open the file while this worker does.
    const k = partsFor(bytes.length, d.parts), shares = new Array(k).fill(0);
    const progress = (n, at) => { shares[n] = at; tell(0.15 + 0.75 * shares.reduce((a, b) => a + b, 0) / shares.length); };
    let helpers = Array.from({ length: k - 1 }, (_, n) => helper(bytes, k, n + 1, at => progress(n + 1, at)));
    const { api, model } = await start(web, bytes);
    bytes = null;
    const started = Date.now(), groups = k > 1 ? share(web, api, model, k) : null;
    if (!groups) { helpers.forEach(one => one.stop()); helpers = []; shares.length = 1; }

    // This worker's own share goes straight on to the page; the helpers' come after it, once they are done.
    const own = mesh(api, model, groups ? groups[0] : null, first, at => progress(0, at), post), ownTook = Date.now() - started;
    const parts = [];
    for (const got of await Promise.all(helpers.map(one => one.done))) {
      if (!got.failed) { parts.push(got); continue; }
      // A helper that could not (memory, most likely): its share is shaped here after all.
      const kept = [], again = mesh(api, model, groups[got.types.n], 0, () => { /* nearly done */ }, lump => kept.push(lump), own.away);
      const moved = api.GetCoordinationMatrix(model);
      parts.push({ ...again, moved: [moved[12], moved[13], moved[14]], lumps: kept });
    }
    const ref = own.away ? own : parts.find(one => one.away);
    if (!ref) throw new Error('There is nothing in it to draw');
    const ids = own.ids, boxes = own.boxes;
    let faces = own.faces;
    for (const got of parts) {
      if (!got.ids.length) continue;
      const base = first + ids.length, shift = [0, 1, 2].map(i => (got.away[i] - got.moved[i]) - (ref.away[i] - ref.moved[i]));
      for (const lump of got.lumps) {
        for (let i = 0; i < lump.owners.length; i++) lump.owners[i] += base;
        for (let i = 0; i < lump.points.length; i++) lump.points[i] += shift[i % 3];
        for (let i = 0; i < 6; i++) lump.box[i] += shift[i % 3];
        post(lump);
      }
      ids.push(...got.ids);
      for (let i = 0; i < got.boxes.length; i++) boxes.push(got.boxes[i] + shift[i % 3]);
      faces += got.faces;
    }
    // web-ifc has moved it all near nought first: that is undone here, to know where the model really lies. Metres with Y up become feet with Z up.
    const real = [0, 1, 2].map(axis => (ref.away[axis] - ref.moved[axis]) / FOOT);
    postMessage({ type: 'done', count: ids.length, faces, boxes: Float32Array.from(boxes), columns: list(web, api, model, ids, kinds), origin: [real[0], -real[2], real[1]], shared: shared(web, api, model),
                  cores: shares.length, shaped: Date.now() - started, took: [ownTook, ...parts.map(one => one.took || 0)] });
  } catch (error) {
    const said = String(error && error.message || error);
    postMessage({ type: 'failed', text: /memory|alloc|abort|bounds/i.test(said) ? 'It is too big for the 3D viewer (' + said + ')' : said });
  }
  // The thread is ended by the page, and all its memory with it.
};