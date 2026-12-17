// Clash Analysis (CoordScape 1.9): runs the tests of a ruleset away from the page, so the view keeps moving.
// In: { type: 'run', tests: [{ id, name, kind: 'hard' | 'clearance', tolerance, clearance (metres), a: [index], b: [index], ignore: ['cat', 'model', ...] }],
//       parts: { index: { tris: Float32Array (world, metres), box: [6], cat, model, fam, sys, level: what a pair is left out for having alike } } }
// Out: { type: 'progress', share, text } ... then { type: 'done', clashes: [{ test, a, b, d, at: [x, y, z], depth }] }.
import { prepare, distance, inside, overlap } from './geom.js';

onmessage = e => {
  const d = e.data;
  if (d.type !== 'run') return;
  const ready = new Map(), clashes = [];
  const of = i => { if (!ready.has(i)) { const p = d.parts[i]; ready.set(i, p && p.tris.length ? prepare(p.tris) : null); } return ready.get(i); };
  let done = 0, last = 0;
  const all = d.tests.reduce((n, t) => n + t.a.length, 0) || 1;
  for (const test of d.tests) {
    const reach = test.kind === 'clearance' ? test.clearance : 0;
    // Sweep along X: the B boxes in order of their low X, each A box looks only at those that can reach it.
    const bs = test.b.filter(i => d.parts[i]).sort((x, y) => d.parts[x].box[0] - d.parts[y].box[0]);
    const lows = Float64Array.from(bs, i => d.parts[i].box[0]), widest = bs.reduce((w, i) => Math.max(w, d.parts[i].box[3] - d.parts[i].box[0]), 0);
    const seen = new Set();
    for (const a of test.a) {
      done++;
      const now = Date.now();
      if (now - last > 250) { last = now; postMessage({ type: 'progress', share: done / all, text: test.name + ': ' + clashes.length + ' clashes so far' }); }
      const pa = d.parts[a];
      if (!pa) continue;
      const ab = pa.box;
      // The first B whose low X could still reach this A box.
      let lo = 0, hi = lows.length;
      while (lo < hi) { const mid = (lo + hi) >> 1; if (lows[mid] < ab[0] - reach - widest) lo = mid + 1; else hi = mid; }
      for (let k = lo; k < bs.length && lows[k] <= ab[3] + reach; k++) {
        const b = bs[k];
        if (b === a) continue;
        const pb = d.parts[b], bb = pb.box;
        if (bb[3] < ab[0] - reach || bb[1] > ab[4] + reach || bb[4] < ab[1] - reach || bb[2] > ab[5] + reach || bb[5] < ab[2] - reach) continue;
        if (test.ignore && test.ignore.some(k => pa[k] && pa[k] === pb[k])) continue;
        const key = a < b ? a + ',' + b : b + ',' + a;
        if (seen.has(key)) continue;
        seen.add(key);
        const A = of(a), B = of(b);
        if (!A || !B) continue;
        let r = distance(A, B, 0, reach + 1e-6);
        let depth = 0;
        if (!r.p) {
          // No surfaces meet: one may still be wholly inside the other.
          const inB = bb[0] <= ab[0] && bb[1] <= ab[1] && bb[2] <= ab[2] && bb[3] >= ab[3] && bb[4] >= ab[4] && bb[5] >= ab[5] && inside(B, Array.from(A.tris.subarray(0, 3)));
          const inA = !inB && ab[0] <= bb[0] && ab[1] <= bb[1] && ab[2] <= bb[2] && ab[3] >= bb[3] && ab[4] >= bb[4] && ab[5] >= bb[5] && inside(A, Array.from(B.tris.subarray(0, 3)));
          if (!inB && !inA) continue;
          const c = inB ? ab : bb;
          r = { d: 0, p: [(c[0] + c[3]) / 2, (c[1] + c[4]) / 2, (c[2] + c[5]) / 2] };
        }
        if (r.d <= 0) depth = overlap(ab, bb);
        if (test.kind === 'hard' && (r.d > 0 || depth < test.tolerance)) continue;
        if (test.kind === 'clearance' && r.d > reach) continue;
        const at = r.d > 0 && r.q ? [(r.p[0] + r.q[0]) / 2, (r.p[1] + r.q[1]) / 2, (r.p[2] + r.q[2]) / 2] : r.p;
        clashes.push({ test: test.id, a, b, d: r.d, depth, at });
      }
      // Keep the memory down: a triangle set is made again if it is wanted again.
      if (ready.size > 4000) ready.clear();
    }
  }
  postMessage({ type: 'done', clashes });
};
