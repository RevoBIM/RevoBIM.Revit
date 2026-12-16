// Reads an IFC's shapes with web-ifc, or an RVT's as Revit has written them out (I2rScene.cs), off the page's own thread, and sends them over in lumps the graphics card can take whole.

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

function send() {
  if (!used) return;
  const lump = { points: points.slice(0, corners * 3), normals: normals.slice(0, corners * 4), owners: owners.slice(0, corners), triangles: triangles.slice(0, used), box };
  postMessage({ type: 'lump', lump }, [lump.points.buffer, lump.normals.buffer, lump.owners.buffer, lump.triangles.buffer]);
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

/** Already in lumps: passed on as they come, so a big one never has to be in memory twice. */
async function written(url) {
  const answer = await fetch(url, { cache: 'no-store' });
  if (!answer.ok) throw new Error('The file could not be opened (' + answer.status + ')');
  const size = +answer.headers.get('content-length') || 0, reader = answer.body.getReader();
  let part = new Uint8Array(0), at = 0, gone = 0;
  const take = async count => {
    const out = new Uint8Array(count);
    for (let full = 0; full < count;) {
      if (at === part.length) {
        const { done, value } = await reader.read();
        if (done) throw new Error('The file is not whole');
        part = value; at = 0;
      }
      const some = Math.min(count - full, part.length - at);
      out.set(part.subarray(at, at + some), full);
      at += some; full += some;
    }
    gone += count;
    return out.buffer;
  };
  const number = async () => new Int32Array(await take(4))[0];
  if (new TextDecoder().decode(await take(8)) !== 'RVOBIM3D' || await number() !== 1) throw new Error('It was made by another version');
  for (;;) {
    const corners = await number();
    if (!corners) break;
    const used = await number();
    const lump = { box: [...new Float32Array(await take(24))], points: new Float32Array(await take(corners * 12)), normals: new Int8Array(await take(corners * 4)), owners: new Uint32Array(await take(corners * 4)), triangles: new Uint32Array(await take(used * 4)) };
    postMessage({ type: 'lump', lump }, [lump.points.buffer, lump.normals.buffer, lump.owners.buffer, lump.triangles.buffer]);
    if (size) postMessage({ type: 'progress', stage: 'Opening the model', share: Math.min(0.99, gone / size) });
  }
  const count = await number(), faces = await number();
  const boxes = new Float32Array(await take(count * 24)), colours = new Uint32Array(await take(count * 4));
  postMessage({ type: 'done', ids: Uint32Array.from({ length: count }, (_, index) => index + 1), boxes, colours, faces });
}

onmessage = async e => {
  let api, model = -1;
  try {
    if (/\.r3d$/i.test(e.data.url)) { await written(e.data.url); return; }
    const { IfcAPI } = await import('./lib/web-ifc-api.js');
    let bytes = await read(e.data.url);
    postMessage({ type: 'progress', stage: 'Understanding the file', share: 0.12 });
    api = new IfcAPI();
    api.SetWasmPath(new URL('./lib/', import.meta.url).href, true);
    await api.Init(undefined, true);
    api.SetLogLevel(6);
    model = api.OpenModelFromCallback((from, count) => bytes.subarray(from, from + count), { COORDINATE_TO_ORIGIN: true, CIRCLE_SEGMENTS: 10, MEMORY_LIMIT: 3758096384 });
    if (model < 0) throw new Error('This kind of IFC is not understood by the viewer');
    bytes = null;

    const ids = [], boxes = [], colours = [];
    let away = null, total = 0, told = 0, faces = 0;
    fresh(MOST);
    api.StreamAllMeshes(model, (mesh, at, all) => {
      const index = ids.length;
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
        // Numbers this far from nought lose their small digits on the graphics card, so everything is measured from the first corner.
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
      total = all;
      const now = Date.now();
      if (now - told > 150) { told = now; postMessage({ type: 'progress', stage: 'Building the shapes: ' + (at + 1).toLocaleString('en-GB') + ' of ' + all.toLocaleString('en-GB'), share: 0.15 + 0.85 * (at + 1) / all }); }
    });
    send();
    postMessage({ type: 'done', ids: Uint32Array.from(ids), boxes: Float32Array.from(boxes), colours: Uint32Array.from(colours), faces });
  } catch (error) {
    const text = String(error && error.message || error);
    postMessage({ type: 'failed', text: /memory|alloc|abort|bounds/i.test(text) ? 'This model is too big for the 3D viewer (' + text + ')' : text });
  }
  // The thread is ended by the page, and all its memory with it.
};
