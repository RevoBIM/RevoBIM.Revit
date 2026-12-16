// Reads an IFC with web-ifc, off the page's own thread: its shapes, in lumps the graphics card can take whole, and the list of its elements with
// the same columns as loader.js gives for what Revit or Navisworks has read.

const MOST = 400000, FOOT = 0.3048; // MOST: corners in one lump
const INF = () => [Infinity, Infinity, Infinity, -Infinity, -Infinity, -Infinity];
let points, normals, owners, coats, triangles, corners, used, box, glass;

function fresh(size) {
  points = new Float32Array(size * 3); normals = new Int8Array(size * 4); owners = new Uint32Array(size); coats = new Uint8Array(size * 4); triangles = new Uint32Array(size * 3);
  corners = used = 0; box = INF(); glass = false;
}
function send() {
  if (!used) return;
  const lump = { box, glass, points: points.slice(0, corners * 3), normals: normals.slice(0, corners * 4), owners: owners.slice(0, corners), coats: coats.slice(0, corners * 4), triangles: triangles.slice(0, used) };
  postMessage({ type: 'lump', lump }, [lump.points.buffer, lump.normals.buffer, lump.owners.buffer, lump.coats.buffer, lump.triangles.buffer]);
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

onmessage = async e => {
  try {
    const { url, first, kinds } = e.data, web = await import('./lib/web-ifc-api.js');
    let bytes = await read(url);
    if (!new TextDecoder('latin1').decode(bytes.subarray(0, 400)).includes('ISO-10303-21')) throw new Error('It is not an IFC file, or it is damaged.');
    tell(0.12);
    const api = new web.IfcAPI();
    api.SetWasmPath(new URL('./lib/', import.meta.url).href, true);
    await api.Init(undefined, true);
    api.SetLogLevel(6);
    const model = api.OpenModelFromCallback((from, count) => bytes.subarray(from, from + count), { COORDINATE_TO_ORIGIN: true, CIRCLE_SEGMENTS: 12, MEMORY_LIMIT: 3758096384 });
    if (model < 0) throw new Error('This kind of IFC is not understood');
    bytes = null;

    const ids = [], boxes = [];
    let away = null, told = 0, faces = 0;
    fresh(MOST);
    api.StreamAllMeshes(model, (mesh, at, all) => {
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
        // Numbers this far from nought lose their small digits on the graphics card, so everything is measured from the first corner.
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
      if (now - told > 150) { told = now; tell(0.15 + 0.75 * (at + 1) / all); }
    });
    send();
    points = normals = owners = coats = triangles = null;
    if (!ids.length) throw new Error('There is nothing in it to draw');
    // web-ifc has moved it all near nought first: that is undone here, to know where the model really lies. Metres with Y up become feet with Z up.
    const moved = api.GetCoordinationMatrix(model), real = [0, 1, 2].map(axis => (away[axis] - moved[12 + axis]) / FOOT);
    postMessage({ type: 'done', count: ids.length, faces, boxes: Float32Array.from(boxes), columns: list(web, api, model, ids, kinds), origin: [real[0], -real[2], real[1]], shared: shared(web, api, model) });
  } catch (error) {
    const said = String(error && error.message || error);
    postMessage({ type: 'failed', text: /memory|alloc|abort|bounds/i.test(said) ? 'It is too big for the 3D viewer (' + said + ')' : said });
  }
  // The thread is ended by the page, and all its memory with it.
};