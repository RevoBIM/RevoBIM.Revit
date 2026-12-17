// What the Textured and Realistic displays are made of: the materials' pictures, the sun and its shadows, and what smooth surfaces mirror.
// All of it is worked out on the graphics card; this only sets it up.
import * as T from './lib/three.module.js';

export const SKINS = 256; // materials to a model, four dots each
const SIZE = 4096;        // of a shadow map, dots square

const nothing = new T.DataArrayTexture(new Uint8Array([255, 255, 255, 255]), 1, 1, 1);
nothing.needsUpdate = true;
// A material's seven rows (skinsOf): what one with nothing known of it has.
const ROWS = 7;
const bare = new T.DataTexture(new Float32Array([0.25, 0, -1, 0, 1, 1, 0, -1, 1, 1, 1, 0, -1, -1, -1, 0, 1, 1, 0, 0, 1, 1, 1, 0, -1, -1, 0, 0]), 1, ROWS, T.RGBAFormat, T.FloatType);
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

// ---------------------------------------------------------------- light fittings (CoordScape 1.3)
// Revit's light sources, with their photometric webs: the nearest LAMPS to the eye light the model, the nearest SHADES of those throw
// shadows. Every one shows as a glow where its source is.
export const LAMPS = 16, SHADES = 4, LAMP_SIZE = 1024;
const WEB_WIDE = 72, WEB_HIGH = 64; // a web: 5 degrees round, under 3 from straight down to straight up
const noWebs = new T.DataArrayTexture(new Uint8Array(4).fill(255), 1, 1, 1);
noWebs.needsUpdate = true;
/** What one light fitting throws its shadows on: a wide perspective camera at its source, looking the way its light goes. */
class LampShade {
  constructor(matrix) {
    const depth = new T.DepthTexture(LAMP_SIZE, LAMP_SIZE, T.UnsignedIntType);
    depth.compareFunction = T.LessEqualCompare;
    depth.minFilter = depth.magFilter = T.LinearFilter;
    this.target = new T.WebGLRenderTarget(LAMP_SIZE, LAMP_SIZE, { depthTexture: depth, format: T.RedFormat, minFilter: T.NearestFilter, magFilter: T.NearestFilter, generateMipmaps: false });
    this.camera = new T.PerspectiveCamera(150, 1, 0.03, 60);
    this.matrix = matrix;
  }
  fit(at, down, reach) {
    const c = this.camera;
    c.position.copy(at);
    c.up.set(0, Math.abs(down.y) > 0.99 ? 0 : 1, Math.abs(down.y) > 0.99 ? 1 : 0);
    c.lookAt(at.clone().add(down));
    c.far = reach; c.near = Math.max(0.02, reach / 3000);
    c.updateProjectionMatrix(); c.updateMatrixWorld();
    this.matrix.set(0.5, 0, 0, 0.5, 0, 0.5, 0, 0.5, 0, 0, 0.5, 0.5, 0, 0, 0, 1).multiply(c.projectionMatrix).multiply(c.matrixWorldInverse);
  }
}
const toLamp = Array.from({ length: SHADES }, () => new T.Matrix4());
export const lampShades = toLamp.map(m => new LampShade(m));
const four = () => Array.from({ length: LAMPS }, () => new T.Vector4());

export const uniforms = {
  lampCount: { value: 0 }, lampAt: { value: four() }, lampDown: { value: four() }, lampAcross: { value: four() }, lampPower: { value: four() }, lampSpot: { value: four() },
  webs: { value: noWebs }, lampScale: { value: 1 / 350 }, toLamp: { value: toLamp },
  lampShade0: { value: lampShades[0].target.depthTexture }, lampShade1: { value: lampShades[1].target.depthTexture }, lampShade2: { value: lampShades[2].target.depthTexture }, lampShade3: { value: lampShades[3].target.depthTexture },
  glowOn: { value: true }, bumpOn: { value: true }, night: { value: 0 },
  luxMax: { value: 750 }, luxSteps: { value: 10 }, luxLines: { value: true }, luxFloor: { value: 0.5 }, luxLow: { value: 10 }, luxLog: { value: true },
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

/** What a surface is made of. Needs: skin, made, shiny, local, localTurn, turned, place. */
export const surface = `
uniform sampler2D skins; uniform highp sampler2DArray pictures; uniform bool bumpOn;
// normal: the surface's, bumped; glow: self illumination, candelas a square metre in its colour; reflect: Revit's reflectivity straight on and from the side, or less than nought.
struct Look { vec3 paint; float gloss, metal; vec3 normal, glow; vec2 reflect; };
Look plain(vec3 paint, float gloss, float metal) { return Look(paint, gloss, metal, normalize(turned + vec3(0.0, 1e-6, 0.0)), vec3(0.0), vec2(-1.0)); }
Look lookOf() {
  // With nothing known of the material, pipes, ducts and the like pass for painted or plated metal, and the rest for dull.
  Look l = plain(skin.rgb, shiny != 0 ? 0.6 : 0.25, shiny != 0 ? 0.35 : 0.0);
  if (made == 0) return l;
  vec4 a = texelFetch(skins, ivec2(made - 1, 0), 0), size = texelFetch(skins, ivec2(made - 1, 1), 0), tint = texelFetch(skins, ivec2(made - 1, 2), 0), paint = texelFetch(skins, ivec2(made - 1, 3), 0);
  l.gloss = a.x; l.metal = a.y; l.reflect = texelFetch(skins, ivec2(made - 1, 6), 0).xy;
  if (paint.r >= 0.0) l.paint = paint.rgb;
  if (paint.a > 0.0) l.glow = texelFetch(skins, ivec2(made - 1, 5), 0).rgb * paint.a;
  bool bumped = bumpOn && size.w >= 0.0 && tint.a != 0.0;
  if (a.z < 0.0 && !bumped) return l;
  // Laid on from the side the surface faces, level and upright. Round ones keep to the model's own directions, or it would swim about.
  vec3 n = normalize(localTurn + vec3(0.0, 1e-6, 0.0)), t, b;
  if (abs(n.y) > 0.7) { t = vec3(1.0, 0.0, 0.0); b = vec3(0.0, 0.0, -1.0); }
  else if (any(greaterThan(fwidth(localTurn), vec3(1e-5)))) { t = abs(n.x) > abs(n.z) ? vec3(0.0, 0.0, 1.0) : vec3(1.0, 0.0, 0.0); b = vec3(0.0, 1.0, 0.0); }
  else { t = normalize(vec3(n.z, 0.0, -n.x)); b = cross(n, t); }
  vec3 dx = dFdx(local), dy = dFdy(local);
  if (a.z >= 0.0) {
    float c = cos(size.z), s = sin(size.z);
    mat2 turn = mat2(c, -s, s, c);
    vec2 scale = vec2(1.0, -1.0) / size.xy;
    vec3 seen = textureGrad(pictures, vec3(turn * vec2(dot(local, t), dot(local, b)) * scale, a.z), turn * vec2(dot(dx, t), dot(dx, b)) * scale, turn * vec2(dot(dy, t), dot(dy, b)) * scale).rgb;
    l.paint = mix(l.paint, min(seen * tint.rgb, 1.0), a.w);
  }
  if (bumped) {
    // The bump map: light is high. Its slope across the screen tips the surface's normal (as three.js's bump map does).
    vec4 bs = texelFetch(skins, ivec2(made - 1, 4), 0);
    float c = cos(bs.z), s = sin(bs.z);
    mat2 turn = mat2(c, -s, s, c);
    vec2 scale = vec2(1.0, -1.0) / bs.xy;
    vec3 hc = textureGrad(pictures, vec3(turn * vec2(dot(local, t), dot(local, b)) * scale, size.w), turn * vec2(dot(dx, t), dot(dx, b)) * scale, turn * vec2(dot(dy, t), dot(dy, b)) * scale).rgb;
    float h = dot(hc, vec3(0.299, 0.587, 0.114)) * tint.a;
    vec3 N = l.normal, px = dFdx(place), py = dFdy(place), r1 = cross(py, N), r2 = cross(N, px);
    float det = dot(px, r1);
    vec3 grad = sign(det) * (dFdx(h) * r1 + dFdy(h) * r2);
    if (abs(det) > 1e-12) l.normal = normalize(abs(det) * N - grad);
  }
  return l;
}`;

/** The false colours of the lux scale as DIALux and Relux have them, violet through blue, cyan, green, yellow and orange to red: stops evenly from 0 to 1. */
export const RAMP = [[0.62, 0.22, 0.78], [0.38, 0.36, 0.96], [0.28, 0.60, 1.00], [0.30, 0.84, 0.95], [0.30, 0.86, 0.40], [0.72, 0.92, 0.22], [1.00, 0.92, 0.22], [1.00, 0.62, 0.14], [0.94, 0.16, 0.12]];
export function rampColour(t) {
  const x = Math.min(1, Math.max(0, t)) * (RAMP.length - 1), k = Math.min(RAMP.length - 2, Math.floor(x)), f = x - k;
  return RAMP[k].map((v, n) => v + (RAMP[k + 1][n] - v) * f);
}
const RAMP_GLSL = `vec3 ramp(float t) {
  const vec3 r[${RAMP.length}] = vec3[](${RAMP.map(c => 'vec3(' + c.map(v => v.toFixed(3)).join(', ') + ')').join(', ')});
  float x = clamp(t, 0.0, 1.0) * ${(RAMP.length - 1).toFixed(1)}; int k = min(int(floor(x)), ${RAMP.length - 2});
  return mix(r[k], r[k + 1], x - float(k));
}`;
/** The light on it: the sun with its shadows, the sky all round, and both again in what is smooth. */
export const lighting = shadows + `
uniform vec4 eyeAt; uniform float sunlight, around, mirror;
vec3 sky(vec3 d, float dull) {
  float edge = mix(0.03, 0.9, dull);
  vec3 high = mix(vec3(0.86, 0.91, 0.97), vec3(0.34, 0.54, 0.82), sqrt(max(d.y, 0.0)) * (1.0 - 0.5 * dull));
  return mix(mix(vec3(0.50, 0.49, 0.47), vec3(0.26, 0.25, 0.24), sqrt(max(-d.y, 0.0))), high, smoothstep(-edge, edge, d.y));
}
// Light fittings: where each is (w: 0 all round, 1 hemisphere, 2 spot, 3 photometric web), its way down (w: its shadow map, or less than
// nought), its web's 0 degree plane, its colour times its strongest candelas, and for a spot the cosines of its half angles and its web's layer.
uniform int lampCount; uniform vec4 lampAt[${LAMPS}], lampDown[${LAMPS}], lampAcross[${LAMPS}], lampPower[${LAMPS}], lampSpot[${LAMPS}];
uniform highp sampler2DArray webs; uniform float lampScale, night; uniform bool glowOn; uniform mat4 toLamp[${SHADES}];
uniform highp sampler2DShadow lampShade0, lampShade1, lampShade2, lampShade3;
float lampDepth(int k, vec3 p) {
  vec2 o = vec2(${(0.75 / LAMP_SIZE).toFixed(8)});
  if (k == 0) return (texture(lampShade0, vec3(p.xy + o, p.z)) + texture(lampShade0, vec3(p.xy - o, p.z)) + texture(lampShade0, vec3(p.xy + vec2(o.x, -o.y), p.z)) + texture(lampShade0, vec3(p.xy + vec2(-o.x, o.y), p.z))) * 0.25;
  if (k == 1) return (texture(lampShade1, vec3(p.xy + o, p.z)) + texture(lampShade1, vec3(p.xy - o, p.z)) + texture(lampShade1, vec3(p.xy + vec2(o.x, -o.y), p.z)) + texture(lampShade1, vec3(p.xy + vec2(-o.x, o.y), p.z))) * 0.25;
  if (k == 2) return (texture(lampShade2, vec3(p.xy + o, p.z)) + texture(lampShade2, vec3(p.xy - o, p.z)) + texture(lampShade2, vec3(p.xy + vec2(o.x, -o.y), p.z)) + texture(lampShade2, vec3(p.xy + vec2(-o.x, o.y), p.z))) * 0.25;
  return (texture(lampShade3, vec3(p.xy + o, p.z)) + texture(lampShade3, vec3(p.xy - o, p.z)) + texture(lampShade3, vec3(p.xy + vec2(o.x, -o.y), p.z)) + texture(lampShade3, vec3(p.xy + vec2(-o.x, o.y), p.z))) * 0.25;
}
/** 1 where light fitting i reaches the point, 0 in its shadow. Outside what its shadow map sees, lit. */
float lampSunny(int i, vec3 at, vec3 face, float far) {
  int k = int(lampDown[i].w);
  if (k < 0) return 1.0;
  vec4 p = toLamp[k] * vec4(at + face * (0.01 + 0.003 * far), 1.0);
  if (p.w <= 0.0) return 1.0;
  p.xyz /= p.w;
  if (any(lessThan(p.xyz, vec3(0.001))) || any(greaterThan(p.xyz, vec3(0.999)))) return 1.0;
  return lampDepth(k, vec3(p.xy, p.z - 0.00002));
}
/** How much of fitting i's strongest light goes the way w (from the fitting), 0 to 1. A web is read as Revit has it: 0 degrees straight down. */
float spread(int i, vec3 w) {
  int kind = int(lampAt[i].w);
  float c = dot(w, lampDown[i].xyz);
  if (kind == 0) return 1.0;
  if (kind == 1) return max(c, 0.0);
  if (kind == 2) return smoothstep(lampSpot[i].y, lampSpot[i].x, c);
  vec3 across = lampAcross[i].xyz, side = cross(lampDown[i].xyz, across);
  float up = acos(clamp(c, -1.0, 1.0)) / 3.14159265, round = atan(dot(w, side), dot(w, across)) / 6.28318531;
  return texture(webs, vec3(fract(round), up, lampSpot[i].z)).r;
}
/** The light of one source on the surface: what it gives back in its colour, and what it mirrors. */
void direct(vec3 N, vec3 E, vec3 L, vec3 light, vec3 matt, vec3 F, float dull, float ne, inout vec3 own, inout vec3 mirrored) {
  float nl = dot(N, L);
  if (nl <= 0.0) return;
  vec3 warm = light * nl, H = normalize(L + E);
  float a = dull * dull, nh = max(dot(N, H), 0.0), d = nh * nh * (a * a - 1.0) + 1.0, k = (dull + 1.0) * (dull + 1.0) / 8.0;
  own += matt * warm;
  mirrored += F * warm * min(a * a / (3.14159 * d * d) * 0.25 / ((ne * (1.0 - k) + k) * (nl * (1.0 - k) + k)), 12.0) * mirror;
}
/** Two parts: what the surface gives back in its own colour, and what it mirrors. Not yet as bright as a screen has it. */
void shine(Look l, out vec3 own, out vec3 mirrored) {
  vec3 N = l.normal, E = eyeAt.w > 0.0 ? normalize(eyeAt.xyz - place) : eyeAt.xyz;
  if (dot(N, E) < 0.0) N = -N;
  bool told = l.reflect.x >= 0.0;
  vec3 base = pow(l.paint, vec3(2.2)), f0 = mix(vec3(told ? l.reflect.x : 0.04), base, l.metal), matt = base * (1.0 - 0.7 * l.metal * mirror) * (told ? 1.0 - 0.6 * l.reflect.x : 1.0);
  // A material that says how much it reflects (Revit's reflectivity) is at least that smooth, so what it mirrors is seen sharp.
  float dull = clamp(1.0 - max(l.gloss, told ? min(0.95, l.reflect.x * 1.5) : 0.0), 0.08, 1.0), ne = max(dot(N, E), 1e-3);
  // Revit's reflectivity from the side, where it says; else smooth surfaces mirror more the flatter they are looked at.
  vec3 F = f0 + ((told ? vec3(max(l.reflect.y, l.reflect.x)) : max(vec3(1.0 - dull), f0)) - f0) * pow(1.0 - ne, 5.0);
  own = matt * (mix(vec3(0.27, 0.25, 0.23), vec3(0.50, 0.55, 0.62), N.y * 0.5 + 0.5) + 0.14 * ne) * around;
  mirrored = sky(reflect(-E, N), dull) * F * around * mirror;
  if (dot(N, sun) > 0.0) direct(N, E, sun, vec3(1.0, 0.96, 0.89) * sunny(place, N) * sunlight, matt, F, dull, ne, own, mirrored);
  for (int i = 0; i < ${LAMPS}; i++) {
    if (i >= lampCount) break;
    vec3 L = lampAt[i].xyz - place;
    float far2 = max(dot(L, L), 0.0025), far = sqrt(far2);
    L /= far;
    // Lux from candelas: what goes this way, over the distance squared.
    vec3 light = lampPower[i].rgb * spread(i, -L) * lampScale / far2;
    if (max(light.r, max(light.g, light.b)) < 0.002) continue;
    direct(N, E, L, light * lampSunny(i, place, N, far), matt, F, dull, ne, own, mirrored);
  }
  // Self illumination: glows, the more so the darker it is round it.
  if (glowOn && l.glow.r + l.glow.g + l.glow.b > 0.0) {
    float bright = max(l.glow.r, max(l.glow.g, l.glow.b));
    own += pow(l.glow / bright, vec3(2.2)) * clamp(log2(1.0 + bright) / 12.0, 0.06, 1.3) * (0.25 + 1.25 * night);
  }
}
// Lighting heat map, as ElumTools and DIALux draw it: the illuminance from the light fittings (lux: candelas times the cosine over the
// distance squared, shadows of the nearest included), in false colours, in bands with lines between them where chosen.
uniform float luxMax, luxSteps, luxFloor, luxLow; uniform bool luxLines, luxLog;
/** Where so many lux is on the scale, 0 at its foot and 1 at its top: by ratio (each band so many times the last, as DIALux has it) or evenly. */
float luxScale(float E) { return luxLog ? log(max(E, 1e-4) / luxLow) / log(max(luxMax / luxLow, 1.01)) : E / luxMax; }
float luxAt(vec3 N) {
  float E = 0.0;
  for (int i = 0; i < ${LAMPS}; i++) {
    if (i >= lampCount) break;
    vec3 L = lampAt[i].xyz - place;
    float far2 = max(dot(L, L), 0.0025), far = sqrt(far2);
    L /= far;
    float nl = dot(N, L);
    if (nl <= 0.0) continue;
    float cd = lampSpot[i].w * spread(i, -L);
    if (cd <= 0.0) continue;
    E += cd * nl / far2 * lampSunny(i, place, N, far);
  }
  return E;
}
${RAMP_GLSL}
/** The colour of so many lux on the scale; out of the light, grey. */
vec3 luxColour(float E, float shade) {
  if (E < luxFloor) return vec3(0.34, 0.36, 0.40) * shade;
  float v = luxScale(E), n = max(luxSteps, 1.0), t = v;
  if (luxSteps > 0.5) t = clamp(floor(v * n), 0.0, n - 1.0) / max(n - 1.0, 1.0);
  vec3 c = v > 1.0 ? mix(ramp(1.0), vec3(1.0, 0.85, 1.0), clamp((v - 1.0) * 2.0, 0.0, 0.75)) : ramp(t);
  c *= 0.82 + 0.18 * shade;
  if (luxLines) {
    // Lines where one band meets the next: where E crosses a band's edge, the width of a dot or two.
    float bands = v * (luxSteps > 0.5 ? n : 10.0), w = fwidth(bands), f = fract(bands), d = min(f, 1.0 - f);
    if (w < 0.5 && bands > 0.5 && bands < (luxSteps > 0.5 ? n : 10.0) + 0.5) c = mix(c, vec3(0.08), (1.0 - smoothstep(0.0, w * 1.3, d)) * 0.85);
  }
  return c;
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
  const rows = (await answer.text()).split(/\r?\n/).filter(line => line).map(line => line.split('\t')), table = new Float32Array(SKINS * ROWS * 4), files = [];
  const layerOf = file => { if (!file) return -1; const at = files.indexOf(file); return at >= 0 ? at : files.push(file) - 1; };
  let bumps = 0, glows = 0, mirrors = 0;
  rows.slice(0, SKINS).forEach((cells, n) => {
    const [gloss, metal, wide, high, turn, fade, ...rest] = cells.slice(0, 12).map(Number), layer = layerOf(cells[12] || '');
    // I2rScene.cs, Finish: after the picture, the bump map, reflectance and self illumination (none in a scene read by an older add-in).
    const bump = cells[13] || '', more = cells.slice(14, 24).map(Number), has = more.length === 10 && more.every(Number.isFinite);
    const [depth, bumpWide, bumpHigh, bumpTurn, r0, r90, glow, ...glowColour] = has ? more : [0, 1, 1, 0, -1, -1, 0, 1, 1, 1];
    const bumpLayer = bump && depth ? layerOf(bump) : -1;
    if (bumpLayer >= 0) bumps++; if (glow > 0) glows++; if (r0 >= 0) mirrors++;
    [[gloss, metal, layer, fade], [wide, high, turn * Math.PI / 180, bumpLayer], [...rest.slice(0, 3), bumpLayer >= 0 ? depth : 0], [...rest.slice(3, 6), Math.max(0, glow)],
      [bumpWide || 1, bumpHigh || 1, bumpTurn * Math.PI / 180, 0], [...glowColour, 0], [r0, r90, 0, 0]].forEach((four, row) => table.set(four, (row * SKINS + n) * 4));
  });
  const skins = new T.DataTexture(table, SKINS, ROWS, T.RGBAFormat, T.FloatType);
  skins.needsUpdate = true;
  const out = { uniforms: { ...uniforms, skins: { value: skins }, pictures: { value: nothing } }, pictures: files.length, bumps, glows, mirrors, dispose() { this.gone = true; skins.dispose(); if (this.uniforms.pictures.value !== nothing) this.uniforms.pictures.value.dispose(); } };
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

// ---------------------------------------------------------------- photometric webs and the light fittings of a model

/** An IES file (LM-63), read: vertical angles (0 straight down), horizontal ones, and the candelas at each. Null when it cannot be read. */
export function readIes(text) {
  const at = text.search(/TILT\s*=/i);
  if (at < 0) return null;
  const end = text.indexOf('\n', at), tilt = text.slice(at, end < 0 ? undefined : end);
  let n = text.slice(end + 1).trim().split(/[\s,]+/).map(Number);
  if (/TILT\s*=\s*INCLUDE/i.test(tilt)) { const count = n[1]; n = n.slice(2 + 2 * count); }
  const [, , times, nV, nH] = n;
  if (!(nV > 0 && nH > 0) || n.length < 13 + nV + nH + nV * nH) return null;
  let i = 13;
  const v = n.slice(i, i += nV), h = n.slice(i, i += nH), cd = [];
  for (let k = 0; k < nH; k++) cd.push(n.slice(i, i += nV).map(c => c * (times || 1)));
  return { v, h, cd };
}
/** Candelas of a web the way theta (degrees from straight down) and phi (degrees round from its 0 plane), folded as its symmetry has it. */
function candelas(web, theta, phi) {
  const { v, h, cd } = web, last = h[h.length - 1];
  if (theta < v[0] || theta > v[v.length - 1]) return 0;
  phi = ((phi % 360) + 360) % 360;
  if (h.length === 1) phi = h[0];
  else if (last <= 90) { phi %= 180; if (phi > 90) phi = 180 - phi; }
  else if (last <= 180) { if (phi > 180) phi = 360 - phi; }
  const find = (list, x) => { let k = 0; while (k < list.length - 2 && list[k + 1] < x) k++; const span = list[k + 1] - list[k]; return [k, span > 0 ? Math.min(1, Math.max(0, (x - list[k]) / span)) : 0]; };
  const [a, s] = v.length > 1 ? find(v, theta) : [0, 0], [b, t] = h.length > 1 ? find(h, phi) : [0, 0];
  const at = (hb, va) => cd[Math.min(hb, h.length - 1)][Math.min(va, v.length - 1)];
  const low = at(b, a) * (1 - s) + at(b, a + 1) * s, high = at(b + 1, a) * (1 - s) + at(b + 1, a + 1) * s;
  return h.length > 1 ? low * (1 - t) + high * t : low;
}
/** A web as the shaders take it: its candelas by 5 degrees round and under 3 up, to its strongest; and its lumens to its strongest. */
function webPicture(web) {
  const out = new Float32Array(WEB_WIDE * WEB_HIGH);
  let peak = 0, lumens = 0;
  for (let y = 0; y < WEB_HIGH; y++) for (let x = 0; x < WEB_WIDE; x++) {
    const theta = (y + 0.5) / WEB_HIGH * 180, c = candelas(web, theta, (x + 0.5) / WEB_WIDE * 360);
    out[y * WEB_WIDE + x] = c; peak = Math.max(peak, c);
    lumens += c * Math.sin(theta * Math.PI / 180) * (Math.PI / WEB_HIGH) * (2 * Math.PI / WEB_WIDE);
  }
  return { out, peak, lumens };
}
/** The webs in use, one layer each, to the shaders. */
export function setWebs(pictures) {
  if (uniforms.webs.value !== noWebs) uniforms.webs.value.dispose();
  if (!pictures.length) { uniforms.webs.value = noWebs; return; }
  const data = new Uint8Array(WEB_WIDE * WEB_HIGH * 4 * pictures.length);
  pictures.forEach((p, layer) => { for (let k = 0; k < WEB_WIDE * WEB_HIGH; k++) data.fill(Math.round(255 * (p.peak > 0 ? p.out[k] / p.peak : 0)), (layer * WEB_WIDE * WEB_HIGH + k) * 4, (layer * WEB_WIDE * WEB_HIGH + k) * 4 + 4); });
  const all = new T.DataArrayTexture(data, WEB_WIDE, WEB_HIGH, pictures.length);
  all.wrapS = T.RepeatWrapping; all.wrapT = T.ClampToEdgeWrapping;
  all.minFilter = all.magFilter = T.LinearFilter; all.generateMipmaps = false;
  all.needsUpdate = true;
  uniforms.webs.value = all;
}
const websRead = new Map(); // by address: the promise of its picture
/**
 * A model's light fittings (I2rScene.cs, WriteLights): each with the element it belongs to (its number in the model), where its source is,
 * its ways down and across, in the model's own metres; its kind, its colour times its strongest candelas, its spot's cosines and its web.
 */
export async function lampsOf(url) {
  const answer = await fetch(url, { cache: 'no-store' });
  if (!answer.ok) return [];
  const base = url.slice(0, url.lastIndexOf('/') + 1), lamps = [];
  for (const line of (await answer.text()).split(/\r?\n/)) {
    const cells = line.split('\t');
    if (cells.length < 17) continue;
    const n = cells.slice(0, 17).map(Number);
    if (!n.every(Number.isFinite)) continue;
    const [owner, x, y, z, dx, dy, dz, ax, ay, az, kind, lumens, r, g, b, hot, spill] = n, file = cells[17] || '';
    let web = null;
    if (kind === 3 && file) {
      const address = base + encodeURIComponent(file);
      if (!websRead.has(address)) websRead.set(address, fetch(address).then(got => got.ok ? got.text() : '').then(text => { const w = text && readIes(text); return w ? webPicture(w) : null; }).catch(() => null));
      web = await websRead.get(address);
    }
    const kindNow = kind === 3 && !web ? 1 : kind;
    // The strongest candelas: the family's lumens spread as the web, the spot or the hemisphere has them.
    const cone = 2 * Math.PI * (1 - Math.cos(Math.max(1, spill) * Math.PI / 360));
    const peak = kindNow === 3 ? lumens * web.peak / Math.max(1e-6, web.lumens) : kindNow === 2 ? lumens / cone : kindNow === 1 ? lumens / Math.PI : lumens / (4 * Math.PI);
    lamps.push({ owner, at: new T.Vector3(x, y, z), down: new T.Vector3(dx, dy, dz).normalize(), across: new T.Vector3(ax, ay, az).normalize(), kind: kindNow, lumens, peak,
      colour: [r, g, b], hot: Math.cos(Math.max(1, hot) * Math.PI / 360), spill: Math.cos(Math.max(2, spill) * Math.PI / 360), web });
  }
  return lamps;
}

// The glow of every light source, drawn over the model: brighter the darker it is.
const glowLook = new T.ShaderMaterial({
  transparent: true, depthWrite: false, blending: T.AdditiveBlending,
  uniforms: { night: uniforms.night, scale: { value: 1 } },
  vertexShader: 'attribute vec3 tint; attribute float size; varying vec3 c; uniform float scale; void main() { vec4 v = modelViewMatrix * vec4(position, 1.0); c = tint; gl_PointSize = clamp(size * scale / max(-v.z, 0.05), 3.0, 90.0); gl_Position = projectionMatrix * v; }',
  fragmentShader: 'varying vec3 c; uniform float night; void main() { float r = length(gl_PointCoord - 0.5) * 2.0; if (r > 1.0) discard; float a = pow(1.0 - r, 2.2) * (0.35 + 0.9 * night) + smoothstep(0.32, 0.0, r) * 0.9; gl_FragColor = vec4(mix(c, vec3(1.0), smoothstep(0.3, 0.0, r)) * a, a); }',
});
const glowPoints = new T.Points(new T.BufferGeometry(), glowLook);
glowPoints.frustumCulled = false;
export const glowScene = new T.Scene().add(glowPoints);
/** The light sources to glow: where each is, its colour and how big, by its lumens. scale: dots across for a metre at a metre off. */
export function setGlows(list, scale) {
  const g = glowPoints.geometry, n = list.length;
  const at = new Float32Array(n * 3), tint = new Float32Array(n * 3), size = new Float32Array(n);
  list.forEach((one, k) => { one.world.toArray(at, k * 3); tint.set(one.colour, k * 3); size[k] = 0.14 + 0.08 * Math.min(4, Math.sqrt(one.lumens / 1000)); });
  g.setAttribute('position', new T.BufferAttribute(at, 3)); g.setAttribute('tint', new T.BufferAttribute(tint, 3)); g.setAttribute('size', new T.BufferAttribute(size, 1));
  g.setDrawRange(0, n);
  glowLook.uniforms.scale.value = scale;
}