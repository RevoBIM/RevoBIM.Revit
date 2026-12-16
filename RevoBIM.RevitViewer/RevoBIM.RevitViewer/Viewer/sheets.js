// The models' 2D sheets: a list with a small picture of each at the side, and one of them over the whole window to zoom and slide about.
// The app draws the PDFs (SheetPictures.cs): the whole sheet once, and then what is on show again as sharp as the screen can have it.

const $ = id => document.getElementById(id);

export function sheets({ make, tell, models }) {
  let open = true, now = null, shown = []; // now: the sheet over the window, shown: those in the list
  try { open = localStorage.getItem('sheets') !== 'closed'; } catch { /* open then */ }

  // ============================================================ the list

  const withSheets = () => [...models.values()].filter(m => m.drawings);
  function fill() {
    const all = withSheets(), any = all.some(m => m.drawings.sheets.length);
    $('sheetsButton').disabled = !all.length;
    $('sheetsButton').classList.toggle('on', open && all.length > 0);
    $('sheets').hidden = !open || !all.length;
    if ($('sheets').hidden) return;
    const words = $('sheetFind').value.trim().toLowerCase(), at = $('sheetList').scrollTop, parts = [];
    shown = [];
    for (const m of all) {
      const d = m.drawings;
      if (all.length > 1) parts.push(make('div', 'book', m.name, m.name));
      const ask = (text, label) => { const div = make('div', 'empty', text), b = make('button', '', label); b.onclick = () => tell({ type: 'sheets', key: m.key }); div.append(document.createElement('br'), b); return div; };
      if (!d.read) { parts.push(ask('The sheets of this model have not been read yet. Revit makes them, in the background.', 'Read the sheets...')); continue; }
      if (!d.all) { parts.push(make('div', 'empty', 'This model has no sheets.')); continue; }
      const fit = d.sheets.filter(s => !words || (s.number + ' ' + s.name + ' ' + s.revision).toLowerCase().includes(words));
      for (const s of fit) {
        const one = { key: m.key, model: m.name, url: d.url + s.file, ...s };
        if (s.file) shown.push(one);
        parts.push(card(one));
      }
      if (!fit.length && words) parts.push(make('div', 'empty', 'No sheet fits the search.'));
      if (!d.finished) parts.push(ask('Reading stopped after ' + d.sheets.length + ' of ' + d.all + ' sheets.', 'Read them all...'));
    }
    $('sheetList').replaceChildren(...parts);
    $('sheetList').scrollTop = at;
    const number = all.reduce((n, m) => n + m.drawings.sheets.length, 0), links = all.reduce((n, m) => n + m.drawings.links, 0);
    const told = all.filter(m => m.drawings.read && m.drawings.all), published = told.filter(m => m.drawings.published).length;
    $('sheetCount').textContent = any ? number.toLocaleString('en-GB') : '';
    $('sheetFind').hidden = !any;
    $('sheetNote').textContent = !told.length ? '' : (published === told.length ? 'The sheets in the Publish Settings.' : published ? 'The sheets in the Publish Settings, or all sheets where a model has none set.' : 'All sheets: no sheets are ticked in Publish Settings.') +
      (links ? ' ' + links + (links === 1 ? ' linked model was' : ' linked models were') + ' not found, so the sheets are without ' + (links === 1 ? 'it.' : 'them.') : '');
  }
  function card(s) {
    const b = make('button', 'sheet', undefined, s.number + ' ' + s.name + (s.trouble ? '\n' + s.trouble : '\nClick to open it over the whole window'));
    const picture = make('span', 'thumb');
    if (s.file) { const image = new Image(); image.loading = 'lazy'; image.alt = ''; image.src = s.url + '?small=1'; image.onerror = () => picture.classList.add('none'); picture.append(image); } else picture.classList.add('none');
    const text = make('span', 'text');
    text.append(make('b', '', s.number), make('span', 'name', s.name), make('span', 'rev', s.trouble ? 'Could not be read' : s.revision ? 'Revision ' + s.revision : ''));
    b.append(picture, text);
    b.disabled = !s.file;
    b.onclick = () => show(s);
    return b;
  }
  $('sheetFind').oninput = fill;
  $('sheetsButton').onclick = $('sheetsClose').onclick = () => { open = !open; try { localStorage.setItem('sheets', open ? 'open' : 'closed'); } catch { /* not remembered */ } fill(); };

  // ============================================================ one of them

  const canvas = $('paperView'), pen = canvas.getContext('2d');
  // x, y: where the sheet's corner is on the screen; scale: dots of the screen to one of the sheet (96 to the inch on paper).
  let x = 0, y = 0, scale = 1, wide = 1, high = 1, page = null, base = null, crisp = null, fitted = true, turn = 0, later = 0, asked = false;
  const room = () => [canvas.clientWidth, canvas.clientHeight];
  function draw() {
    if (asked) return;
    asked = true;
    requestAnimationFrame(() => {
      asked = false;
      const [w, h] = room(), dots = devicePixelRatio;
      if (canvas.width !== Math.round(w * dots) || canvas.height !== Math.round(h * dots)) { canvas.width = Math.round(w * dots); canvas.height = Math.round(h * dots); }
      pen.setTransform(dots, 0, 0, dots, 0, 0);
      pen.clearRect(0, 0, w, h);
      if (!page) return;
      pen.fillStyle = '#fff';
      pen.shadowColor = 'rgba(0,0,0,.45)'; pen.shadowBlur = 16 * dots;
      pen.fillRect(x, y, wide * scale, high * scale);
      pen.shadowColor = 'transparent';
      pen.imageSmoothingQuality = 'high';
      if (base) pen.drawImage(base, x, y, wide * scale, high * scale);
      if (crisp) pen.drawImage(crisp.bits, x + crisp.x * scale, y + crisp.y * scale, crisp.wide * scale, crisp.high * scale);
      $('paperZoom').textContent = Math.round(scale * 100) + '%';
    });
  }
  const get = async (s, query) => {
    const answer = await fetch(s.url + '?' + new URLSearchParams(query));
    if (answer.status === 204) return null; // something newer was asked for
    if (!answer.ok) throw new Error(await answer.text() || 'It could not be drawn (' + answer.status + ')');
    const [w, h] = (answer.headers.get('x-size') || '1 1').split(' ').map(Number);
    return { w, h, bits: await createImageBitmap(await answer.blob()) };
  };
  async function show(s) {
    now = s; page = null; turn++;
    if (base) base.close(); base = null;
    if (crisp) crisp.bits.close(); crisp = null;
    $('paper').hidden = false;
    $('paperName').textContent = s.number + '  ' + s.name;
    $('paperName').title = s.model + (s.revision ? '\nRevision ' + s.revision : '');
    const at = shown.findIndex(one => one.url === s.url);
    $('paperAt').textContent = at < 0 ? '' : (at + 1) + ' of ' + shown.length;
    $('paperBack').disabled = at <= 0; $('paperOn').disabled = at < 0 || at >= shown.length - 1;
    $('paperWait').textContent = 'Drawing the sheet...'; $('paperWait').hidden = false;
    draw(); canvas.focus();
    try {
      const got = await get(s, { wide: 2400 });
      if (now !== s || !got) { if (got) got.bits.close(); return; }
      page = s; base = got.bits; wide = got.w; high = got.h;
      $('paperWait').hidden = true;
      fit();
    } catch (error) { if (now === s) $('paperWait').textContent = 'This sheet could not be drawn. ' + error.message; }
  }
  function step(by) { const at = now ? shown.findIndex(one => one.url === now.url) : -1; if (at >= 0 && shown[at + by]) show(shown[at + by]); }
  function close() { now = page = null; turn++; $('paper').hidden = true; if (base) base.close(); if (crisp) crisp.bits.close(); base = crisp = null; }

  /** The part on show again, at the screen's own sharpness, once the sheet stands still. */
  function settle() {
    draw();
    clearTimeout(later);
    later = setTimeout(async () => {
      const s = page, [w, h] = room(), dots = devicePixelRatio;
      if (!s || !base || base.width >= wide * scale * dots * 0.98) return;
      const x0 = Math.max(0, -x / scale), y0 = Math.max(0, -y / scale), x1 = Math.min(wide, (w - x) / scale), y1 = Math.min(high, (h - y) / scale);
      if (x1 - x0 < 1 || y1 - y0 < 1) return;
      const mine = ++turn, dw = Math.round((x1 - x0) * scale * dots), dh = Math.round((y1 - y0) * scale * dots);
      try {
        const got = await get(s, { x: x0, y: y0, w: x1 - x0, h: y1 - y0, wide: dw, high: dh, turn: mine });
        if (!got) return;
        if (page !== s || mine !== turn) { got.bits.close(); return; }
        if (crisp) crisp.bits.close();
        crisp = { bits: got.bits, x: x0, y: y0, wide: x1 - x0, high: y1 - y0 };
        draw();
      } catch { /* the whole sheet's picture stays */ }
    }, 110);
  }
  /** Some of the sheet is always left to get hold of. */
  function keep() { const [w, h] = room(), m = 60; x = Math.min(w - m, Math.max(m - wide * scale, x)); y = Math.min(h - m, Math.max(m - high * scale, y)); }
  function fit() { const [w, h] = room(); fitted = true; scale = Math.min((w - 40) / wide, (h - 40) / high); x = (w - wide * scale) / 2; y = (h - high * scale) / 2; settle(); }
  function across() { const [w] = room(); fitted = false; scale = (w - 40) / wide; x = 20; y = 20; settle(); }
  function zoom(f, px, py) {
    if (!page) return;
    const [w, h] = room(), least = Math.min((w - 40) / wide, (h - 40) / high) * 0.5, to = Math.min(Math.max(scale * f, least), 24), g = to / scale;
    if (px === undefined) { px = w / 2; py = h / 2; }
    x = px - (px - x) * g; y = py - (py - y) * g; scale = to; fitted = false;
    keep(); settle();
  }

  $('paperClose').onclick = close;
  $('paperBack').onclick = () => step(-1); $('paperOn').onclick = () => step(1);
  $('paperFit').onclick = fit; $('paperWide').onclick = across;
  $('paperLess').onclick = () => zoom(1 / 1.4); $('paperMore').onclick = () => zoom(1.4);
  canvas.addEventListener('wheel', e => { e.preventDefault(); zoom(Math.pow(0.85, Math.sign(e.deltaY) * Math.min(3, Math.max(1, Math.abs(e.deltaY) / 100))), ...at(e)); }, { passive: false });
  // By the window, as offsetX goes wrong with a scaled screen.
  const at = e => { const edge = canvas.getBoundingClientRect(); return [e.clientX - edge.left, e.clientY - edge.top]; };
  let held = null;
  canvas.addEventListener('pointerdown', e => { e.preventDefault(); canvas.focus(); held = at(e); try { canvas.setPointerCapture(e.pointerId); } catch { /* let go already */ } canvas.classList.add('held'); });
  canvas.addEventListener('pointermove', e => { if (!held || !page) return; const to = at(e); x += to[0] - held[0]; y += to[1] - held[1]; held = to; fitted = false; keep(); settle(); });
  for (const end of ['pointerup', 'pointercancel']) canvas.addEventListener(end, () => { held = null; canvas.classList.remove('held'); });
  canvas.addEventListener('dblclick', fit);
  canvas.oncontextmenu = e => e.preventDefault();
  new ResizeObserver(() => { if (!page) return; if (fitted) fit(); else { keep(); settle(); } }).observe(canvas);
  addEventListener('keydown', e => {
    if ($('paper').hidden || e.ctrlKey || e.altKey) return;
    const move = { ArrowLeft: [80, 0], ArrowRight: [-80, 0], ArrowUp: [0, 80], ArrowDown: [0, -80] }[e.key];
    if (e.key === 'Escape') close();
    else if (e.key === 'PageDown') step(1);
    else if (e.key === 'PageUp') step(-1);
    else if (e.key === '+' || e.key === '=') zoom(1.4);
    else if (e.key === '-') zoom(1 / 1.4);
    else if (e.key === 'f' || e.key === 'F' || e.key === 'Home') fit();
    else if (move && page) { x += move[0]; y += move[1]; fitted = false; keep(); settle(); }
    else { e.stopImmediatePropagation(); return; } // nothing of the model's behind it
    e.preventDefault(); e.stopImmediatePropagation();
  }, true);

  return {
    fill, show, close, zoom, fit, step,
    /** A model was taken out of the view. */
    gone() { if (now && !models.has(now.key)) close(); fill(); },
    get list() { return shown; },
    get state() { return { open: !$('sheets').hidden, shown: shown.length, up: page && page.number, scale, x, y, wide, high, base: base && base.width, crisp: crisp && { x: crisp.x, y: crisp.y, wide: crisp.wide, dots: crisp.bits.width } }; },
  };
}
