// Reads a Revit model's shapes and its list of elements, as Revit has written them out (I2rScene.cs), off the page's own thread. The shapes are
// already in lumps that the graphics card can take whole: they are passed on as they come, so a big model is never in memory twice.

async function list(url) {
  const answer = await fetch(url, { cache: 'no-store' });
  if (!answer.ok) throw new Error('Its list could not be opened (' + answer.status + ')');
  const lines = (await answer.text()).split(/\r?\n/);
  if (lines[0] !== 'RevoBIM review 2') throw new Error('It was read by another version');
  const count = +lines[1].split('\t')[5];
  // The ninth: the colour the view gives it (CoordScape: view filters and overrides), "#rrggbb" or empty.
  // 15 since CoordScape 1.11: the system's type, name and classification, the workset, Mark and Comments after the colour.
  const columns = Array.from({ length: 15 }, () => new Array(count));
  for (let i = 0; i < count; i++) {
    const cells = (lines[i + 2] || '').split('\t');
    for (let c = 0; c < 15; c++) columns[c][i] = cells[c] || '';
  }
  return columns;
}

/** The file as it comes (read while it is drawn), or, read ahead, whole: either way a reader of its parts and its size. */
async function open(url) {
  const answer = await fetch(url, { cache: 'no-store' });
  if (!answer.ok) throw new Error('The file could not be opened (' + answer.status + ')');
  return { size: +answer.headers.get('content-length') || 0, reader: answer.body.getReader() };
}
async function whole(url) {
  const answer = await fetch(url, { cache: 'no-store' });
  if (!answer.ok) throw new Error('The file could not be opened (' + answer.status + ')');
  const bytes = new Uint8Array(await answer.arrayBuffer());
  let given = false;
  return { size: bytes.length, reader: { read: async () => given ? { done: true } : (given = true, { done: false, value: bytes }) } };
}

/** first: the number of the model's first element, as all models on show are numbered through. */
async function shapes(file, first, columns) {
  const { size, reader } = file;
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
  if (new TextDecoder().decode(await take(8)) !== 'RVOBIM3D' || await number() !== 2) throw new Error('It was read by another version');
  for (;;) {
    const corners = await number();
    if (!corners) break;
    const used = await number();
    const lump = { box: [...new Float32Array(await take(24))], points: new Float32Array(await take(corners * 12)), normals: new Int8Array(await take(corners * 4)),
                   owners: new Uint32Array(await take(corners * 4)), coats: new Uint8Array(await take(corners * 4)), triangles: new Uint32Array(await take(used * 4)), glass: false };
    for (let i = 0; i < corners; i++) { lump.owners[i] += first; if (lump.coats[i * 4 + 3] < 250) lump.glass = true; }
    postMessage({ type: 'lump', lump }, [lump.points.buffer, lump.normals.buffer, lump.owners.buffer, lump.coats.buffer, lump.triangles.buffer]);
    if (size) postMessage({ type: 'progress', share: Math.min(0.99, gone / size) });
  }
  const count = await number(), faces = await number();
  if (count !== columns[0].length) throw new Error('Its shapes and its list are not of one reading');
  postMessage({ type: 'done', count, faces, boxes: new Float32Array(await take(count * 24)), columns });
}

// Read now: the file as it comes. Read ahead (the page has more models waiting and the processor more cores): the list and the whole file are
// read at once, on a core of their own, while the model before is drawn; the numbering, known only when its turn comes, is given with "go".
let ahead = null;
onmessage = async e => {
  const d = e.data;
  try {
    if (d.type === 'ahead') { ahead = Promise.all([list(d.list), whole(d.url)]); ahead.catch(() => { /* said at go */ }); return; }
    if (d.type === 'go') { const [columns, file] = await ahead; ahead = null; await shapes(file, d.first, columns); return; }
    const columns = await list(d.list);
    await shapes(await open(d.url), d.first, columns);
  }
  catch (error) { postMessage({ type: 'failed', text: String(error && error.message || error) }); }
};
