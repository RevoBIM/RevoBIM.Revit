// What CoordScape's 3D view shows beside the elements' shapes (CoordScape 1.12): the linework of its DWGs, in their layers' colours, and its
// point clouds, with their own colouring tools. Revit writes each to a file of its own (CsExtras.cs, CsExtraWriter in CsLive.cs): the point
// they are measured from, then each line end or point as x, y, z (feet, Revit's axes) and its colour. They are drawn after the model, over
// its depth, in a scene of their own: the model's passes (hidden line, shadows, picking) never see them.
import * as T from './lib/three.module.js';

const FT = 0.3048;
const RAMPS = {
  rainbow: [[0, 0, 255], [0, 200, 255], [0, 220, 90], [255, 235, 0], [255, 120, 0], [230, 20, 20]],
  heat: [[20, 10, 60], [120, 20, 130], [220, 60, 70], [250, 150, 30], [252, 240, 150]],
  terrain: [[30, 90, 60], [110, 160, 70], [220, 210, 130], [160, 110, 70], [245, 245, 245]],
  blue: [[10, 25, 70], [30, 90, 180], [90, 180, 230], [225, 245, 255]],
};
export const RAMP_NAMES = { rainbow: 'Rainbow', heat: 'Heat', terrain: 'Terrain', blue: 'Blue' };
const USUAL = { mode: 'scan', ramp: 'rainbow', low: null, high: null, every: 0, plain: '#4fa3e3', size: 2, bright: 0, contrast: 100, opacity: 100, hidden: false };

const cutting = `
uniform vec4 planes[6]; uniform int planeCount; uniform bool boxed; uniform vec3 low, high;
varying vec3 place;
void cutAway() {
  for (int i = 0; i < 6; i++) if (i < planeCount && dot(planes[i].xyz, place) > planes[i].w) discard;
  if (boxed && (any(lessThan(place, low)) || any(greaterThan(place, high)))) discard;
}`;

/**
 * shared: the model's uniforms, for its cuts. redraw: the view is to be drawn again. changed(): what is listed or selected has changed.
 */
export function make(shared, redraw, changed) {
  const scene = new T.Scene(), group = new T.Group();
  group.matrixAutoUpdate = false;
  scene.add(group);
  const items = new Map();
  let placed = false, picked = null, dark = true, ratio = 1;
  const cuts = { planes: shared.planes, planeCount: shared.planeCount, boxed: shared.boxed, low: shared.low, high: shared.high };

  const cloudLook = () => new T.ShaderMaterial({
    uniforms: { ...cuts, size: { value: 2 }, bright: { value: 0 }, contrast: { value: 1 }, opacity: { value: 1 }, marked: { value: 0 } },
    vertexShader: `attribute vec3 tone; uniform float size; varying vec3 place; varying vec3 paint;
void main() { vec4 world = modelMatrix * vec4(position, 1.0); place = world.xyz; paint = tone; gl_Position = projectionMatrix * viewMatrix * world; gl_PointSize = size; }`,
    fragmentShader: `uniform float size, bright, contrast, opacity, marked; varying vec3 paint; ${cutting}
void main() {
  cutAway();
  if (size > 3.5 && distance(gl_PointCoord, vec2(0.5)) > 0.5) discard;
  vec3 c = clamp((paint - 0.5) * contrast + 0.5 + bright, 0.0, 1.0);
  c = mix(c, vec3(1.0, 0.85, 0.1), marked);
  gl_FragColor = vec4(c, opacity);
}`,
  });
  // Black on a dark background, or white on a light one, would not show: such a line is drawn in the other, as a CAD screen does.
  const lineLook = new T.ShaderMaterial({
    uniforms: { ...cuts, dark: { value: true } },
    vertexShader: `attribute vec3 tone; varying vec3 place; varying vec3 paint;
void main() { vec4 world = modelMatrix * vec4(position, 1.0); place = world.xyz; paint = tone; gl_Position = projectionMatrix * viewMatrix * world; }`,
    fragmentShader: `uniform bool dark; varying vec3 paint; ${cutting}
void main() {
  cutAway();
  float l = dot(paint, vec3(0.299, 0.587, 0.114));
  vec3 c = dark && l < 0.16 ? vec3(0.93) : !dark && l > 0.88 ? vec3(0.1) : paint;
  gl_FragColor = vec4(c, 1.0);
}`,
  });

  const keptOf = name => { try { return { ...USUAL, ...JSON.parse(localStorage.getItem('cloud.' + name) || '{}') }; } catch { return { ...USUAL }; } };
  const keep = one => { try { localStorage.setItem('cloud.' + one.name, JSON.stringify(one.set)); } catch { /* not kept */ } };

  /** Where Revit's origin and axes are on the page: everything is placed by them. */
  function place(axes, zero) {
    if (!axes || !zero) return;
    const x = new T.Vector3(...axes[0]).normalize().multiplyScalar(FT), y = new T.Vector3(...axes[1]).normalize().multiplyScalar(FT), z = new T.Vector3(...axes[2]).normalize().multiplyScalar(FT);
    group.matrix.makeBasis(x, y, z).setPosition(...zero);
    group.matrixWorldNeedsUpdate = true;
    placed = true;
    redraw();
  }

  function drop(one) {
    if (one.object) { one.object.geometry.dispose(); if (one.kind === 'cloud') one.object.material.dispose(); one.object.removeFromParent(); }
    one.object = null; one.dropped = true;
    if (picked === one.key) picked = null;
  }

  /** The list from the app: those whose file is new are read, those gone taken away. One being read keeps its old self on show until it is. */
  function list(wanted) {
    const keys = new Set(wanted.map(one => one.key));
    for (const [key, one] of items) if (!keys.has(key)) { drop(one); items.delete(key); }
    for (const w of wanted) {
      const was = items.get(w.key);
      if (was && was.url === w.url) continue;
      if (was) was.next = w.url; // its old self stays on show while the new file is read
      load(w, was);
    }
    changed(); redraw();
  }

  async function load(w, was) {
    const one = { ...w, object: null, set: w.kind === 'cloud' ? keptOf(w.name) : { hidden: was ? was.set.hidden : false }, n: 0 };
    if (!was) items.set(w.key, one); // listed at once, as loading
    try {
      const answer = await fetch(w.url, { cache: 'no-store' });
      if (!answer.ok) throw new Error('its file could not be opened (' + answer.status + ')');
      const buffer = await answer.arrayBuffer(), head = new DataView(buffer);
      if (new TextDecoder().decode(new Uint8Array(buffer, 0, 8)) !== 'RVOBIMX1' || head.getInt32(8, true) !== 1) throw new Error('it was written by another version');
      const n = head.getInt32(12, true);
      if (buffer.byteLength < 40 + n * 16) throw new Error('its file is not whole');
      // Superseded while it was read, or gone from the view.
      const now = items.get(w.key);
      if (was ? now !== was || was.next !== w.url : now !== one || one.next) return;
      one.n = n;
      one.origin = [head.getFloat64(16, true), head.getFloat64(24, true), head.getFloat64(32, true)];
      const floats = new Float32Array(buffer, 40, n * 4), bytes = new Uint8Array(buffer, 40, n * 16);
      const xyz = new Float32Array(n * 3), rgb = new Uint8Array(n * 3);
      let lowZ = Infinity, highZ = -Infinity, anyColour = false;
      const box = new T.Box3();
      for (let i = 0; i < n; i++) {
        const x = floats[i * 4], y = floats[i * 4 + 1], z = floats[i * 4 + 2];
        xyz[i * 3] = x; xyz[i * 3 + 1] = y; xyz[i * 3 + 2] = z;
        if (x < box.min.x) box.min.x = x; if (y < box.min.y) box.min.y = y; if (z < box.min.z) box.min.z = z;
        if (x > box.max.x) box.max.x = x; if (y > box.max.y) box.max.y = y; if (z > box.max.z) box.max.z = z;
        const r = bytes[i * 16 + 12], g = bytes[i * 16 + 13], b = bytes[i * 16 + 14];
        rgb[i * 3] = r; rgb[i * 3 + 1] = g; rgb[i * 3 + 2] = b;
        if (r | g | b) anyColour = true;
      }
      lowZ = box.min.z; highZ = box.max.z;
      const g = new T.BufferGeometry();
      g.setAttribute('position', new T.BufferAttribute(xyz, 3));
      g.boundingBox = box; g.boundingSphere = box.getBoundingSphere(new T.Sphere());
      one.xyz = xyz; one.rgb = rgb; one.box = box; one.coloured = anyColour;
      // Heights as Revit has them, metres: where the cloud's lowest and highest points are.
      one.lowZ = (one.origin[2] + lowZ) * FT; one.highZ = (one.origin[2] + highZ) * FT;
      if (w.kind === 'cloud') {
        // A scan without colours shows nothing as it is: by height, then.
        if (!anyColour && one.set.mode === 'scan') one.set.mode = 'height';
        g.setAttribute('tone', new T.BufferAttribute(new Uint8Array(n * 3), 3, true));
        one.object = new T.Points(g, cloudLook());
        colour(one);
      } else {
        g.setAttribute('tone', new T.BufferAttribute(rgb, 3, true));
        one.object = new T.LineSegments(g, lineLook);
      }
      one.object.position.set(...one.origin);
      one.object.visible = !one.set.hidden;
      // Selected before: selected still, with its panel.
      const marked = picked === w.key;
      if (was) drop(was);
      if (marked) picked = w.key;
      items.set(w.key, one);
      look(one);
      group.add(one.object);
      changed(); redraw();
    } catch (error) {
      if (!was && items.get(w.key) === one) items.delete(w.key);
      console.warn('CoordScape: ' + w.name + ' not shown: ' + (error && error.message || error));
      changed();
    }
  }

  /** The colours of a cloud's points, by its colouring. Brightness, contrast, size and opacity are the graphics card's. */
  function colour(one) {
    if (!one.object || one.kind !== 'cloud') return;
    const s = one.set, tone = one.object.geometry.attributes.tone, out = tone.array, n = one.n, rgb = one.rgb, xyz = one.xyz;
    if (s.mode === 'scan') out.set(rgb);
    else if (s.mode === 'grey') for (let i = 0; i < n * 3; i += 3) out[i] = out[i + 1] = out[i + 2] = (rgb[i] * 77 + rgb[i + 1] * 150 + rgb[i + 2] * 29) >> 8;
    else if (s.mode === 'plain') { const c = parseInt(s.plain.slice(1), 16), r = c >> 16 & 255, g = c >> 8 & 255, b = c & 255; for (let i = 0; i < n * 3; i += 3) { out[i] = r; out[i + 1] = g; out[i + 2] = b; } }
    else {
      // By height: a table of 256 colours along the ramp, from Low to High, or round and round every so many metres.
      const stops = RAMPS[s.ramp] || RAMPS.rainbow, table = new Uint8Array(256 * 3);
      for (let k = 0; k < 256; k++) {
        const t = k / 255 * (stops.length - 1), a = Math.min(stops.length - 2, Math.floor(t)), f = t - a;
        for (let c = 0; c < 3; c++) table[k * 3 + c] = stops[a][c] + (stops[a + 1][c] - stops[a][c]) * f;
      }
      const low = s.low === null ? one.lowZ : s.low, high = s.high === null ? one.highZ : s.high, span = Math.max(1e-6, high - low), z0 = one.origin[2];
      for (let i = 0; i < n; i++) {
        const h = (z0 + xyz[i * 3 + 2]) * FT;
        let t = s.every > 0 ? (((h - low) / s.every) % 1 + 1) % 1 : (h - low) / span;
        // Round and round: up the ramp and down again, so there is no jump where it starts over.
        if (s.every > 0) t = t < 0.5 ? t * 2 : 2 - t * 2;
        const k = Math.max(0, Math.min(255, Math.round(t * 255))) * 3;
        out[i * 3] = table[k]; out[i * 3 + 1] = table[k + 1]; out[i * 3 + 2] = table[k + 2];
      }
    }
    tone.needsUpdate = true;
    look(one);
  }

  function look(one) {
    if (!one.object || one.kind !== 'cloud') return;
    const u = one.object.material.uniforms, s = one.set;
    u.size.value = s.size * ratio; u.bright.value = s.bright / 100; u.contrast.value = s.contrast / 100; u.opacity.value = s.opacity / 100;
    u.marked.value = picked === one.key ? 0.3 : 0;
    one.object.material.transparent = s.opacity < 100;
    one.object.material.depthWrite = s.opacity >= 100;
    one.object.visible = !s.hidden;
    redraw();
  }

  /** A setting of a cloud changed: its points are coloured again only when the colouring itself did. */
  function change(key, more) {
    const one = items.get(key);
    if (!one) return;
    const again = ['mode', 'ramp', 'low', 'high', 'every', 'plain'].some(name => name in more && more[name] !== one.set[name]);
    Object.assign(one.set, more);
    if (one.kind === 'cloud') keep(one);
    if (again) colour(one); else if (one.kind === 'cloud') look(one); else if (one.object) { one.object.visible = !one.set.hidden; redraw(); }
    changed();
  }

  function select(key) {
    if (picked === key) return;
    picked = key;
    for (const one of items.values()) look(one);
    changed(); redraw();
  }

  /**
   * The cloud point under a place on the screen: the nearest to the eye of those within a few dots of the line of sight. {key, place, far},
   * or null. Not those cut away or hidden.
   */
  function under(x, y, camera, width, height) {
    if (!placed) return null;
    const ray = new T.Raycaster();
    ray.setFromCamera(new T.Vector2(x / width * 2 - 1, 1 - y / height * 2), camera);
    let best = null;
    const flat = !!camera.isOrthographicCamera, dotSize = flat ? (camera.top - camera.bottom) / height : 2 * Math.tan(camera.fov * Math.PI / 360) / height;
    for (const one of items.values()) {
      if (one.kind !== 'cloud' || !one.object || one.set.hidden) continue;
      one.object.updateWorldMatrix(true, false);
      const world = one.object.matrixWorld, back = world.clone().invert();
      // In the cloud's own feet: the line of sight, and how wide a dot is there.
      const o = ray.ray.origin.clone().applyMatrix4(back), d = ray.ray.direction.clone().transformDirection(back);
      const reachPx = Math.max(3, one.set.size * 0.5 + 2), per = dotSize * reachPx / (flat ? FT : 1), xyz = one.xyz, n = one.n;
      const ox = o.x, oy = o.y, oz = o.z, dx = d.x, dy = d.y, dz = d.z;
      let at = -1, far = best ? best.far / FT : Infinity;
      for (let i = 0; i < n; i++) {
        const vx = xyz[i * 3] - ox, vy = xyz[i * 3 + 1] - oy, vz = xyz[i * 3 + 2] - oz, t = vx * dx + vy * dy + vz * dz;
        if (t >= far || (!flat && t <= 0)) continue;
        const off = vx * vx + vy * vy + vz * vz - t * t, r = flat ? per : per * t;
        if (off < r * r) { far = t; at = i; }
      }
      if (at < 0) continue;
      const p = new T.Vector3(xyz[at * 3], xyz[at * 3 + 1], xyz[at * 3 + 2]).applyMatrix4(world);
      if (cutAway(p)) continue;
      best = { key: one.key, place: p, far: far * FT };
    }
    return best;
  }
  function cutAway(p) {
    for (let i = 0; i < shared.planeCount.value; i++) { const q = shared.planes.value[i]; if (q.x * p.x + q.y * p.y + q.z * p.z > q.w) return true; }
    const l = shared.low.value, h = shared.high.value;
    return shared.boxed.value && (p.x < l.x || p.y < l.y || p.z < l.z || p.x > h.x || p.y > h.y || p.z > h.z);
  }

  /** The box round one of them, or all of them, on the page. Empty when none is up. */
  function bounds(key) {
    const box = new T.Box3();
    if (!placed) return box;
    for (const one of items.values()) {
      if (!one.object || key && one.key !== key) continue;
      one.object.updateWorldMatrix(true, false);
      box.union(one.box.clone().applyMatrix4(one.object.matrixWorld));
    }
    return box;
  }

  /** Drawn over the model that is there already, behind what is nearer. */
  function render(gl, camera) {
    if (!placed || !group.children.length) return;
    ratio = gl.getPixelRatio();
    const now = document.body.classList.contains('dark');
    if (now !== dark) dark = now;
    lineLook.uniforms.dark.value = dark;
    for (const one of items.values()) if (one.kind === 'cloud' && one.object) one.object.material.uniforms.size.value = one.set.size * ratio;
    const was = gl.autoClear;
    gl.autoClear = false;
    gl.render(scene, camera);
    gl.autoClear = was;
  }

  return {
    list, place, render, under, bounds, change, select, items,
    get picked() { return picked && items.get(picked) || null; },
    get state() { return [...items.values()].map(one => ({ key: one.key, kind: one.kind, name: one.name, n: one.n, up: !!one.object, hidden: !!one.set.hidden, mode: one.set.mode || '' })); },
    clear() { for (const one of items.values()) drop(one); items.clear(); picked = null; changed(); redraw(); },
  };
}
