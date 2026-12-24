// A daylight car plant. Six stations along one conveyor, one per step of the business; cars gain parts as they pass, robot arms weld them.
// data: [{ label, value, wait }]  the light tower of a station is filled by value; wait = items waiting there (shown on the sign).
import {
  AdditiveBlending, BoxGeometry, BufferGeometry, Color, CylinderGeometry, DoubleSide, Float32BufferAttribute, Fog, Group, InstancedMesh, LatheGeometry, Mesh, MeshBasicMaterial, MeshPhysicalMaterial, MeshStandardMaterial, Object3D, PlaneGeometry, PMREMGenerator, Scene, TorusGeometry, Vector2,
} from 'three';
import { mergeGeometries } from 'three/examples/jsm/utils/BufferGeometryUtils.js';
import { RoundedBoxGeometry } from 'three/examples/jsm/geometries/RoundedBoxGeometry.js';
import { box, clamp, noise, normalsOf, paint, pixels, rnd } from './stage.js';

const N = 6; const GAP = 2.85; const X = (i) => (i - (N - 1) / 2) * GAP; const LEFT = X(0) - 3.4; const RIGHT = X(N - 1) + 3.4; const FACE = '"Saira Variable", "Be Vietnam Pro", sans-serif'; const SEG = 10;
const flat = (list) => mergeGeometries(list.map((g) => (g.index ? g.toNonIndexed() : g)));
const round = (w, h, d, r, x, y, z) => new RoundedBoxGeometry(w, h, d, 3, r).translate(x, y, z);

function epoxy() { // polished floor with tyre marks
  const a = noise(512, 4, 5); const b = noise(512, 40, 3);
  return pixels(512, (i, x) => { const tyre = Math.abs(((x + a[i] * 40) % 256) - 128) < 9 ? 14 : 0; const k = 74 + a[i] * 44 + (b[i] - 0.5) * 20 - tyre; return [k * 0.94, k, k * 1.09]; }, { repeat: [7, 3] });
}
const ribs = (n) => { const h = new Float32Array(65536); for (let y = 0; y < 256; y++) for (let x = 0; x < 256; x++) h[y * 256 + x] = Math.sin((x / 256) * Math.PI * 2 * n) > 0.2 ? 1 : 0; return normalsOf(h, 256, 1.3, { repeat: [6, 1] }); };
const hazard = () => paint(256, 32, (g) => { g.fillStyle = '#f3c531'; g.fillRect(0, 0, 256, 32); g.fillStyle = '#22262e'; for (let x = -32; x < 256; x += 32) { g.beginPath(); g.moveTo(x, 32); g.lineTo(x + 16, 32); g.lineTo(x + 32, 0); g.lineTo(x + 16, 0); g.fill(); } }, { repeat: [14, 1] });
function windowWall() { // high glazing with the afternoon sky behind
  return paint(1024, 256, (g, w, h) => {
    const s = g.createLinearGradient(0, 0, 0, h); s.addColorStop(0, '#6f9fd8'); s.addColorStop(0.65, '#cfe2f2'); s.addColorStop(1, '#ffe3b8'); g.fillStyle = s; g.fillRect(0, 0, w, h);
    g.fillStyle = 'rgba(255,255,255,.6)'; for (let i = 0; i < 16; i++) { g.beginPath(); g.ellipse(rnd() * w, 70 + rnd() * 130, 50 + rnd() * 90, 6 + rnd() * 12, 0, 0, 7); g.fill(); }
    g.fillStyle = '#39476a'; for (let x = 0; x < w; x += 64) g.fillRect(x, 0, 5, h); for (let y = 0; y < h; y += 84) g.fillRect(0, y, w, 5); for (let x = 0; x < w; x += 256) g.fillRect(x, 0, 18, h);
  }, { repeat: [4, 1] });
}

/* ---------- the car: a crossover lofted from cross sections, so the light runs along real curves ---------- */
const LEN = 1.12; const WIDE = 0.455; const AXLE = [-0.68, 0.7]; const TYRE = 0.178; const ARCH = 0.215; const LOW = 0.19;
const mix = (a, b, k) => a + (b - a) * k; const step = (a, b, x) => { const k = clamp((x - a) / (b - a), 0, 1); return k * k * (3 - 2 * k); };
const plan = (x) => WIDE * Math.pow(Math.max(0, 1 - Math.pow(Math.abs(x) / LEN, 9)), 0.34) * (1 - 0.03 * step(0.4, 1, Math.abs(x))); // half width seen from above
const deck = (x) => (x > 0.46 ? mix(0.545, 0.47, step(0.46, 1.12, x) * 0.75 + ((x - 0.46) / 0.66) * 0.25) : mix(0.545, 0.565, step(0.3, -0.9, x))) - 0.05 * step(0.93, 1.12, Math.abs(x));
const sill = (x) => { let y = LOW + 0.07 * step(0.93, 1.12, Math.abs(x)); for (const w of AXLE) { const d = Math.abs(x - w); if (d < ARCH) y = Math.max(y, TYRE + Math.sqrt(ARCH * ARCH - d * d)); } return y; };
const flank = (k) => (k < 0.8 ? 0.955 + 0.045 * Math.sin((k / 0.8) * 2.7) + (k > 0.62 ? 0.012 : 0) : mix(0.8, 0.974, Math.sqrt(Math.max(0, 1 - ((k - 0.8) / 0.2) ** 2)))); // 0 sill, 1 bonnet edge
const sideZ = (x, y) => plan(x) * flank(clamp((y - LOW) / (deck(x) - LOW), 0, 1));
function loft(xs, ring) { // ring(x) -> [[y, z], ...] from +z to -z
  const rows = xs.map((x) => ring(x).map(([y, z]) => [x, y, z])); const m = rows[0].length; const at = []; for (let i = 0; i < rows.length - 1; i++) for (let j = 0; j < m - 1; j++) { const p = i * m + j; at.push(p, p + 1, p + m, p + 1, p + m + 1, p + m); }
  const g = new BufferGeometry(); g.setAttribute('position', new Float32BufferAttribute(rows.flat(2), 3)); g.setIndex(at); g.computeVertexNormals(); g.setAttribute('uv', new Float32BufferAttribute(new Float32Array((g.attributes.position.count) * 2), 2)); return g;
}
const span = (a, b, n) => Array.from({ length: n + 1 }, (_, i) => mix(a, b, i / n));
const both = (f) => [f(1), f(-1)];
const onSide = (x0, x1, y0, y1, out = 0.004, n = 6) => both((s) => loft(span(x0, x1, n), (x) => span(y1, y0, 5).map((y) => [y, s * (sideZ(x, y) + out)]))); // a strip lying on the door skin
const nose = (z, dir) => dir * LEN * Math.pow(Math.max(0, 1 - Math.pow(Math.min(1, Math.abs(z) / WIDE), 1 / 0.34)), 1 / 9);
const onNose = (z0, z1, y0, y1, dir, out = 0.006) => { const g = loft(span(z0, z1, 14), () => span(y1, y0, 3).map((y) => [y, 0])); const p = g.attributes.position; for (let i = 0; i < p.count; i++) { const z = p.getX(i); const y = p.getY(i); p.setXYZ(i, nose(z, dir) + dir * (out - 0.09 * step(0.4, 0.54, y) * 0.2), y, z); } g.computeVertexNormals(); return g; };
const ROOF = [[0.6, 0.53], [0.5, 0.585], [0.36, 0.675], [0.2, 0.765], [0.08, 0.803], [-0.1, 0.82], [-0.35, 0.818], [-0.62, 0.797], [-0.8, 0.762], [-0.9, 0.69], [-0.99, 0.56]];
const roofY = (x) => { for (let i = 0; i < ROOF.length - 1; i++) { const [a, ya] = ROOF[i]; const [b, yb] = ROOF[i + 1]; if (x <= a && x >= b) return mix(ya, yb, (a - x) / (a - b)); } return 0.53; };
const cabin = (x, a) => { const top = roofY(x); const belt = 0.52; const y = belt + (top - belt) * Math.pow(Math.max(0, Math.cos(a)), 0.4); const ends = 1 - 0.1 * step(0.2, 0.6, x) - 0.1 * step(-0.6, -0.99, x); return [y, 0.428 * ends * Math.pow(Math.sin(Math.abs(a)), 0.42) * Math.sign(a) * (1 - 0.23 * ((y - belt) / 0.3))]; };
const HALF = Math.PI / 2; const skin = (x0, x1, a0, a1, n, m, out) => loft(span(x0, x1, n), (x) => span(a0, a1, m).map((a) => { const [y, z] = cabin(x, a); return [y + out * Math.max(0.2, Math.cos(a)), z + out * Math.sin(a)]; }));
function carParts() {
  const xs = []; for (let i = 0; i <= 150; i++) xs.push(-LEN * Math.cos((i / 150) * Math.PI) * 0.9999); for (const w of AXLE) xs.push(w - ARCH + 0.0005, w + ARCH - 0.0005, w - ARCH - 0.0005, w + ARCH + 0.0005); xs.sort((a, b) => a - b);
  const body = loft(xs, (x) => { const d = deck(x); const b = Math.min(sill(x), d - 0.02); const half = []; for (const k of [0, 0.3, 0.55, 0.72]) half.push([d + 0.018 * (1 - k * k), plan(x) * k]); for (const k of [1, 0.985, 0.95, 0.9, 0.85, 0.8]) half.push([LOW + (d - LOW) * k, plan(x) * flank(k)]); const from = LOW + (d - LOW) * 0.8; for (let j = 1; j <= 9; j++) { const y = mix(from, b, j / 9); half.push([y, sideZ(x, y)]); } half.push([b + 0.004, sideZ(x, b) * 0.9]); return [...half.slice(1).reverse(), ...half.map(([y, z]) => [y, -z])]; });
  const wheel = []; const rim = []; const disc = []; const lip = [];
  for (const x of AXLE) for (const s of [-1, 1]) { const z = s * 0.375; wheel.push(new LatheGeometry([[0.118, -0.07], [0.15, -0.078], [0.17, -0.066], [TYRE, -0.045], [TYRE, 0.045], [0.17, 0.066], [0.15, 0.078], [0.118, 0.07]].map(([r, y]) => new Vector2(r, y)), 40).rotateX(HALF).translate(x, TYRE, z)); disc.push(new CylinderGeometry(0.118, 0.118, 0.03, 30).rotateX(HALF).translate(x, TYRE, z + s * 0.02));
    rim.push(new TorusGeometry(0.114, 0.0085, 8, 36).translate(x, TYRE, z + s * 0.07), new CylinderGeometry(0.026, 0.03, 0.02, 18).rotateX(HALF).translate(x, TYRE, z + s * 0.066)); for (let k = 0; k < 5; k++) for (const e of [-0.13, 0.13]) rim.push(box(0.017, 0.094, 0.016, 0, 0.066, 0).rotateZ(k * 1.2566 + e).translate(x, TYRE, z + s * 0.062));
    lip.push(new TorusGeometry(ARCH + 0.004, 0.017, 8, 34, Math.PI * 0.98).rotateZ(Math.PI * 0.01).translate(x, TYRE, s * (WIDE - 0.012))); }
  return {
    frame: flat([box(2, 0.05, 0.08, 0, 0.2, 0.26), box(2, 0.05, 0.08, 0, 0.2, -0.26), box(0.08, 0.05, 0.6, -0.9, 0.2, 0), box(0.08, 0.05, 0.6, 0, 0.2, 0), box(0.08, 0.05, 0.6, 0.95, 0.2, 0), round(0.4, 0.22, 0.42, 0.03, 0.72, 0.34, 0), ...AXLE.map((x) => new CylinderGeometry(0.028, 0.028, 0.74, 10).rotateX(HALF).translate(x, TYRE, 0))]),
    shell: flat([body, skin(0.1, -0.86, -0.62, 0.62, 26, 14, 0.006), ...both((s) => skin(0.56, 0.1, s * 0.62, s * 0.86, 12, 3, 0.006)), ...both((s) => skin(0.1, -0.86, s * 0.62, s * 0.78, 24, 3, 0.006)), ...both((s) => skin(-0.7, -0.97, s * 0.62, s * HALF, 8, 10, 0.006))]),
    glass: skin(0.59, -0.98, -HALF, HALF, 46, 30, 0),
    under: flat([box(1.98, 0.24, 0.6, 0, 0.32, 0), ...onSide(-0.46, 0.48, LOW, LOW + 0.055, 0.006), ...lip, ...both((s) => skin(-0.17, -0.225, s * 0.8, s * HALF, 2, 8, 0.004)), ...both((s) => round(0.11, 0.07, 0.075, 0.025, 0.31, 0.575, s * 0.485)), onNose(-0.3, 0.3, 0.365, 0.43, 1), onNose(-0.34, 0.34, 0.225, 0.285, 1), onNose(-0.36, 0.36, 0.215, 0.29, -1), ...both((s) => box(0.86, 0.016, 0.02, -0.36, 0.835, s * 0.3))]),
    seams: flat([...[0.44, -0.2, -0.62].flatMap((x) => onSide(x - 0.004, x + 0.004, 0.25, 0.51, 0.0035, 1)), ...onSide(-0.62, 0.44, 0.247, 0.254, 0.0035, 10)]),
    chrome: flat([...[0.02, -0.46].flatMap((x) => onSide(x - 0.05, x + 0.05, 0.445, 0.462, 0.012, 2)), ...both((s) => loft(span(0.42, -0.72, 20), (x) => [[0.532, s * (sideZ(x, 0.52) * 0.985)], [0.52, s * (sideZ(x, 0.51) + 0.005)]])), onNose(-0.06, 0.06, 0.385, 0.412, 1, 0.012), onNose(-0.1, 0.1, 0.36, 0.41, -1, 0.01)]), wheel: flat(wheel), rim: flat(rim), disc: flat(disc),
    lights: flat([onNose(0.25, 0.425, 0.405, 0.445, 1, 0.011), onNose(-0.425, -0.25, 0.405, 0.445, 1, 0.011)]), tails: flat([onNose(-0.425, 0.425, 0.445, 0.468, -1, 0.012), onNose(0.29, 0.43, 0.41, 0.468, -1, 0.011), onNose(-0.43, -0.29, 0.41, 0.468, -1, 0.011)]),
  };
}
/** What shiny things reflect: a dark hall with long tube lights. */
function hall(gl) {
  const s = new Scene(); s.background = new Color('#56647a'); const add = (w, h, d, x, y, z, k, c = '#ffffff') => { const m = new Mesh(new BoxGeometry(w, h, d), new MeshBasicMaterial({ color: new Color(c).multiplyScalar(k) })); m.position.set(x, y, z); s.add(m); };
  add(60, 0.5, 60, 0, -4, 0, 0.32, '#8b97a8'); for (const z of [-5, -1.5, 2.4, 7]) add(40, 0.2, 0.75, 0, 7, z, 9); add(40, 4.5, 0.3, 0, 5, 15, 2.6, '#ffe6c2'); add(40, 1.2, 0.3, 0, 0.5, 13, 0.25, '#2c3a5c');
  const pm = new PMREMGenerator(gl); const t = pm.fromScene(s, 0.015).texture; pm.dispose(); s.traverse((o) => { o.geometry?.dispose(); o.material?.dispose(); }); return t;
}

export function build({ scene, gl, key, lamp, redraw }) {
  scene.fog = new Fog('#8d9db8', 20, 60); scene.environment = hall(gl); scene.environmentIntensity = 0.55; key.color.set('#ffe9c9'); key.intensity = 3.1; key.position.set(-7, 12, 7); Object.assign(key.shadow.camera, { left: -13, right: 13, top: 8, bottom: -8 }); key.shadow.mapSize.set(2048, 2048);
  const blue = new MeshStandardMaterial({ color: '#3a52bd', roughness: 0.36, metalness: 0.35 }); const white = new MeshStandardMaterial({ color: '#f1f4f8', roughness: 0.45, metalness: 0.15 }); const steel = new MeshStandardMaterial({ color: '#aab4c2', roughness: 0.34, metalness: 0.8 }); const dark = new MeshStandardMaterial({ color: '#2b303b', roughness: 0.62, metalness: 0.3 });
  const mesh = (geo, mat, parent = scene, cast = true) => { const m = new Mesh(geo, mat); m.castShadow = cast; m.receiveShadow = true; parent.add(m); return m; };

  // hall
  mesh(new PlaneGeometry(56, 24).rotateX(-Math.PI / 2).translate(0, 0.003, 0), new MeshStandardMaterial({ map: epoxy(), roughness: 0.24, metalness: 0.15 }), scene, false);
  const line = new MeshStandardMaterial({ color: '#f0bd1f', roughness: 0.7 }); for (const z of [2.5, -2.6]) mesh(new PlaneGeometry(50, 0.09).rotateX(-Math.PI / 2).translate(0, 0.008, z), line, scene, false);
  const sky = windowWall(); mesh(new PlaneGeometry(60, 2.7).translate(0, 5.6, -8), new MeshBasicMaterial({ map: sky, fog: false }), scene, false);
  mesh(box(60, 4.3, 0.3, 0, 2.15, -7.9), new MeshStandardMaterial({ color: '#4d5f8f', roughness: 0.5, metalness: 0.5, normalMap: ribs(12) }), scene, false); mesh(box(60, 0.34, 0.36, 0, 4.3, -7.86), new MeshStandardMaterial({ color: '#e9b93a', roughness: 0.6 }), scene, false);
  const pool = paint(128, 128, (g) => { const r = g.createRadialGradient(64, 64, 0, 64, 64, 64); r.addColorStop(0, 'rgba(255,255,255,.5)'); r.addColorStop(1, 'rgba(255,255,255,0)'); g.fillStyle = r; g.fillRect(0, 0, 128, 128); }); const pools = []; for (let i = 0; i < N; i++) pools.push(new PlaneGeometry(3.4, 4.6).rotateX(-Math.PI / 2).translate(X(i), 0.012, 2.1)); mesh(flat(pools), new MeshBasicMaterial({ map: pool, color: '#c9d8ff', transparent: true, opacity: 0.42, blending: AdditiveBlending, depthWrite: false }), scene, false);
  const truss = []; for (let x = -22; x <= 22; x += 5.7) { truss.push(box(0.26, 8, 0.26, x, 4, -7.4)); for (let k = 0; k < 7; k++) truss.push(box(0.1, 1.2, 0.1, x, 6.9, -7 + k * 1.3, 0, k % 2 ? 0.8 : -0.8)); truss.push(box(0.14, 0.14, 10, x, 7.4, -2.6), box(0.14, 0.14, 10, x, 6.45, -2.6)); } truss.push(box(50, 0.14, 0.14, 0, 6.45, -3), box(50, 0.14, 0.14, 0, 6.45, 1)); mesh(flat(truss), new MeshStandardMaterial({ color: '#73819c', roughness: 0.5, metalness: 0.5 }), scene, false);
  const racks = []; const bins = []; for (let r = 0; r < 9; r++) { const x = -19 + r * 4.7; for (const s of [-1.6, 1.6]) racks.push(box(0.07, 2.5, 0.07, x + s, 1.25, -6.2), box(0.07, 2.5, 0.07, x + s, 1.25, -5.4)); for (const y of [0.35, 1.15, 1.95]) { racks.push(box(3.3, 0.06, 0.9, x, y, -5.8)); for (let b = 0; b < 6; b++) if (rnd() > 0.18) bins.push([x - 1.32 + b * 0.53, y + 0.2, -5.7 + rnd() * 0.1]); } } mesh(flat(racks), blue, scene, false);
  const o = new Object3D(); const crate = new InstancedMesh(new RoundedBoxGeometry(0.44, 0.32, 0.6, 2, 0.03), new MeshStandardMaterial({ roughness: 0.7 }), bins.length); const c0 = new Color(); bins.forEach((b, i) => { o.position.set(...b); o.updateMatrix(); crate.setMatrixAt(i, o.matrix); crate.setColorAt(i, c0.set(['#b98a52', '#c79a60', '#2f3f73', '#a87a45', '#5b6780'][i % 5])); }); scene.add(crate);

  // conveyor
  mesh(flat([box(RIGHT - LEFT + 1, 0.42, 1.5, 0, 0.21, 0)]), new MeshStandardMaterial({ color: '#6b7688', roughness: 0.45, metalness: 0.6, normalMap: ribs(20) })); mesh(flat([box(RIGHT - LEFT + 1, 0.07, 0.1, 0, 0.46, 0.75), box(RIGHT - LEFT + 1, 0.07, 0.1, 0, 0.46, -0.75)]), blue);
  mesh(new PlaneGeometry(RIGHT - LEFT + 1, 0.09).translate(0, 0.1, 0.756), new MeshStandardMaterial({ map: hazard(), roughness: 0.7 }), scene, false);
  const rolls = Math.floor((RIGHT - LEFT) / 0.24); const roll = new InstancedMesh(new CylinderGeometry(0.075, 0.075, 1.36, 14).rotateX(Math.PI / 2), steel, rolls); roll.receiveShadow = true; const mark = new InstancedMesh(new BoxGeometry(0.02, 0.012, 1.3), dark, rolls); scene.add(roll, mark); for (let i = 0; i < rolls; i++) { o.position.set(LEFT + 0.1 + i * 0.24, 0.42, 0); o.rotation.set(0, 0, 0); o.updateMatrix(); roll.setMatrixAt(i, o.matrix); }

  // stations
  const legs = flat([box(0.16, 3.1, 0.16, -1.06, 1.55, -1.15), box(0.16, 3.1, 0.16, 1.06, 1.55, -1.15), box(2.5, 0.2, 0.24, 0, 3.05, -1.15), box(0.34, 0.06, 0.34, -1.06, 0.03, -1.15), box(0.34, 0.06, 0.34, 1.06, 0.03, -1.15), box(0.1, 0.1, 1.5, -0.7, 3.05, -0.4), box(0.1, 0.1, 1.5, 0.7, 3.05, -0.4), box(1.5, 0.1, 0.1, 0, 3.05, 0.32)]); const tube = flat([round(1.3, 0.05, 0.12, 0.02, 0, 2.97, 0.32), round(1.3, 0.05, 0.12, 0.02, 0, 2.97, -0.5)]); const tubeMat = new MeshBasicMaterial({ color: '#ffffff' });
  const board = flat([round(2.36, 1.06, 0.12, 0.05, 0, 3.78, -1.02), box(0.06, 0.3, 0.06, -0.8, 3.2, -1.08), box(0.06, 0.3, 0.06, 0.8, 3.2, -1.08)]); const cell = new CylinderGeometry(0.085, 0.085, 0.125, 20); const hit = box(2.6, 4.4, 2.6, 0, 2.2, 0); const hidden = new MeshBasicMaterial({ visible: false });
  const stations = Array.from({ length: N }, (_, i) => {
    const g = new Group(); g.userData.i = i; g.position.x = X(i); scene.add(g); mesh(legs, blue, g); mesh(tube, tubeMat, g, false); mesh(board, dark, g); mesh(hit, hidden, g, false);
    const print = paint(768, 336, () => {}); const sign = mesh(new PlaneGeometry(2.24, 0.98).translate(0, 3.78, -0.955), new MeshBasicMaterial({ map: print, toneMapped: false }), g, false); const col = new InstancedMesh(cell, new MeshBasicMaterial(), SEG); col.position.set(1.06, 1.25, -1.0); g.add(col); mesh(flat([new CylinderGeometry(0.1, 0.1, 0.06, 20).translate(1.06, 1.15, -1), new CylinderGeometry(0.1, 0.1, 0.05, 20).translate(1.06, 1.25 + SEG * 0.15, -1)]), dark, g, false); for (let k = 0; k < SEG; k++) { o.position.set(0, k * 0.15, 0); o.updateMatrix(); col.setMatrixAt(k, o.matrix); }
    // robot arm
    const arm = new Group(); arm.position.set(i % 2 ? 0.1 : -0.95, 0, i % 2 ? -1.42 : 1.5); arm.rotation.y = i % 2 ? Math.PI : 0; g.add(arm); mesh(flat([new CylinderGeometry(0.27, 0.31, 0.2, 32).translate(0, 0.1, 0), new CylinderGeometry(0.2, 0.22, 0.3, 32).translate(0, 0.34, 0)]), dark, arm); const turn = new Group(); turn.position.y = 0.5; arm.add(turn); mesh(flat([round(0.32, 0.36, 0.34, 0.06, 0, 0.1, 0), new CylinderGeometry(0.15, 0.15, 0.42, 26).rotateX(Math.PI / 2).translate(0, 0.24, 0)]), white, turn);
    const up = new Group(); up.position.y = 0.24; turn.add(up); mesh(flat([round(0.19, 0.95, 0.2, 0.06, 0, 0.47, 0), new CylinderGeometry(0.13, 0.13, 0.32, 26).rotateX(Math.PI / 2).translate(0, 0.94, 0)]), blue, up); const fore = new Group(); fore.position.y = 0.94; up.add(fore); mesh(flat([round(0.15, 0.78, 0.16, 0.05, 0, 0.4, 0), new CylinderGeometry(0.09, 0.09, 0.24, 22).rotateX(Math.PI / 2).translate(0, 0.78, 0)]), white, fore); mesh(flat([new TorusGeometry(0.1, 0.016, 8, 20, 4).translate(0.11, 0.3, 0.02), new TorusGeometry(0.1, 0.016, 8, 20, 4).translate(0.11, 0.55, 0.02)]), dark, fore, false);
    const hand = new Group(); hand.position.y = 0.78; fore.add(hand); mesh(flat([new CylinderGeometry(0.055, 0.07, 0.16, 18).translate(0, 0.1, 0), box(0.03, 0.18, 0.05, -0.06, 0.25, 0, 0.14), box(0.03, 0.18, 0.05, 0.06, 0.25, 0, -0.14)]), dark, hand); const spark = lamp(0, 0.36, 0, 0.5, '#bcd4ff', hand); const wash = lamp(0, 2.7, 0, 1.6, '#cfe0ff', g);
    return { g, print, sign, col, turn, up, fore, hand, spark, wash, pop: 0, fill: -1, want: 0, phase: rnd() * 6 };
  });

  // cars on the belt
  const P = carParts(); const colours = ['#a3151f', '#e9edf2', '#1f3aa8', '#6f7985', '#11151d', '#c2791c', '#0f6b73', '#e9edf2']; const primer = new Color('#9aa5b3'); const M = (color, roughness, metalness = 0) => new MeshStandardMaterial({ color, roughness, metalness, side: DoubleSide }); const rubber = M('#15171b', 0.85); const pane = M('#0c121c', 0.04, 0.7); const under = M('#14171d', 0.55, 0.1); const alloy = M('#cdd4dd', 0.2, 0.95); const drum = M('#4d545e', 0.4, 0.8); const front = new MeshBasicMaterial({ color: '#fdfbf0', side: DoubleSide }); const rear = new MeshBasicMaterial({ color: '#e0262d', side: DoubleSide });
  const cars = Array.from({ length: 7 }, (_, i) => { const g = new Group(); scene.add(g); const coat = new MeshPhysicalMaterial({ color: primer, roughness: 0.34, metalness: 0.4, clearcoat: 0, clearcoatRoughness: 0.04, side: DoubleSide }); mesh(P.frame, steel, g); return { g, coat, tone: new Color(colours[i]), shell: mesh(P.shell, coat, g), glass: mesh(P.glass, pane, g, false), wheel: [mesh(P.wheel, rubber, g), mesh(P.rim, alloy, g, false), mesh(P.disc, drum, g, false)], trim: [mesh(P.under, under, g, false), mesh(P.seams, under, g, false), mesh(P.chrome, alloy, g, false)], a: mesh(P.lights, front, g, false), b: mesh(P.tails, rear, g, false), at: i / 7 }; });
  const hot = new Color('#5b7cff'); const cold = new Color('#c3ccd9'); const amber = new Color('#f5a524');

  const write = (s, d) => { const g = s.print.image.getContext('2d'); g.fillStyle = '#141b38'; g.fillRect(0, 0, 768, 336); g.fillStyle = 'rgba(120,150,255,.08)'; for (let y = 0; y < 336; y += 6) g.fillRect(0, y, 768, 2); g.textAlign = 'left'; g.fillStyle = '#b9c6ff'; let px = 66; do { g.font = `500 ${px}px ${FACE}`; px -= 3; } while (g.measureText(d.label).width > 690 && px > 34); g.fillText(d.label, 38, 84); g.fillStyle = '#ffffff'; g.font = `600 190px ${FACE}`; const t = d.value.toLocaleString('vi-VN'); g.fillText(t, 32, 278); const w = g.measureText(t).width; if (d.wait > 0) { g.font = `600 64px ${FACE}`; g.fillStyle = '#ffc65c'; g.fillText(`${d.wait} chờ`, 58 + w, 272); } s.print.needsUpdate = true; };

  return {
    eye: [-4.2, 3.1, 16.2], look: [0, 2.2, 0], fov: 23.5, aspect: 2.5, sway: 1.5, hot: stations.map((s) => s.g),
    setData(list = []) { const rows = (list || []).slice(0, N); const max = Math.max(1, ...rows.map((r) => r.value)); stations.forEach((s, i) => { const d = rows[i]; s.g.visible = Boolean(d); if (!d) return; s.wait = d.wait || 0; s.want = d.value ? Math.max(1, Math.round(Math.sqrt(d.value / max) * SEG)) : 0; s.fill = -1; write(s, d); }); cars.forEach((c) => { c.g.visible = rows.some((r) => r.value > 0); }); },
    update(t, dt, { open, mouse, live }) {
      const e = 1 - Math.pow(0.86, dt); const v = live ? 0.0165 : 0.008;
      stations.forEach((s, i) => { const on = open === i; s.pop += ((on ? 1 : 0) - s.pop) * e; const n = Math.min(s.want, Math.floor(clamp((t - 0.3) * 9, 0, s.want))); if (n !== s.fill) { s.fill = n; for (let k = 0; k < SEG; k++) s.col.setColorAt(k, k < n ? (s.wait > 0 && k === n - 1 ? amber : hot) : cold); s.col.instanceColor.needsUpdate = true; }
        const q = t * 1.15 + s.phase; const reach = Math.sin(q); s.turn.rotation.y = Math.sin(q * 0.5) * 0.45 + mouse.x * 0.25; s.up.rotation.x = -0.35 + reach * 0.16 - s.pop * 0.12; s.fore.rotation.x = -1.42 + Math.cos(q * 1.1) * 0.24; s.hand.rotation.x = -0.5 + reach * 0.3; const weld = reach > 0.35 ? 0.35 + Math.abs(Math.sin(t * 31 + i)) * 0.65 : 0; s.spark.material.opacity = weld; s.spark.scale.setScalar(0.2 + weld * 0.55); s.wash.material.opacity = 0.05 + s.pop * 0.5; s.sign.scale.setScalar(1 + s.pop * 0.05); s.sign.position.set(0, -s.pop * 0.19, s.pop * 0.14); });
      cars.forEach((c, i) => { c.at += (v * dt) / 60 * 3; if (c.at > 1) c.at -= 1; const x = LEFT + c.at * (RIGHT - LEFT); c.g.position.x = x; const p = (x - X(0)) / GAP; c.shell.visible = p > 0; c.coat.color.copy(primer).lerp(c.tone, clamp((p - 1) * 1.4, 0, 1)); c.coat.clearcoat = clamp((p - 1) * 1.4, 0, 1); c.glass.visible = p > 2; c.wheel.forEach((m) => { m.visible = p > 0.5; }); c.trim.forEach((m) => { m.visible = p > 2.2; }); c.a.visible = c.b.visible = p > 3; const edge = Math.min(x - LEFT, RIGHT - x); c.g.scale.setScalar(clamp(edge * 1.6, 0.001, 1) * 1.3); c.g.position.y = 0.5 + Math.sin(t * 11 + i) * 0.002; });
      for (let i = 0; i < rolls; i++) { const a = t * 2.4 + i; o.position.set(LEFT + 0.1 + i * 0.24 + Math.cos(a) * 0.076, 0.42 + Math.sin(a) * 0.076, 0); o.rotation.set(0, 0, a); o.scale.setScalar(1); o.updateMatrix(); mark.setMatrixAt(i, o.matrix); } mark.instanceMatrix.needsUpdate = true; redraw();
    },
  };
}
