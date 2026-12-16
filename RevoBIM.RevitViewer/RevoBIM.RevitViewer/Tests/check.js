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
    check('C takes the box away', !state().boxed && $('cutter').hidden);

    // How it is drawn.
    const last = { category: null, line: null, real: null };
    for (const one of Object.keys(last)) {
      document.querySelector(`button[data-style=${one}]`).click(); await stand(); await wait(250);
      last[one] = $('styleButton').textContent;
    }
    check('three displays: ' + Object.values(last).join(', '), Object.values(last).join() === 'Colour by category,Hidden line,Realistic');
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
  } catch (error) { out.push('FAIL ' + (error && error.stack || error)); }
  window.checked = out.join('\n');
})();
