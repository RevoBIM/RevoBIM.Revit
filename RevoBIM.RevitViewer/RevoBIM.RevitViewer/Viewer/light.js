// What the Textured and Realistic displays are made of: the materials' pictures, the sun and its shadows, and what smooth surfaces mirror.
// All of it is worked out on the graphics card; this only sets it up.
import * as T from './lib/three.module.js';

export const SKINS = 256; // materials to a model, four dots each
const SIZE = 4096;        // of a shadow map, dots square

const nothing = new T.DataArrayTexture(new Uint8Array([255, 255, 255, 255]), 1, 1, 1);
nothing.needsUpdate = true;
const bare = new T.DataTexture(new Float32Array(16), 1, 4, T.RGBAFormat, T.FloatType);
bare.needsUpdate = true;

/** One shadow map: what the sun sees. */
class Shade {
  constructor() {
    const depth = new T.DepthTexture(SIZE, SIZE, T.UnsignedIntType);
    depth.compareFunction = T.LessEqualCompare;
    depth.minFilter = depth.magFilter = T.LinearFilter;
    this.target = new T.WebGLRenderTarget(SIZE, SIZE, { depthTexture: depth, format: T.RedFormat, minFilter: T.NearestFilter, magFilter: T.NearestFilter, generateMipmaps: false });
    this.camera = new T.OrthographicCamera();
    this.matrix = new T.Matrix4();
    this.dot = 1; // metres
  }
  /** Round a ball, or round everything when there is none; deep enough for all that could throw a shadow into it. */
  fit(sun, whole, middle, radius) {
    const c = this.camera, centre = middle || whole.getCenter(new T.Vector3());
    c.position.copy(centre).add(sun);
    c.up.set(0, Math.abs(sun.y) > 0.999 ? 0 : 1, Math.abs(sun.y) > 0.999 ? 1 : 0);
    c.lookAt(centre);
    c.updateMatrixWorld();
    const back = c.matrixWorld.clone().invert(), low = new T.Vector3(Infinity, Infinity, Infinity), high = low.clone().negate(), p = new T.Vector3();
    for (let n = 0; n < 8; n++) {
      p.set(n & 1 ? whole.max.x : whole.min.x, n & 2 ? whole.max.y : whole.min.y, n & 4 ? whole.max.z : whole.min.z).applyMatrix4(back);
      low.min(p); high.max(p);
    }
    const wide = radius ? radius * 2 : Math.max(high.x - low.x, high.y - low.y) * 1.02 + 0.1;
    this.dot = wide / SIZE;
    const x = radius ? 0 : (low.x + high.x) / 2, y = radius ? 0 : (low.y + high.y) / 2, room = (high.z - low.z) * 0.02 + 0.5;
    c.left = x - wide / 2; c.right = x + wide / 2; c.bottom = y - wide / 2; c.top = y + wide / 2;
    c.near = -high.z - room; c.far = -low.z + room;
    c.updateProjectionMatrix();
    this.matrix.set(0.5, 0, 0, 0.5, 0, 0.5, 0, 0.5, 0, 0, 0.5, 0.5, 0, 0, 0, 1).multiply(c.projectionMatrix).multiply(c.matrixWorldInverse);
  }
}

export const far = new Shade(), near = new Shade();
export const uniforms = {
  skins: { value: bare }, pictures: { value: nothing },
  sun: { value: new T.Vector3(0.4, 0.8, 0.4) }, sunlight: { value: 1 }, around: { value: 1 }, mirror: { value: 1 }, eyeAt: { value: new T.Vector4() },
  shadeFar: { value: far.target.depthTexture }, shadeNear: { value: near.target.depthTexture }, toFar: { value: far.matrix }, toNear: { value: near.matrix },
  dotOf: { value: new T.Vector2(1, 1) }, shadesOn: { value: true }, nearOn: { value: false },
};

/** from: degrees from the project's north, clockwise; high: degrees over the ground. */
export function aim(from, high) {
  const a = from * Math.PI / 180, h = high * Math.PI / 180;
  uniforms.sun.value.set(Math.sin(a) * Math.cos(h), Math.sin(h), -Math.cos(a) * Math.cos(h)).normalize();
}

const shadows = `
uniform highp sampler2DShadow shadeFar, shadeNear; uniform mat4 toFar, toNear; uniform vec2 dotOf; uniform bool shadesOn, nearOn; uniform vec3 sun;
float soft(highp sampler2DShadow map, vec3 at) {
  float sum = 0.0;
  for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) sum += texture(map, vec3(at.xy + (vec2(x, y) - 1.5) * ${(1.1 / SIZE).toFixed(8)}, at.z));
  return sum / 16.0;
}
/** 1 in the sun, 0 in shadow. face: which way the surface looks; a step that way keeps it from shading itself. */
float sunny(vec3 at, vec3 face) {
  if (!shadesOn) return 1.0;
  if (nearOn) {
    vec3 p = (toNear * vec4(at + face * dotOf.y * 2.0, 1.0)).xyz;
    if (all(greaterThan(p, vec3(0.01))) && all(lessThan(p, vec3(0.99)))) return soft(shadeNear, p);
  }
  vec3 p = (toFar * vec4(at + face * dotOf.x * 2.0, 1.0)).xyz;
  return all(greaterThan(p, vec3(0.0))) && all(lessThan(p, vec3(1.0))) ? soft(shadeFar, p) : 1.0;
}`;

/** What a surface is made of. Needs: skin, made, shiny, local, localTurn. */
export const surface = `
uniform sampler2D skins; uniform highp sampler2DArray pictures;
struct Look { vec3 paint; float gloss, metal; };
Look lookOf() {
  // With nothing known of the material, pipes, ducts and the like pass for painted or plated metal, and the rest for dull.
  Look l = Look(skin.rgb, shiny != 0 ? 0.6 : 0.25, shiny != 0 ? 0.35 : 0.0);
  if (made == 0) return l;
  vec4 a = texelFetch(skins, ivec2(made - 1, 0), 0), size = texelFetch(skins, ivec2(made - 1, 1), 0), paint = texelFetch(skins, ivec2(made - 1, 3), 0);
  l.gloss = a.x; l.metal = a.y;
  if (paint.r >= 0.0) l.paint = paint.rgb;
  if (a.z < 0.0) return l;
  // Laid on from the side the surface faces, level and upright. Round ones keep to the model's own directions, or it would swim about.
  vec3 n = normalize(localTurn + vec3(0.0, 1e-6, 0.0)), t, b;
  if (abs(n.y) > 0.7) { t = vec3(1.0, 0.0, 0.0); b = vec3(0.0, 0.0, -1.0); }
  else if (any(greaterThan(fwidth(localTurn), vec3(1e-5)))) { t = abs(n.x) > abs(n.z) ? vec3(0.0, 0.0, 1.0) : vec3(1.0, 0.0, 0.0); b = vec3(0.0, 1.0, 0.0); }
  else { t = normalize(vec3(n.z, 0.0, -n.x)); b = cross(n, t); }
  float c = cos(size.z), s = sin(size.z);
  mat2 turn = mat2(c, -s, s, c);
  vec3 dx = dFdx(local), dy = dFdy(local);
  vec2 scale = vec2(1.0, -1.0) / size.xy;
  vec3 seen = textureGrad(pictures, vec3(turn * vec2(dot(local, t), dot(local, b)) * scale, a.z), turn * vec2(dot(dx, t), dot(dx, b)) * scale, turn * vec2(dot(dy, t), dot(dy, b)) * scale).rgb;
  l.paint = mix(l.paint, min(seen * texelFetch(skins, ivec2(made - 1, 2), 0).rgb, 1.0), a.w);
  return l;
}`;

/** The light on it: the sun with its shadows, the sky all round, and both again in what is smooth. */
export const lighting = shadows + `
uniform vec4 eyeAt; uniform float sunlight, around, mirror;
vec3 sky(vec3 d, float dull) {
  float edge = mix(0.03, 0.9, dull);
  vec3 high = mix(vec3(0.86, 0.91, 0.97), vec3(0.34, 0.54, 0.82), sqrt(max(d.y, 0.0)) * (1.0 - 0.5 * dull));
  return mix(mix(vec3(0.50, 0.49, 0.47), vec3(0.26, 0.25, 0.24), sqrt(max(-d.y, 0.0))), high, smoothstep(-edge, edge, d.y));
}
/** Two parts: what the surface gives back in its own colour, and what it mirrors. Not yet as bright as a screen has it. */
void shine(Look l, out vec3 own, out vec3 mirrored) {
  vec3 N = normalize(turned + vec3(0.0, 1e-6, 0.0)), E = eyeAt.w > 0.0 ? normalize(eyeAt.xyz - place) : eyeAt.xyz;
  if (dot(N, E) < 0.0) N = -N;
  vec3 base = pow(l.paint, vec3(2.2)), f0 = mix(vec3(0.04), base, l.metal), matt = base * (1.0 - 0.7 * l.metal * mirror);
  float dull = clamp(1.0 - l.gloss, 0.08, 1.0), a = dull * dull, ne = max(dot(N, E), 1e-3), nl = dot(N, sun);
  vec3 F = f0 + (max(vec3(1.0 - dull), f0) - f0) * pow(1.0 - ne, 5.0);
  own = matt * (mix(vec3(0.27, 0.25, 0.23), vec3(0.50, 0.55, 0.62), N.y * 0.5 + 0.5) + 0.14 * ne) * around;
  mirrored = sky(reflect(-E, N), dull) * F * around * mirror;
  float light = nl > 0.0 ? sunny(place, N) * nl * sunlight : 0.0;
  if (light > 0.0) {
    vec3 warm = vec3(1.0, 0.96, 0.89) * light, H = normalize(sun + E);
    float nh = max(dot(N, H), 0.0), d = nh * nh * (a * a - 1.0) + 1.0, k = (dull + 1.0) * (dull + 1.0) / 8.0;
    own += matt * warm;
    mirrored += F * warm * min(a * a / (3.14159 * d * d) * 0.25 / ((ne * (1.0 - k) + k) * (nl * (1.0 - k) + k)), 12.0) * mirror;
  }
}
/** Bright parts run out into white gently. */
vec3 screen(vec3 x) { x = mix(x, 1.0 - 0.28 * exp((0.72 - x) / 0.28), step(0.72, x)); return pow(x, vec3(1.0 / 2.2)); }`;

/** Only the shadows on the ground under the model, over whatever is behind. */
const groundLook = new T.RawShaderMaterial({
  glslVersion: T.GLSL3, transparent: true, depthWrite: false, side: T.DoubleSide, premultipliedAlpha: true, blending: T.CustomBlending, blendSrc: T.OneFactor, blendDst: T.OneMinusSrcAlphaFactor,
  uniforms: { ...uniforms, reach: { value: 1 } },
  vertexShader: 'uniform mat4 modelMatrix, viewMatrix, projectionMatrix; in vec3 position; out vec3 place; out vec2 off; void main() { vec4 w = modelMatrix * vec4(position, 1.0); place = w.xyz; off = position.xz; gl_Position = projectionMatrix * viewMatrix * w; }',
  fragmentShader: `precision highp float; precision highp int;
in vec3 place; in vec2 off; out vec4 colour; uniform float sunlight;${shadows}
void main() { float a = 0.42 * min(sunlight, 1.0) * (1.0 - sunny(place, vec3(0.0, 1.0, 0.0))) * (1.0 - smoothstep(0.7, 1.0, length(off) * 2.0)); if (a <= 0.0) discard; colour = vec4(0.0, 0.0, 0.0, a); }`,
});
const floor = new T.Mesh(new T.PlaneGeometry(1, 1).rotateX(-Math.PI / 2), groundLook);
floor.frustumCulled = false;
export const groundScene = new T.Scene().add(floor);
export function ground(whole) {
  const size = whole.getSize(new T.Vector3());
  whole.getCenter(floor.position);
  floor.position.y = whole.min.y - 0.01;
  floor.scale.setScalar(Math.hypot(size.x, size.z) * 1.6 + size.y * 6);
  return floor.position.y;
}

/** A model's materials (I2rScene.cs, Finish) as the shaders take them: the table at once, the pictures when they have come. */
export async function skinsOf(url, most, come) {
  const answer = await fetch(url, { cache: 'no-store' });
  if (!answer.ok) return null;
  const rows = (await answer.text()).split(/\r?\n/).filter(line => line).map(line => line.split('\t')), table = new Float32Array(SKINS * 16), files = [];
  rows.slice(0, SKINS).forEach((cells, n) => {
    const [gloss, metal, wide, high, turn, fade, ...rest] = cells.slice(0, 12).map(Number), file = cells[12] || '';
    let layer = -1;
    if (file) { layer = files.indexOf(file); if (layer < 0) layer = files.push(file) - 1; }
    [[gloss, metal, layer, fade], [wide, high, turn * Math.PI / 180, 0], [...rest.slice(0, 3), 0], [...rest.slice(3, 6), 0]].forEach((four, row) => table.set(four, (row * SKINS + n) * 4));
  });
  const skins = new T.DataTexture(table, SKINS, 4, T.RGBAFormat, T.FloatType);
  skins.needsUpdate = true;
  const out = { uniforms: { ...uniforms, skins: { value: skins }, pictures: { value: nothing } }, pictures: files.length, dispose() { this.gone = true; skins.dispose(); if (this.uniforms.pictures.value !== nothing) this.uniforms.pictures.value.dispose(); } };
  if (files.length) {
    // Grey until then.
    nothing.image.data.fill(150); nothing.needsUpdate = true;
    const size = files.length <= 32 ? 1024 : files.length <= 96 ? 512 : 256, data = new Uint8Array(size * size * 4 * files.length).fill(150), base = url.slice(0, url.lastIndexOf('/') + 1);
    const board = new OffscreenCanvas(size, size).getContext('2d', { willReadFrequently: true });
    (async () => {
      await Promise.all(files.map(async (file, n) => {
        try {
          const bits = await createImageBitmap(await (await fetch(base + encodeURIComponent(file))).blob(), { resizeWidth: size, resizeHeight: size, resizeQuality: 'high' });
          board.drawImage(bits, 0, 0); bits.close();
          data.set(board.getImageData(0, 0, size, size).data, n * size * size * 4);
        } catch { /* stays grey */ }
      }));
      if (out.gone) return;
      const all = new T.DataArrayTexture(data, size, size, files.length);
      all.wrapS = all.wrapT = T.RepeatWrapping;
      all.minFilter = T.LinearMipmapLinearFilter; all.magFilter = T.LinearFilter;
      all.generateMipmaps = true; all.anisotropy = most;
      all.needsUpdate = true;
      all.onUpdate = () => { all.image.data = null; all.onUpdate = null; }; // the graphics card has it now
      out.uniforms.pictures.value = all;
      out.come = true;
      come();
    })();
  }
  return out;
}
