// Distances and contact between elements' triangles (CoordScape 1.9): the shortest distance measure and Clash Analysis.
// Pure numbers, no three.js, so the clash worker and the page share it. Triangles are flat arrays of 9 numbers each, in metres.

/** A triangle set ready to be searched: its triangles, each one's box, and a tree of boxes over them. */
export function prepare(tris) {
  const n = tris.length / 9, boxes = new Float32Array(n * 6), order = new Uint32Array(n);
  const box = [Infinity, Infinity, Infinity, -Infinity, -Infinity, -Infinity];
  for (let t = 0; t < n; t++) {
    order[t] = t;
    for (let k = 0; k < 3; k++) {
      const a = tris[t * 9 + k], b = tris[t * 9 + 3 + k], c = tris[t * 9 + 6 + k];
      boxes[t * 6 + k] = Math.min(a, b, c); boxes[t * 6 + 3 + k] = Math.max(a, b, c);
      box[k] = Math.min(box[k], boxes[t * 6 + k]); box[3 + k] = Math.max(box[3 + k], boxes[t * 6 + 3 + k]);
    }
  }
  const nodes = [];
  // A node: [minx, miny, minz, maxx, maxy, maxz, first, count, left, right]; a leaf holds up to 8 triangles.
  const build = (first, count) => {
    const b = [Infinity, Infinity, Infinity, -Infinity, -Infinity, -Infinity];
    for (let i = first; i < first + count; i++) { const t = order[i]; for (let k = 0; k < 3; k++) { b[k] = Math.min(b[k], boxes[t * 6 + k]); b[3 + k] = Math.max(b[3 + k], boxes[t * 6 + 3 + k]); } }
    const at = nodes.length;
    nodes.push([...b, first, count, -1, -1]);
    if (count <= 8) return at;
    const axis = [0, 1, 2].sort((x, y) => (b[3 + y] - b[y]) - (b[3 + x] - b[x]))[0];
    const part = Array.from(order.subarray(first, first + count)).sort((x, y) => (boxes[x * 6 + axis] + boxes[x * 6 + 3 + axis]) - (boxes[y * 6 + axis] + boxes[y * 6 + 3 + axis]));
    order.set(part, first);
    const half = count >> 1;
    nodes[at][8] = build(first, half);
    nodes[at][9] = build(first + half, count - half);
    return at;
  };
  if (n) build(0, n);
  return { tris, n, boxes, order, nodes, box };
}

const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
const add = (a, b, s) => [a[0] + b[0] * s, a[1] + b[1] * s, a[2] + b[2] * s];
const corner = (tris, t, k) => [tris[t * 9 + k * 3], tris[t * 9 + k * 3 + 1], tris[t * 9 + k * 3 + 2]];

/** The point of a triangle nearest a point (Ericson, Real-Time Collision Detection 5.1.5). */
function nearestOnTriangle(p, a, b, c) {
  const ab = sub(b, a), ac = sub(c, a), ap = sub(p, a);
  const d1 = dot(ab, ap), d2 = dot(ac, ap);
  if (d1 <= 0 && d2 <= 0) return a;
  const bp = sub(p, b), d3 = dot(ab, bp), d4 = dot(ac, bp);
  if (d3 >= 0 && d4 <= d3) return b;
  const vc = d1 * d4 - d3 * d2;
  if (vc <= 0 && d1 >= 0 && d3 <= 0) return add(a, ab, d1 / (d1 - d3));
  const cp = sub(p, c), d5 = dot(ab, cp), d6 = dot(ac, cp);
  if (d6 >= 0 && d5 <= d6) return c;
  const vb = d5 * d2 - d1 * d6;
  if (vb <= 0 && d2 >= 0 && d6 <= 0) return add(a, ac, d2 / (d2 - d6));
  const va = d3 * d6 - d5 * d4;
  if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return add(b, sub(c, b), (d4 - d3) / ((d4 - d3) + (d5 - d6)));
  const denom = 1 / (va + vb + vc), v = vb * denom, w = vc * denom;
  return add(add(a, ab, v), ac, w);
}

/** The nearest points of two segments (Ericson 5.1.9). */
function nearestOfSegments(p1, q1, p2, q2) {
  const d1 = sub(q1, p1), d2 = sub(q2, p2), r = sub(p1, p2), a = dot(d1, d1), e = dot(d2, d2), f = dot(d2, r);
  let s, t;
  if (a <= 1e-12 && e <= 1e-12) return [p1, p2];
  if (a <= 1e-12) { s = 0; t = Math.min(1, Math.max(0, f / e)); }
  else {
    const c = dot(d1, r);
    if (e <= 1e-12) { t = 0; s = Math.min(1, Math.max(0, -c / a)); }
    else {
      const b = dot(d1, d2), denom = a * e - b * b;
      s = denom > 1e-12 ? Math.min(1, Math.max(0, (b * f - c * e) / denom)) : 0;
      t = (b * s + f) / e;
      if (t < 0) { t = 0; s = Math.min(1, Math.max(0, -c / a)); }
      else if (t > 1) { t = 1; s = Math.min(1, Math.max(0, (b - c) / a)); }
    }
  }
  return [add(p1, d1, s), add(p2, d2, t)];
}

/** Where a segment goes through a triangle, or null. */
function segmentThrough(p, q, a, b, c) {
  const ab = sub(b, a), ac = sub(c, a), qp = sub(p, q), n = cross(ab, ac), d = dot(qp, n);
  if (Math.abs(d) < 1e-14) return null;
  const ap = sub(p, a);
  let t = dot(ap, n);
  if (d > 0 ? t < 0 || t > d : t > 0 || t < d) return null;
  const e = cross(qp, ap);
  let v = dot(ac, e);
  if (d > 0 ? v < 0 || v > d : v > 0 || v < d) return null;
  let w = -dot(ab, e);
  if (d > 0 ? w < 0 || v + w > d : w > 0 || v + w < d) return null;
  t /= d;
  return add(p, sub(q, p), t);
}

/** Two triangles: their distance and nearest points; 0 and where they cross when they go through each other. */
export function triangles(A, i, B, j) {
  const a = [corner(A, i, 0), corner(A, i, 1), corner(A, i, 2)], b = [corner(B, j, 0), corner(B, j, 1), corner(B, j, 2)];
  for (let k = 0; k < 3; k++) {
    const x = segmentThrough(a[k], a[(k + 1) % 3], b[0], b[1], b[2]);
    if (x) return { d: 0, p: x, q: x };
    const y = segmentThrough(b[k], b[(k + 1) % 3], a[0], a[1], a[2]);
    if (y) return { d: 0, p: y, q: y };
  }
  let best = { d: Infinity, p: null, q: null };
  const take = (p, q) => { const s = sub(p, q), d = Math.sqrt(dot(s, s)); if (d < best.d) best = { d, p, q }; };
  for (let k = 0; k < 3; k++) {
    take(a[k], nearestOnTriangle(a[k], b[0], b[1], b[2]));
    take(nearestOnTriangle(b[k], a[0], a[1], a[2]), b[k]);
    for (let l = 0; l < 3; l++) { const [p, q] = nearestOfSegments(a[k], a[(k + 1) % 3], b[l], b[(l + 1) % 3]); take(p, q); }
  }
  return best;
}

const boxGap = (a, ai, b, bi) => {
  let s = 0;
  for (let k = 0; k < 3; k++) { const g = Math.max(a[ai + k] - b[bi + 3 + k], b[bi + k] - a[ai + 3 + k], 0); s += g * g; }
  return Math.sqrt(s);
};

/**
 * The shortest distance between two prepared triangle sets: {d, p, q}. d is 0 where they touch or cross. Stops looking once below stop
 * (a clash test only needs to know it is within the clearance), and does not look past within (nothing nearer than that is wanted).
 */
export function distance(A, B, stop = 0, within = Infinity) {
  let best = { d: within, p: null, q: null };
  if (!A.n || !B.n) return best;
  const pairs = [[0, 0]];
  while (pairs.length) {
    const [x, y] = pairs.pop(), na = A.nodes[x], nb = B.nodes[y];
    if (boxGap(na, 0, nb, 0) >= best.d) continue;
    const leafA = na[8] < 0, leafB = nb[8] < 0;
    if (leafA && leafB) {
      for (let u = na[6]; u < na[6] + na[7]; u++) {
        const i = A.order[u];
        for (let v = nb[6]; v < nb[6] + nb[7]; v++) {
          const j = B.order[v];
          if (boxGap(A.boxes, i * 6, B.boxes, j * 6) >= best.d) continue;
          const r = triangles(A.tris, i, B.tris, j);
          if (r.d < best.d) { best = r; if (best.d <= stop) return best; }
        }
      }
      continue;
    }
    // Open the bigger one; the nearer child last, so it is looked at first.
    const openA = !leafA && (leafB || (na[3] - na[0]) + (na[4] - na[1]) + (na[5] - na[2]) >= (nb[3] - nb[0]) + (nb[4] - nb[1]) + (nb[5] - nb[2]));
    const kids = openA ? [[na[8], y], [na[9], y]] : [[x, nb[8]], [x, nb[9]]];
    const gap = ([p, q]) => boxGap(A.nodes[p], 0, B.nodes[q], 0);
    kids.sort((k1, k2) => gap(k2) - gap(k1));
    pairs.push(...kids);
  }
  return best;
}

/** Whether a point is inside a closed triangle set: how many times a line from it along +X goes through it. */
export function inside(A, p) {
  const far = [A.box[3] + 1, p[1] + 1e-4, p[2] + 2e-4];
  let n = 0;
  for (let t = 0; t < A.n; t++) {
    const b = A.boxes;
    if (b[t * 6 + 3] < p[0] || b[t * 6 + 1] > far[1] || b[t * 6 + 4] < far[1] - 1e-4 || b[t * 6 + 2] > far[2] || b[t * 6 + 5] < p[2]) continue;
    if (segmentThrough(p, far, corner(A.tris, t, 0), corner(A.tris, t, 1), corner(A.tris, t, 2))) n++;
  }
  return n % 2 === 1;
}

/** How far two boxes run into each other: the least of the overlaps along X, Y and Z, 0 when they do not. */
export function overlap(a, b) {
  let least = Infinity;
  for (let k = 0; k < 3; k++) least = Math.min(least, Math.min(a[3 + k], b[3 + k]) - Math.max(a[k], b[k]));
  return Math.max(0, least);
}
