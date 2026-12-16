// Reads a Revit model's shapes and its list of elements, as Revit has written them out (I2rScene.cs), off the page's own thread. The shapes are
// already in lumps that the graphics card can take whole: they are passed on as they come, so a big model is never in memory twice.

async function list(url) {
  const answer = await fetch(url, { cache: 'no-store' });
  if (!answer.ok) throw new Error('Its list could not be opened (' + answer.status + ')');
  const lines = (await answer.text()).split(/\r?\n/);
  if (lines[0] !== 'RevoBIM review 2') throw new Error('It was read by another version');
  const count = +lines[1].split('\t')[5];
  const columns = Array.from({ length: 8 }, () => new Array(count));
  for (let i = 0; i < count; i++) {
    const cells = (lines[i + 2] || '').split('\t');
    for (let c = 0; c < 8; c++) columns[c][i] = cells[c] || '';
  }
  return columns;
}

/** first: the number of the model's first element, as all models on show are numbered through. */
async function shapes(url, first, columns) {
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

onmessage = async e => {
  try { await shapes(e.data.url, e.data.first, await list(e.data.list)); }
  catch (error) { postMessage({ type: 'failed', text: String(error && error.message || error) }); }
};
