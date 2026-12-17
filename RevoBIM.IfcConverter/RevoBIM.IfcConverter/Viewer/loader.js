// Reads an IFC's shapes with web-ifc, off the page's own thread, and sends them over in lumps the graphics card can take whole. A big file is
// shaped on several cores: helpers (this same file, as "part") open their own copy at the same time, each shapes its share of the elements,
// and this worker puts their lumps together in one numbering and one place. web-ifc itself runs on one thread.

const MOST = 400000; // corners in one lump
let points, normals, owners, triangles, corners, used, box;

function fresh(size) {
  points = new Float32Array(size * 3);
  normals = new Int8Array(size * 4);
  owners = new Uint32Array(size);
  triangles = new Uint32Array(size * 3);
  corners = used = 0;
  box = [Infinity, Infinity, Infinity, -Infinity, -Infinity, -Infinity];
}

const post = lump => postMessage({ type: 'lump', lump }, [lump.points.buffer, lump.normals.buffer, lump.owners.buffer, lump.triangles.buffer]);
let sink = post; // where a finished lump goes: on to the page, or kept to be put in place first
function send() {
  if (!used) return;
  sink({ points: points.slice(0, corners * 3), normals: normals.slice(0, corners * 4), owners: owners.slice(0, corners), triangles: triangles.slice(0, used), box });
  corners = used = 0;
  box = [Infinity, Infinity, Infinity, -Infinity, -Infinity, -Infinity];
}

async function read(url) {
  const answer = await fetch(url, { cache: 'no-store' });
  if (!answer.ok) throw new Error('The file could not be opened (' + answer.status + ')');
  const size = +answer.headers.get('content-length') || 0;
  if (!size) return new Uint8Array(await answer.arrayBuffer());
  const bytes = new Uint8Array(size);
  const reader = answer.body.getReader();
  let at = 0, told = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    bytes.set(value, at);
    at += value.length;
    if (at - told > size / 50) postMessage({ type: 'progress', stage: 'Reading the file', share: (told = at) / size * 0.1 });
  }
  return bytes.subarray(0, at);
}

async function start(web, bytes) {
  const api = new web.IfcAPI();
  api.SetWasmPath(new URL('./lib/', import.meta.url).href, true);
  await api.Init(undefined, true);
  api.SetLogLevel(6);
  const model = api.OpenModelFromCallback((from, count) => bytes.subarray(from, from + count), { COORDINATE_TO_ORIGIN: true, CIRCLE_SEGMENTS: 10, MEMORY_LIMIT: 3758096384 });
  if (model < 0) throw new Error('This kind of IFC is not understood by the viewer');
  return { api, model };
}

/**
 * Shapes the given elements (all, when none are given), numbered from first in the order they come; lumps go to into. Everything is measured
 * from the first corner (away), as numbers far from nought lose their small digits on the graphics card; web-ifc has moved the model near
 * nought first (moved), so where it really is is away - moved.
 */
function mesh(api, model, which, first, progress, into, startAway) {
  const ids = [], boxes = [], colours = [];
  let away = startAway || null, told = 0, faces = 0;
  sink = into;
  fresh(MOST);
  const take = (mesh, at, all) => {
    const index = first + ids.length;
    const own = [Infinity, Infinity, Infinity, -Infinity, -Infinity, -Infinity];
    let colour = 0xb0b0b0, some = false;
    const placed = mesh.geometries, count = placed.size();
    for (let g = 0; g < count; g++) {
      const one = placed.get(g), shape = api.GetGeometry(model, one.geometryExpressID);
      const v = api.GetVertexArray(shape.GetVertexData(), shape.GetVertexDataSize()), t = api.GetIndexArray(shape.GetIndexData(), shape.GetIndexDataSize());
      shape.delete();
      const n = v.length / 6;
      if (!n || !t.length) continue;
      if (!some) colour = (Math.round(one.color.x * 255) << 16) | (Math.round(one.color.y * 255) << 8) | Math.round(one.color.z * 255);
      some = true;
      if (corners + n > points.length / 3 || used + t.length > triangles.length) {
        send();
        const need = Math.max(MOST, n, Math.ceil(t.length / 3));
        if (need > points.length / 3 || points.length / 3 > MOST) fresh(need);
      }
      const m = one.flatTransformation;
      if (!away) away = [m[0] * v[0] + m[4] * v[1] + m[8] * v[2] + m[12], m[1] * v[0] + m[5] * v[1] + m[9] * v[2] + m[13], m[2] * v[0] + m[6] * v[1] + m[10] * v[2] + m[14]];
      for (let i = 0; i < n; i++) {
        const a = v[i * 6], b = v[i * 6 + 1], c = v[i * 6 + 2], p = corners + i;
        const x = m[0] * a + m[4] * b + m[8] * c + m[12] - away[0], y = m[1] * a + m[5] * b + m[9] * c + m[13] - away[1], z = m[2] * a + m[6] * b + m[10] * c + m[14] - away[2];
        points[p * 3] = x; points[p * 3 + 1] = y; points[p * 3 + 2] = z;
        if (x < own[0]) own[0] = x; if (y < own[1]) own[1] = y; if (z < own[2]) own[2] = z;
        if (x > own[3]) own[3] = x; if (y > own[4]) own[4] = y; if (z > own[5]) own[5] = z;
        const d = v[i * 6 + 3], f = v[i * 6 + 4], h = v[i * 6 + 5];
        const nx = m[0] * d + m[4] * f + m[8] * h, ny = m[1] * d + m[5] * f + m[9] * h, nz = m[2] * d + m[6] * f + m[10] * h;
        const long = 127 / (Math.hypot(nx, ny, nz) || 1);
        normals[p * 4] = nx * long; normals[p * 4 + 1] = ny * long; normals[p * 4 + 2] = nz * long;
        owners[p] = index;
      }
      for (let i = 0; i < t.length; i++) triangles[used + i] = t[i] + corners;
      corners += n;
      used += t.length;
      faces += t.length / 3;
      for (let i = 0; i < 3; i++) { box[i] = Math.min(box[i], own[i]); box[i + 3] = Math.max(box[i + 3], own[i + 3]); }
    }
    if (some) { ids.push(mesh.expressID); boxes.push(...own); colours.push(colour); }
    const now = Date.now();
    if (now - told > 150) { told = now; progress(at + 1, all); }
  };
  if (which) api.StreamMeshes(model, which, take); else api.StreamAllMeshes(model, take);
  send();
  points = normals = owners = triangles = null;
  sink = post;
  const moved = api.GetCoordinationMatrix(model);
  return { ids, boxes, colours, faces, away, moved: [moved[12], moved[13], moved[14]] };
}

/** How many cores shape a file of this size: none extra for a small one, and as many as memory allows (each opens the file whole). */
function partsFor(size) {
  if (size < 8e6 || size > 250e6) return 1;
  const cores = navigator.hardwareConcurrency || 2, memory = (navigator.deviceMemory || 4) * 1e9;
  return Math.max(1, Math.min(4, cores - 2, Math.floor(memory / (size * 20))));
}

/** The elements StreamAllMeshes would shape (element classes, but openings and spaces), dealt out in turn into k groups; null when too few. */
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

/** A helper on a core of its own: opens its own copy of the file and shapes group n of k. Its lumps are kept until their numbers are known. */
function helper(bytes, k, n, report) {
  const worker = new Worker(new URL('./loader.js', import.meta.url), { type: 'module' }), lumps = [];
  const done = new Promise(resolve => {
    const end = got => { worker.terminate(); resolve(got); };
    worker.onmessage = e => {
      const got = e.data;
      if (got.type === 'lump') lumps.push(got.lump);
      else if (got.type === 'progress') report(got.at, got.all);
      else if (got.type === 'part') end({ ...got, lumps });
      else if (got.type === 'failed') end({ failed: got.text, n });
    };
    worker.onerror = e => { e.preventDefault(); end({ failed: e.message || 'stopped', n }); };
  });
  const copy = bytes.slice();
  worker.postMessage({ type: 'part', bytes: copy, k, n }, [copy.buffer]);
  return { done, stop() { worker.terminate(); } };
}

onmessage = async e => {
  const d = e.data;
  if (d.type === 'part') {
    try {
      const web = await import('./lib/web-ifc-api.js'), { api, model } = await start(web, d.bytes);
      d.bytes = null;
      const groups = share(web, api, model, d.k);
      const got = groups ? mesh(api, model, groups[d.n], 0, (at, all) => postMessage({ type: 'progress', at, all }), post) : { ids: [], boxes: [], colours: [], faces: 0, away: null, moved: [0, 0, 0] };
      postMessage({ type: 'part', ids: got.ids, boxes: got.boxes, colours: got.colours, faces: got.faces, away: got.away, moved: got.moved });
    } catch (error) { postMessage({ type: 'failed', text: String(error && error.message || error) }); }
    return;
  }
  try {
    const web = await import('./lib/web-ifc-api.js');
    let bytes = await read(d.url);
    postMessage({ type: 'progress', stage: 'Understanding the file', share: 0.12 });
    const k = partsFor(bytes.length), done = new Array(k).fill(0), of = new Array(k).fill(1);
    const progress = (n, at, all) => {
      done[n] = at; of[n] = all;
      const a = done.reduce((x, y) => x + y, 0), b = of.reduce((x, y) => x + y, 0);
      postMessage({ type: 'progress', stage: 'Building the shapes: ' + a.toLocaleString('en-GB') + ' of ' + b.toLocaleString('en-GB') + (done.length > 1 ? ' (on ' + done.length + ' cores)' : ''), share: 0.15 + 0.85 * a / b });
    };
    let helpers = Array.from({ length: k - 1 }, (_, n) => helper(bytes, k, n + 1, (at, all) => progress(n + 1, at, all)));
    const { api, model } = await start(web, bytes);
    bytes = null;
    const groups = k > 1 ? share(web, api, model, k) : null;
    if (!groups) { helpers.forEach(one => one.stop()); helpers = []; done.length = of.length = 1; }

    // This worker's own share goes straight on to the page; the helpers' come after it, once they are done.
    const own = mesh(api, model, groups ? groups[0] : null, 0, (at, all) => progress(0, at, all), post), parts = [];
    for (const got of await Promise.all(helpers.map(one => one.done))) {
      if (!got.failed) { parts.push(got); continue; }
      // A helper that could not (memory, most likely): its share is shaped here after all.
      const kept = [], again = mesh(api, model, groups[got.n], 0, () => { /* nearly done */ }, lump => kept.push(lump), own.away);
      const moved = api.GetCoordinationMatrix(model);
      parts.push({ ...again, moved: [moved[12], moved[13], moved[14]], lumps: kept });
    }
    const ref = own.away ? own : parts.find(one => one.away) || own;
    const { ids, boxes, colours } = own;
    let faces = own.faces;
    for (const got of parts) {
      if (!got.ids.length) continue;
      const base = ids.length, shift = [0, 1, 2].map(i => (got.away[i] - got.moved[i]) - (ref.away[i] - ref.moved[i]));
      for (const lump of got.lumps) {
        for (let i = 0; i < lump.owners.length; i++) lump.owners[i] += base;
        for (let i = 0; i < lump.points.length; i++) lump.points[i] += shift[i % 3];
        for (let i = 0; i < 6; i++) lump.box[i] += shift[i % 3];
        post(lump);
      }
      ids.push(...got.ids); colours.push(...got.colours);
      for (let i = 0; i < got.boxes.length; i++) boxes.push(got.boxes[i] + shift[i % 3]);
      faces += got.faces;
    }
    postMessage({ type: 'done', ids: Uint32Array.from(ids), boxes: Float32Array.from(boxes), colours: Uint32Array.from(colours), faces, cores: done.length });
  } catch (error) {
    const text = String(error && error.message || error);
    postMessage({ type: 'failed', text: /memory|alloc|abort|bounds/i.test(text) ? 'This model is too big for the 3D viewer (' + text + ')' : text });
  }
  // The thread is ended by the page, and all its memory with it.
};