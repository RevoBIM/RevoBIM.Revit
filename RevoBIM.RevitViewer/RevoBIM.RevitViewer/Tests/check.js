// The page's own checks, on the two made-up models: RevoBIM.RevitViewer.exe --view sample <png> <this file>. publish.ps1 runs them.
(async () => {
  const v = window.viewer, $ = id => document.getElementById(id), out = [], wait = ms => new Promise(done => setTimeout(done, ms));
  const check = (what, ok) => out.push((ok ? 'PASS ' : 'FAIL ') + what);
  const row = name => [...document.querySelectorAll('.row')].find(div => div.dataset.key === name), state = () => v.state;
  const stand = async () => { await wait(60); v.stop(); await wait(120); };
  const all = () => [...Array(v.state.total).keys()], of = name => all().filter(i => v.cell(i, 1) === name);
  const press = (key, more) => document.querySelector('canvas').dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...more }));
  const middle = i => { const s = v.size(i); return new v.T.Vector3((s[0] + s[3]) / 2, (s[1] + s[4]) / 2, (s[2] + s[5]) / 2); };
  const seen = p => { const q = v.project(p); return q && v.under(q[0], q[1], true); };
  const pointer = (type, target, x, y, more) => target.dispatchEvent(new PointerEvent(type, { clientX: x, clientY: y, bubbles: true, cancelable: true, pointerId: 1, isPrimary: true, ...more }));
  try {
    v.setStyle('category');
    const first = state();
    check('both models are on show: ' + first.total, first.models === 2 && first.total === 1499 + 90 && first.solid === first.total && document.querySelectorAll('.model').length === 2);
    check('one line for each category, of both: ' + first.rows, first.rows === 8 && row('Walls').querySelector('.count').textContent === String(of('Walls').length));

    row('Walls').click(); await stand();
    check('a click isolates', state().solid === of('Walls').length && state().ghost === state().total - of('Walls').length);
    row('Floors').dispatchEvent(new MouseEvent('click', { bubbles: true, ctrlKey: true })); await stand();
    check('Ctrl click adds', state().solid === of('Walls').length + of('Floors').length);
    $('none').click();
    check('Clear brings the whole model back', state().solid === state().total);

    row('Walls').querySelector('.eye').click();
    check('the eye hides a category, in both models', state().gone === of('Walls').length && row('Walls').classList.contains('away'));
    row('Walls').querySelector('.eye').click();
    check('and shows it again', state().gone === 0);
    v.hideKind('Pipes'); v.vanish([0], true);
    check('a category and an element hidden', state().gone === of('Pipes').length + 1);
    document.querySelectorAll('.model .eye')[1].click();
    check('and a whole model', state().gone === of('Pipes').length + 1 + 90);
    $('show').click();
    check('Show all brings back everything', state().gone === 0);
    const menu = v.elementMenu({ index: 0, place: middle(0) }).map(item => item.text || item);
    check('a right click offers the category and the model', menu.includes('Category: Walls') && menu.some(text => text.startsWith('Model: ')));

    // A cut along the top of a floor, and one along the side of a wall.
    v.go('home', true); await stand();
    const floor = of('Floors').at(-1), size = v.size(floor), top = middle(floor); top.y = size[4];
    v.go('top', true); await stand();
    const on = seen(top);
    check('a point of the top of a floor is found', on && on.index === floor && on.face.y > 0.99);
    v.cutAt(on); await stand();
    check('a floor gives a horizontal cut, just over it', v.cuts.length === 1 && v.cuts[0].level && v.cuts[0].n.y === 1 && Math.abs(v.cuts[0].at.y - size[4]) < 0.02);
    check('the floor itself stays', seen(top) && seen(top).index === floor);
    v.shift(v.cuts[0], -0.5); await stand();
    const lower = seen(top);
    check('moved down, the floor is cut lower: ' + (lower && lower.place.y.toFixed(2)), lower && lower.place.y < size[4] - 0.4);
    v.toggle(v.spare.kinds, 'Floors'); await stand();
    check('floors left whole are not cut', seen(top).index === floor && Math.abs(seen(top).place.y - size[4]) < 0.01 && state().spared === of('Floors').length);
    v.toggle(v.spare.kinds, 'Floors');
    const was = v.cuts[0].at.y;
    document.querySelector('canvas').dispatchEvent(new WheelEvent('wheel', { deltaY: -100, ctrlKey: true, bubbles: true, cancelable: true }));
    check('Ctrl and the wheel move it', Math.abs(v.cuts[0].at.y - was - 0.1) < 1e-6);
    v.uncut();

    v.go('front', true); await stand();
    const wall = of('Walls').find(i => { const s = v.size(i), p = middle(i); p.z = s[5]; const hit = seen(p); return hit && hit.index === i && Math.abs(hit.face.z) > 0.9; });
    const side = wall === undefined ? null : middle(wall);
    if (side) { side.z = v.size(wall)[5]; v.cutAt(seen(side)); }
    check('a wall gives a vertical cut, on the side looked from', side && v.cuts.length === 1 && !v.cuts[0].level && v.cuts[0].n.z > 0.99);
    await stand();
    v.uncut();

    // The arrow of a box, dragged.
    v.go('home', true); await stand();
    v.boxRound([floor]); await stand();
    check('a box goes round an element', state().boxed && Math.abs(v.box.max.y - size[4] - 0.1) < 1e-5 && document.querySelectorAll('.grip').length === 6);
    const grip = document.querySelector('[data-grip=s4] .area').getBoundingClientRect(), x = grip.x + grip.width / 2, y = grip.y + grip.height / 2, high = v.box.max.y;
    pointer('pointerdown', document.querySelector('[data-grip=s4] .area'), x, y, { button: 0 });
    pointer('pointermove', v.canvas, x, y - 40); pointer('pointerup', v.canvas, x, y - 40, { button: 0 });
    check('its top arrow pulls it higher: ' + (v.box.max.y - high).toFixed(2), v.box.max.y > high + 0.05);
    await stand();
    check('what is outside the box is cut away', !seen(middle(of('Floors')[0])) || seen(middle(of('Floors')[0])).index !== of('Floors')[0]);
    press('c');
    await new Promise(r => setTimeout(r, 600)); // C waits a moment, in case it is CC (copy)
    check('C takes the box away', !state().boxed && $('cutter').hidden);

    // How it is drawn.
    const last = { category: null, line: null, shade: null, texture: null, real: null };
    for (const one of Object.keys(last)) {
      document.querySelector(`button[data-style=${one}]`).click(); await stand(); await wait(250);
      last[one] = $('styleButton').textContent;
    }
    check('five displays: ' + Object.values(last).join(', '), Object.values(last).join() === 'Colour by category,Hidden line,Shaded,Textured,Realistic');
    // CoordScape 1.8: edges over Shaded and Realistic, thicker lines, and the sun's shadows in Hidden line, all drawn without a fault.
    {
      const glc = v.gl.getContext(), faults = [];
      for (const [look, change] of [['shade', { edges: true, edgeWidth: 3 }], ['real', { edges: true, edgeWidth: 1 }], ['line', { lineShadows: true, edgeWidth: 2 }]]) {
        v.setStyle(look); v.settings(change); v.paintNow(); await wait(100); v.paintNow();
        const e = glc.getError(); if (e) faults.push(look + ' ' + e);
      }
      v.settings({ edges: false, edgeWidth: 1, lineShadows: false }); v.setStyle('real');
      check('the view filter colours are read for Shaded and Realistic: ' + v.tintCount, v.tintCount > 0);
      check('edges, thicker lines and Hidden line shadows draw' + (faults.length ? ': ' + faults.join(', ') : ''), !faults.length);
    }
    const colours = (p, more) => { const q = v.project(p), gl = v.gl.getContext(), dots = [], r = v.gl.getPixelRatio(); more && more(); v.paintNow(); for (let dx = -20; dx <= 20; dx += 4) { const four = new Uint8Array(4); gl.readPixels(Math.round((q[0] + dx) * r), Math.round(gl.drawingBufferHeight - q[1] * r), 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, four); dots.push([...four].slice(0, 3)); } return dots; };
    const mean = dots => dots.flat().reduce((a, b) => a + b, 0) / dots.length / 3;

    // The wall's own picture, and the light.
    const brick = of('Walls').find(i => v.models.get(v.keyOf(i)).name.includes('Services')) ?? of('Walls')[0];
    v.setStyle('texture'); v.go('front', true); v.pick(brick); v.fit(); await stand(); v.pick(-1); await stand(); await wait(300);
    const s5 = v.size(brick), face = middle(brick); face.z = s5[5];
    const bricks = colours(face), spread = Math.max(...bricks.map(c => c[0])) - Math.min(...bricks.map(c => c[0]));
    check('a wall shows the picture of its material: ' + bricks.slice(0, 4).join(' / '), bricks.some(c => c[0] > c[2] + 40) && spread > 15);
    v.setStyle('real'); v.go('home', true); await stand(); await wait(250);
    const seenOf = () => { v.paintNow(); const gl = v.gl.getContext(), w = gl.drawingBufferWidth, h = gl.drawingBufferHeight, all = new Uint8Array(w * h * 4); gl.readPixels(0, 0, w, h, gl.RGBA, gl.UNSIGNED_BYTE, all); let n = 0; for (let i = 3; i < all.length; i += 4) if (all[i] === 255) n++; return [n, gl.getError()]; };
    const lit = seenOf(); v.setStyle('category'); await stand(); const flat = seenOf(); v.setStyle('real');
    check('Realistic draws all that is there: ' + lit + ' of ' + flat, lit[0] > flat[0] * 0.9 && flat[0] > 1000 && lit[1] === 0);
    v.go('front', true); v.pick(brick); v.fit(); await stand(); v.pick(-1);
    v.settings({ from: 180, high: 45, sun: 100, shadows: false }); await stand(); await wait(250);
    const sun = mean(colours(face)); v.settings({ from: 0 }); await stand(); const back = mean(colours(face));
    check('the sun lights the side it is on: ' + sun.toFixed(0) + ' against ' + back.toFixed(0), sun > back + 15);
    // Level ground beside something tall: in its shadow with a low sun.
    v.settings({ from: 180, high: 45, shadows: true, mirror: false }); v.go('home', true); await stand();
    const floors = of('Floors'), low = middle(floors[3]); low.y = v.size(floors[3])[4];
    v.go('top', true); await stand(); await wait(250);
    const lightOn = v.light.uniforms.shadesOn; lightOn.value = false; const open = mean(colours(low)); lightOn.value = true; const shaded = mean(colours(low));
    v.settings({ high: 12 }); await stand(); await wait(250); const under = mean(colours(low));
    check('shadows fall: ' + [open, shaded, under].map(n => n.toFixed(0)).join(', '), under < open - 10 && shaded <= open + 1);
    v.settings({ from: 215, high: 50, shadows: true, mirror: true });

    // Behind the model.
    $('settingsButton').click();
    document.querySelector('[data-back=white]').click();
    check('another background', getComputedStyle($('stage')).backgroundColor === 'rgb(255, 255, 255)' && JSON.parse(localStorage.getItem('settings')).back === 'white');
    document.querySelector('[data-back=own]').click(); $('backTop').value = '#204060'; $('backTop').oninput(); $('backBlend').checked = false; $('backBlend').onchange();
    check('any colour', getComputedStyle($('stage')).backgroundColor === 'rgb(32, 64, 96)');
    $('settingsUsual').click(); $('settingsClose').click();
    check('and back to the standard one', $('stage').style.background === '' && $('settings').hidden);
    check('drawn by a graphics card: ' + v.card.name, !v.card.soft);
    for (let n = 0; n < 12; n++) v.pace_(60);
    check('frames that take long make it less sharp while it moves', v.pace.ease < 0.7); for (let n = 0; n < 900; n++) v.pace_(10);
    check('and sharp again when there is time to spare', v.pace.ease === 1);

    // The sheets.
    const d = v.drawings;
    if (!d.state.open) $('sheetsButton').click();
    check('the sheets are listed: ' + d.state.shown, d.state.open && d.state.shown === 5 && document.querySelectorAll('.sheet').length === 6 && document.querySelectorAll('.sheet:disabled').length === 1);
    check('a model without any offers to read them', [...document.querySelectorAll('#sheetList button')].some(b => b.textContent.startsWith('Read the sheets')));
    $('sheetFind').value = 'm-102'; $('sheetFind').oninput(); check('searched', d.state.shown === 1); $('sheetFind').value = ''; $('sheetFind').oninput();
    document.querySelector('.sheet').click();
    for (let n = 0; n < 100 && !d.state.up; n++) await wait(50);
    const whole = d.state, paper = $('paperView');
    check('one opens over the whole window: ' + whole.up + ', ' + whole.base + ' dots', whole.up === 'M-101' && whole.base === 2400 && paper.clientWidth === innerWidth);
    for (let n = 0; n < 8; n++) paper.dispatchEvent(new WheelEvent('wheel', { deltaY: -300, clientX: 400, clientY: 400, bubbles: true, cancelable: true }));
    for (let n = 0; n < 100 && !d.state.crisp; n++) await wait(50);
    const in_ = d.state;
    check('the wheel zooms in, and what is on show is drawn again sharp: ' + in_.scale.toFixed(1), in_.scale > whole.scale * 4 && in_.crisp && Math.abs(in_.crisp.dots - in_.crisp.wide * in_.scale * devicePixelRatio) < 3);
    pointer('pointerdown', paper, 500, 400, { button: 0 }); pointer('pointermove', paper, 560, 370); pointer('pointerup', paper, 560, 370, { button: 0 });
    check('a drag slides it: ' + [in_.x, d.state.x, in_.y, d.state.y].map(Math.round), Math.abs(d.state.x - in_.x - 60) < 1 && Math.abs(d.state.y - in_.y + 30) < 1);
    paper.dispatchEvent(new KeyboardEvent('keydown', { key: 'PageDown', bubbles: true, cancelable: true }));
    for (let n = 0; n < 100 && d.state.up !== 'M-102'; n++) await wait(50);
    check('Page Down is the next sheet', d.state.up === 'M-102' && $('paperAt').textContent === '2 of 5');
    paper.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
    check('Esc goes back to the model', $('paper').hidden && v.state.models === 2);
    $('way').value = 3; $('way').onchange();
    check('the list by level', state().rows === 2 && !!row('Level 1'));
    $('way').value = 0; $('way').onchange();
    v.setStyle('category');

    // A model put somewhere else takes its elements along.
    const moved = all().at(-1), before = v.size(moved), key = [...v.models.keys()][1], at = v.models.get(key).at.slice();
    v.hear({ type: 'places', places: [{ key, at: [at[0] + 10, at[1] + 2, at[2] - 3, at[3]] }] });
    check('a model can be placed again', Math.abs(v.size(moved)[0] - before[0] - 10) < 1e-3 && Math.abs(v.size(moved)[4] - before[4] - 2) < 1e-3);
    v.hear({ type: 'places', places: [{ key, at: [at[0], at[1], at[2], at[3] + Math.PI / 2] }] });
    const s = v.size(moved);
    check('and turned', Math.abs((s[3] - s[0]) - (before[5] - before[2])) < 1e-3);
    v.hear({ type: 'places', places: [{ key, at }] });
    v.go('home', true); await stand();

    // Those with materials and those without: placed, read again and closed.
    for (const one of [...v.models.values()]) {
      const n = one.first + 3, was = v.size(n), lies = one.at.slice(), has = one.finish ? 'with materials' : 'without materials', count = one.count;
      v.hear({ type: 'places', places: [{ key: one.key, at: [lies[0] + 10, lies[1], lies[2], lies[3]] }] });
      const now = v.size(n);
      check('a model ' + has + ' keeps its elements when placed', now.every((x, i) => Math.abs(x - was[i] - (i % 3 ? 0 : 10)) < 1e-3));
      v.hear({ type: 'load', key: one.key, name: one.name, url: one.url, list: one.list, skins: one.skins, drawings: one.drawings, about: one.about });
      for (let i = 0; i < 200 && !(v.models.get(one.key) && v.models.get(one.key) !== one); i++) { v.hear({ type: 'at', key: one.key, at: lies, how: one.how }); await wait(50); }
      const fresh = v.models.get(one.key);
      check('and can be read again', !!fresh && fresh !== one && fresh.count === count && state().models === 2);
    }
    v.hear({ type: 'remove', key: [...v.models.keys()][0] });
    check('one is closed, the other stays', state().models === 1 && v.models.size === 1);
    v.hear({ type: 'remove', key: [...v.models.keys()][0] });
    check('and the last one', state().models === 0);
  } catch (error) { out.push('FAIL ' + (error && error.stack || error)); }
  window.checked = out.join('\n');
})();
