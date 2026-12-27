// SPDX-License-Identifier: MIT
/* Horizon bar: a themed canvas progress bar for a receding horizon planner. No dependencies. Colors: dawnline.css */
export class HorizonBar {
  static NAMES = ['done-1', 'done-2', 'done-3', 'done-ground', 'ahead-1', 'ahead-2', 'ahead-3', 'ahead-ground', 'plan', 'graph', 'trail', 'sun', 'pop', 'old'];
  static FALLBACK = ['#f58f8d', '#ffc79b', '#ffe9b8', '#6d2c54', '#1d0d2a', '#3b1a45', '#6d2f5c', '#170920', '#ffe27a', '#ffe3ea', '#4a1a45', '#fffbe4', '#ffe3ea', '#f0808a'];
  // marker shape and particle motion for each scene
  static KIT = { hills: ['orb', 'twinkle'], forge: ['orb', 'rise'], forest: ['orb', 'drift'], islands: ['star', 'twinkle'], hall: ['orb', 'twinkle'], stones: ['diamond', 'rise'], grid: ['square', 'none'], peaks: ['orb', 'fall'], blossom: ['flower', 'petal'], karst: ['flame', 'rise'] };

  constructor(canvas, invalidate) {
    this.invalidate = invalidate;
    this.c = canvas; this.g = canvas.getContext('2d'); this.pos = this.p = this.t = 0; this.y = .5; this.t0 = -99; this.s = null; this.old = [];
    this.still = matchMedia('(prefers-reduced-motion:reduce)').matches;
    this.ro = new ResizeObserver(() => this.refresh()); this.ro.observe(canvas);
    this.mo = new MutationObserver(() => this.refresh());
    for (const el of new Set([document.documentElement, canvas.closest('[data-theme]')])) if (el) this.mo.observe(el, { attributes: true, attributeFilter: ['data-theme'] });
    // Moving to a different display can change the pixel ratio without
    // changing the canvas's size in CSS pixels.
    this.watchScale = () => {
      this.scaleQuery = matchMedia(`(resolution: ${window.devicePixelRatio}dppx)`);
      this.scaleQuery.addEventListener('change', this.watchScale, { once: true });
      this.refresh();
    };
    this.watchScale();
  }
  destroy() {
    this.ro.disconnect();
    this.mo.disconnect();
    this.scaleQuery.removeEventListener('change', this.watchScale);
  }

  /* Re-read colors and repaint the scenery. Runs by itself on resize and on theme change. */
  refresh() {
    const { width: w, height: h } = this.c.getBoundingClientRect();
    if (!w || !h) return;
    const cs = getComputedStyle(this.c), probe = document.createElement('span'), one = document.createElement('canvas');
    one.width = one.height = 1; const o = one.getContext('2d', { willReadFrequently: true });
    probe.style.display = 'none'; this.c.parentElement?.append(probe);
    this.C = {};
    HorizonBar.NAMES.forEach((n, i) => {
      const raw = cs.getPropertyValue('--bar-' + n).trim(); probe.style.color = ''; if (raw) probe.style.color = raw;
      o.fillStyle = HorizonBar.FALLBACK[i]; if (probe.style.color) o.fillStyle = getComputedStyle(probe).color;
      o.fillRect(0, 0, 1, 1); this.C[n] = [...o.getImageData(0, 0, 1, 1).data].slice(0, 3);
    });
    probe.remove();
    const sc = cs.getPropertyValue('--bar-scene').trim(); this.kind = HorizonBar.KIT[sc] ? sc : 'hills';
    this.font = cs.fontFamily; this.radius = Math.min(12, parseFloat(cs.getPropertyValue('--radius')) || 0);
    this.w = w;
    this.h = h;
    this.ratio = window.devicePixelRatio || 1;
    const width = Math.max(1, Math.round(w * this.ratio));
    const height = Math.max(1, Math.round(h * this.ratio));
    this.scaleX = width / w;
    this.scaleY = height / h;
    // Paint both landscapes at the exact backing resolution of the overlay.
    const make = done => {
      const layer = document.createElement('canvas');
      layer.width = width;
      layer.height = height;
      if (done !== null) {
        const g = layer.getContext('2d');
        g.scale(this.scaleX, this.scaleY);
        this.scene(g, w, h, done);
      }
      return layer;
    };
    this.night = make(false); this.day = make(true); this.mix = make(null);
    this.mixBoundary = undefined;
    this.invalidate();
  }
  static css(c, a = 1) { return `rgba(${c.map(Math.round)},${a})`; }
  static blend(a, b, t) { return a.map((v, i) => v + (b[i] - v) * t); }

  /* ---------- Scenery: painted twice with the same shapes, once dormant and once awake ---------- */
  scene(g, w, h, on) {
    const self = this, C = this.C, css = HorizonBar.css, bl = HorizonBar.blend, S = on ? 'done-' : 'ahead-', k = h / 360;
    const rnd = n => { const v = Math.sin(n * 127.1) * 43758.5; return v - Math.floor(v); };
    const s1 = C[S + 1], s2 = C[S + 2], s3 = C[S + 3], gr = C[S + 'ground'], deep = on && (this.kind === 'karst' || this.kind === 'forge'), far = deep ? bl(s2, gr, .3) : s3, L = [bl(far, gr, .3), bl(far, gr, .58), bl(far, gr, .82)], pop = C.pop;
    const fill = c => { g.fillStyle = Array.isArray(c) ? css(c) : c; };
    const poly = (c, ...p) => { fill(c); g.beginPath(); p.forEach(([x, y], i) => i ? g.lineTo(x, y) : g.moveTo(x, y)); g.fill(); };
    const circ = (c, x, y, r) => { fill(c); g.beginPath(); g.arc(x, y, r, 0, 7); g.fill(); };
    const rect = (c, x, y, a, b) => { fill(c); g.fillRect(x, y, a, b); };
    const each = (gap, seed, fn) => { for (let i = 0, x = rnd(seed) * gap * h * .5; x < w + gap * h; i++) { fn(x, i, rnd(i * 3 + seed), rnd(i * 5 + seed + 40)); x += gap * h * (.6 + rnd(i + seed + 9) * .8); } };
    const ridge = (c, base, amp, seed, jag) => {
      const f = 1 / (h * .28), y = x => { const a = x * f + seed; if (jag) { const tri = v => Math.abs((v % 2 + 2) % 2 - 1); return h * (base - amp * (tri(a * .55) * .75 + tri(a * 1.37) * .35 + tri(a * 3.1) * .1)); } return h * (base - amp * (Math.sin(a * .7) * .4 + Math.abs(Math.sin(a * .43 + seed)) * .7 + Math.sin(a * 2.3) * .08)); };
      fill(c); g.beginPath(); g.moveTo(0, h); for (let x = 0; x <= w + 3; x += 3) g.lineTo(x, y(x)); g.lineTo(w, h); g.fill(); return y;
    };
    const stars = (n, c) => { for (let i = 0; i < w / h * n; i++) { fill(css(c, .2 + rnd(i + 50) * .6)); const r = (.8 + rnd(i + 70) * 1.3) * Math.max(.6, k); g.fillRect(rnd(i) * w, rnd(i + 400) * h * .62, r, r); } };
    const clouds = (c, a) => each(.9, 3, (x, i, r) => { const y = (.1 + r * .3) * h, R = (.1 + r * .1) * h; fill(css(c, a)); g.beginPath(); g.ellipse(x, y, R * 2, R * .16, 0, 0, 7); g.ellipse(x + R * .4, y - R * .14, R, R * .18, 0, 0, 7); g.fill(); });
    const pine = (c, x, b, H, cap) => { for (let j = 0; j < 3; j++) { const t = b - H + j * H * .25, r = H * (.13 + j * .08); fill(c); g.beginPath(); g.moveTo(x, t); g.quadraticCurveTo(x + r * .3, t + H * .25, x + r, t + H * .4); g.lineTo(x - r, t + H * .4); g.quadraticCurveTo(x - r * .3, t + H * .25, x, t); g.fill(); if (cap) poly(cap, [x, t], [x + r * .42, t + H * .24], [x, t + H * .17], [x - r * .42, t + H * .24]); } rect(c, x - H * .03, b - H * .2, H * .06, H * .22); };
    const glow = (c, x, y, r, a) => { const q = g.createRadialGradient(x, y, 0, x, y, r); q.addColorStop(0, css(c, a)); q.addColorStop(1, css(c, 0)); g.fillStyle = q; g.fillRect(x - r, y - r, r * 2, r * 2); };

    const sky = g.createLinearGradient(0, 0, 0, h * .88); [s1, s2, s3].forEach((c, i) => sky.addColorStop(i / 2, css(c))); g.fillStyle = sky; g.fillRect(0, 0, w, h);
    const floor = (y = .95) => rect(gr, 0, h * y, w, h * (1 - y) + 1);

    ({
      hills() {
        on ? clouds([255, 255, 255], .28) : stars(24, C.graph);
        ridge(L[0], .68, .2, 1); ridge(L[1], .78, .16, 4); ridge(L[2], .88, .12, 8); floor();
        each(.13, 20, (x, i, r) => pine(gr, x, h * .97, (.1 + r * .14) * h));
      },
      forge() {
        if (on) glow(s3, w * .5, h * .8, h * 2.5, .25);
        each(2.1, 5, (x, i, r) => { const t = h * (.34 + r * .12), b = h * .85, R = h * .62; poly(L[0], [x - R, b], [x - R * .16, t], [x - R * .06, t + h * .025], [x + R * .08, t + h * .02], [x + R * .16, t], [x + R, b]);
          if (on) { glow([255, 200, 90], x, t, h * .3, .7); poly(C.pop, [x - R * .15, t + h * .004], [x - R * .06, t + h * .026], [x + R * .08, t + h * .021], [x + R * .15, t + h * .004], [x + R * .17, t + h * .1], [x + R * .13, t + h * .06], [x + R * .12, t + h * .22], [x + R * .06, t + h * .08], [x - R * .01, t + h * .3], [x - R * .05, t + h * .1], [x - R * .13, t + h * .17], [x - R * .13, t + h * .06]); poly([255, 226, 130], [x - R * .15, t], [x - R * .06, t + h * .025], [x + R * .08, t + h * .02], [x + R * .15, t], [x + R * .07, t + h * .045], [x, t + h * .13], [x - R * .06, t + h * .05]); } else poly(gr, [x - R * .12, t + h * .012], [x + R * .12, t + h * .012], [x, t + h * .05]); });
        ridge(L[1], .84, .2, 3, 1); ridge(L[2], .92, .16, 7, 1); floor(.9);
        each(.16, 11, (x, i, r, q) => { const H = (.08 + r * .13) * h, W = H * .5; poly(gr, [x - W, h], [x - W * .5, h * .94 - H * .6], [x + W * .1, h * .94 - H], [x + W * .5, h * .94 - H * .4], [x + W, h]); if (on && q > .35) { g.strokeStyle = css(C.pop); g.lineWidth = Math.max(1, 3 * k); g.beginPath(); g.moveTo(x, h * .95 - H * .7); g.lineTo(x - W * .2, h * .95 - H * .4); g.lineTo(x + W * .15, h * .95 - H * .2); g.lineTo(x, h); g.stroke(); } });
        rect(on ? C.pop : bl(gr, C.pop, .16), 0, h * .975, w, h * .03); if (on) each(.2, 31, (x, i, r) => rect([255, 226, 130], x, h * .982, h * .09 * (r + .3), h * .012));
      },
      forest() {
        if (on) for (let i = 0; i < w / h; i++) { const x = (i + rnd(i)) * h; poly(css(s3, .16), [x, 0], [x + h * .16, 0], [x - h * .35, h], [x - h * .75, h]); } else stars(9, C.graph);
        ridge(L[0], .74, .16, 2);
        const trunk = (x, H, c, c2) => { rect(c, x - H * .035, h * .97 - H * .6, H * .07, H * .62); [[0, -.78, .2], [-.15, -.62, .16], [.15, -.6, .17], [0, -.55, .17]].forEach(([a, b, r]) => circ(c2, x + a * H, h * .97 + b * H, r * H)); };
        each(.34, 14, (x, i, r) => trunk(x, (.32 + r * .16) * h, L[1], L[1])); ridge(L[2], .93, .08, 6);
        each(.42, 25, (x, i, r) => trunk(x, (.24 + r * .12) * h, gr, bl(gr, s2, on ? .22 : .1))); floor(.94);
        each(.06, 33, (x, i, r) => poly(gr, [x - h * .008, h * .95], [x + h * .01 * (r - .5), h * (.93 - r * .03)], [x + h * .008, h * .95]));
        each(.5, 47, (x, i, r) => { const s = (.03 + r * .02) * h, b = h * .955; rect(on ? [246, 236, 214] : bl(gr, s3, .8), x - s * .22, b - s, s * .44, s); fill(on ? C.pop : bl(gr, C.pop, .35)); g.beginPath(); g.ellipse(x, b - s * .9, s, s * .75, 0, Math.PI, 0); g.fill(); if (on) { circ('#fff6e4', x - s * .35, b - s * 1.2, s * .14); circ('#fff6e4', x + s * .3, b - s * 1.25, s * .12); } });
      },
      islands() {
        stars(on ? 14 : 30, on ? [255, 255, 255] : C.graph); if (on) { glow(C.pop, w * .3, h * .2, h * 1.1, .5); glow(s3, w * .75, h * .35, h, .4); }
        each(2.6, 8, (x, i, r) => { const R = (.1 + r * .05) * h, y = h * (.2 + r * .1); circ(L[on ? 0 : 1], x, y, R); g.save(); g.beginPath(); g.arc(x, y, R, 0, 7); g.clip(); circ(css(s1, .35), x + R * .5, y + R * .3, R * 1.1); g.restore(); g.strokeStyle = css(on ? [255, 255, 255] : C.graph, on ? .7 : .25); g.lineWidth = 3 * k; g.beginPath(); g.ellipse(x, y, R * 1.8, R * .4, -.35, -.35, Math.PI + .35); g.stroke(); });
        const crystal = (x, b, H, c) => { const W = H * .2; poly(c, [x, b - H], [x + W, b - H * .7], [x + W * .7, b], [x - W * .7, b], [x - W, b - H * .7]); poly(css([255, 255, 255], on ? .4 : .08), [x, b - H], [x, b], [x - W * .7, b], [x - W, b - H * .7]); };
        const isle = (x, y, R, c) => { poly(c, [x - R, y], [x + R, y], [x + R * .55, y + R * .35], [x + R * .2, y + R * .5], [x, y + R * .85], [x - R * .3, y + R * .45], [x - R * .65, y + R * .3]); };
        each(1, 17, (x, i, r) => { const y = h * (.68 + r * .1), R = h * (.16 + r * .1); isle(x, y, R, L[1]); crystal(x + R * .3, y, R * .6, bl(L[1], C.pop, on ? .6 : .2)); });
        each(.7, 29, (x, i, r, q) => { const y = h * (.88 + r * .05), R = h * (.2 + q * .12); isle(x, y, R, gr); const cc = bl(gr, [C.pop, C['done-3'], C.pop][i % 3], on ? .85 : .25); if (on) glow(C.pop, x, y - R * .3, R, .5); crystal(x - R * .3, y, R * .5, cc); crystal(x - R * .05, y, R * .8, cc); crystal(x + R * .22, y, R * .42, cc); });
      },
      hall() {
        const wall = on ? bl(s1, s2, .35) : bl(s1, s3, .45), gold = on ? C.pop : bl(gr, C.pop, .28); rect(wall, 0, 0, w, h);
        const gap = h * .52, n = Math.ceil(w / gap) + 1;
        for (let i = 0; i < n; i++) { const x = i * gap + gap * .5, W = gap * .27, t = h * .3, b = h * .8;
          const q = g.createLinearGradient(0, t, 0, b); q.addColorStop(0, css(on ? s2 : s2)); q.addColorStop(1, css(on ? s3 : s3)); if (on) glow(s3, x, h * .5, gap * .8, .5);
          g.fillStyle = q; g.beginPath(); g.moveTo(x - W, b); g.lineTo(x - W, t); g.quadraticCurveTo(x - W, t - W * .9, x, t - W * 1.4); g.quadraticCurveTo(x + W, t - W * .9, x + W, t); g.lineTo(x + W, b); g.closePath(); g.fill(); g.strokeStyle = css(gold); g.lineWidth = Math.max(.7, 3 * k); g.stroke(); g.lineWidth = Math.max(.5, 1.5 * k); g.beginPath(); g.moveTo(x, t - W * 1.4); g.lineTo(x, b); g.moveTo(x - W, h * .5); g.lineTo(x + W, h * .5); g.stroke();
          const p = i * gap; rect(L[2], p - h * .035, 0, h * .07, h * .9); rect(css([255, 255, 255], on ? .12 : .04), p - h * .035, 0, h * .018, h * .9); rect(gold, p - h * .05, h * .84, h * .1, h * .02); rect(gold, p - h * .05, h * .2, h * .1, h * .015);
          g.fillStyle = css(on ? gr : bl(gr, s3, .5)); g.beginPath(); g.moveTo(p, 0); g.lineTo(p + gap, 0); g.lineTo(p + gap, h * .06); g.quadraticCurveTo(p + gap * .5, h * .24, p, h * .06); g.fill(); g.strokeStyle = css(gold); g.lineWidth = Math.max(.7, 3 * k); g.beginPath(); g.moveTo(p, h * .06); g.quadraticCurveTo(p + gap * .5, h * .24, p + gap, h * .06); g.stroke(); }
        rect(gr, 0, h * .88, w, h); rect(on ? s1 : bl(gr, s1, .5), 0, h * .92, w, h * .08); rect(gold, 0, h * .915, w, h * .01);
        for (let i = 0; i < n; i++) { const x = i * gap + gap * .5; rect(gold, x - h * .006, h * .78, h * .012, h * .14); rect(gold, x - h * .035, h * .8, h * .07, h * .01); [-1, 0, 1].forEach(j => { const a = x + j * h * .03, y = h * (j ? .775 : .75); rect([240, 226, 205].map(v => on ? v : v * .3), a - h * .006, y, h * .012, h * .03); if (on) { glow([255, 220, 130], a, y - h * .01, h * .07, .6); circ('#fff3c4', a, y - h * .012, h * .009); } }); }
      },
      stones() {
        if (on) for (let i = 0; i < w / h * 1.6; i++) { const x = (i * .6 + rnd(i) * .4) * h; poly(css(s3, .13), [x, 0], [x + h * .1, 0], [x + h * .4, h], [x + h * .05, h]); } else stars(10, C.graph);
        ridge(L[0], .8, .2, 5, 1);
        const stone = (x, b, H, c, i) => { const W = H * .24, t = i % 2 ? .1 : -.1; poly(c, [x - W, b], [x - W * .85, b - H * (.94 - t)], [x - W * .3, b - H], [x + W * .8, b - H * (.94 + t)], [x + W, b]); const col = i % 4 == 3 ? pop : C.plan; if (on) glow(col, x, b - H * .55, H * .6, .4); g.strokeStyle = on ? '#eafffd' : css(col, .3); g.lineWidth = Math.max(.7, H * .035); const m = b - H * .58, a = H * .1; g.beginPath(); [() => { g.moveTo(x, m - a * 1.6); g.lineTo(x, m + a * 1.6); g.moveTo(x, m - a); g.lineTo(x + a, m); g.lineTo(x, m + a * .6); }, () => { g.moveTo(x - a, m + a * 1.5); g.lineTo(x, m - a * 1.5); g.lineTo(x + a, m + a * 1.5); g.moveTo(x - a, m); g.lineTo(x + a, m); }, () => { g.moveTo(x, m - a * 1.5); g.lineTo(x + a, m); g.lineTo(x, m + a * 1.5); g.lineTo(x - a, m); g.closePath(); }, () => { g.moveTo(x - a, m - a * 1.5); g.lineTo(x + a, m + a * 1.5); g.moveTo(x + a, m - a * 1.5); g.lineTo(x - a, m + a * 1.5); }][i % 4](); g.stroke(); };
        each(.55, 13, (x, i, r) => stone(x, h * .92, (.2 + r * .16) * h, L[1], i + 1)); ridge(L[2], .95, .06, 2); each(.62, 27, (x, i, r) => stone(x, h * .98, (.2 + r * .13) * h, gr, i)); floor(.955);
      },
      grid() {
        const c = C.plan, a = on ? .75 : .2, hy = h * .74; g.lineWidth = Math.max(.6, 1.5 * k);
        each(.13, 6, (x, i, r) => { const H = (.05 + r * r * .3) * h, W = h * .09; x = Math.round(x); rect(css(on ? c : gr, on ? .3 : 1), x, hy - H, W, H); g.strokeStyle = css(c, a * .8); g.strokeRect(x, hy - H, W, H); if (on) for (let y = hy - H + h * .02; y < hy - h * .02; y += h * .035) for (let j = 0; j < 2; j++) if (rnd(x + y + j) > .4) rect(css(c, .8), x + W * (.2 + j * .38), y, W * .2, h * .013); });
        rect(gr, 0, hy, w, h); g.strokeStyle = css(c, a); g.beginPath(); for (let i = 0; i < 7; i++) { const y = hy + (h - hy) * Math.pow(i / 6, 1.8); g.moveTo(0, y); g.lineTo(w, y); } for (let i = -Math.ceil(w / h * 9); i < w / h * 9; i++) { g.moveTo(w / 2 + i * h * .11, hy); g.lineTo(w / 2 + i * h * .3, h); } g.stroke();
        for (let y = 0; y < h; y += 3) rect('rgba(0,0,0,.16)', 0, y, w, 1);
      },
      peaks() {
        if (on) clouds([255, 255, 255], .4); const snow = on ? [255, 255, 255] : [255, 255, 255], rock = [bl(s2, gr, on ? .25 : .35), bl(s2, gr, on ? .55 : .7)];
        const mount = (x, b, H, c, i) => { const W = H * .8; poly(c, [x - W, b], [x, b - H], [x + W, b]); poly(css(s1, on ? .28 : .35), [x, b - H], [x + W, b], [x + W * .12, b], [x + W * .16, b - H * .5]); poly(snow, [x, b - H], [x + W * .36, b - H * .55], [x + W * .2, b - H * .6], [x + W * .08, b - H * .48], [x - W * .08, b - H * .62], [x - W * .2, b - H * .5], [x - W * .36, b - H * .55]); };
        each(.75, 4, (x, i, r) => mount(x, h * .86, (.36 + r * .2) * h, rock[0], i)); each(.6, 15, (x, i, r) => mount(x, h * .92, (.22 + r * .14) * h, rock[1], i));
        ridge(on ? [240, 250, 254] : [250, 253, 255], .92, .07, 3); each(.2, 21, (x, i, r) => pine(gr, x, h * .97, (.11 + r * .13) * h, snow)); ridge(on ? [255, 255, 255] : bl(gr, [255, 255, 255], .65), .985, .035, 9);
      },
      blossom() {
        if (on) clouds([255, 255, 255], .5); ridge(L[0], .74, .2, 2); ridge(L[1], .84, .14, 6); ridge(L[2], .93, .08, 9); floor(.95);
        const wood = on ? [112, 52, 66] : bl(gr, [116, 80, 91], .3), pk = [[244, 166, 191], [255, 206, 220], [232, 121, 166]];
        each(.62, 16, (x, i, r) => { const H = (.26 + r * .12) * h, b = h * .97, s = i % 2 ? 1 : -1; g.strokeStyle = css(wood); g.lineCap = 'round'; const br = (w, ...p) => { g.lineWidth = H * w; g.beginPath(); g.moveTo(x + p[0] * H * s, b - p[1] * H); g.quadraticCurveTo(x + p[2] * H * s, b - p[3] * H, x + p[4] * H * s, b - p[5] * H); g.stroke(); }; br(.08, 0, 0, .06, .3, -.02, .55); br(.05, 0, .4, .12, .6, .3, .72); br(.045, 0, .5, -.12, .7, -.26, .78); br(.035, -.01, .55, .04, .75, .06, .92);
          const tips = [[.3, .74, .17], [-.26, .8, .17], [.05, .93, .2], [.14, .7, .15], [-.1, .7, .15], [.4, .63, .1], [-.38, .7, .1]]; if (on) { tips.forEach(([a, c, R]) => circ(pk[2], x + a * H * s, b - c * H + H * .04, R * H)); tips.forEach(([a, c, R]) => circ(pk[0], x + a * H * s, b - c * H, R * H * .95)); tips.forEach(([a, c, R]) => circ(pk[1], x + (a - .04) * H * s, b - c * H - R * H * .3, R * H * .5)); } else tips.forEach(([a, c, R], j) => circ(css(pk[2], .5), x + a * H * s, b - c * H, H * .02)); });
        if (on) each(.05, 61, (x, i, r) => rect(pk[i % 3], x, h * (.955 + r * .035), h * .012, h * .007));
      },
      karst() {
        if (on) { glow(C.pop, w * .25, 0, h * 1.3, .5); glow(s3, w * .6, h * .5, h, .35); } else stars(16, C.graph);
        const mist = (y, a) => { const q = g.createLinearGradient(0, h * (y - .09), 0, h * (y + .05)); q.addColorStop(0, css(s3, 0)); q.addColorStop(.6, css(on ? s3 : s2, a)); q.addColorStop(1, css(s3, 0)); g.fillStyle = q; g.fillRect(0, h * (y - .09), w, h * .14); };
        const spire = (x, b, H, c) => { const W = H * .3; fill(c); g.beginPath(); g.moveTo(x - W, b); g.bezierCurveTo(x - W * .7, b - H * .3, x - W * .75, b - H * .85, x - W * .2, b - H * .97); g.bezierCurveTo(x + W * .1, b - H * 1.04, x + W * .35, b - H * .9, x + W * .45, b - H * .7); g.bezierCurveTo(x + W * .75, b - H * .55, x + W * .6, b - H * .2, x + W, b); g.fill(); };
        each(.42, 7, (x, i, r) => spire(x, h * .9, (.36 + r * .26) * h, L[0])); mist(.74, .7); each(.5, 19, (x, i, r) => spire(x, h * .95, (.24 + r * .22) * h, L[1])); mist(.85, .6);
        each(1.7, 37, (x, i, r) => self.goal(g, 'karst', x, h * .93, h * .15, on, on ? L[2] : bl(L[2], gr, .4), .5)); ridge(L[2], .96, .07, 4); floor(.95);
        each(.4, 43, (x, i, r) => { const s = (.045 + r * .025) * h, b = h * .965, c = on ? C.pop : bl(gr, C.pop, .25); if (on) glow(C.pop, x, b - s, s * 3, .55); [-1, -.5, .5, 1].forEach(a => { fill(c); g.beginPath(); g.moveTo(x, b); g.quadraticCurveTo(x + a * s * 1.7, b - s * .2, x + a * s * 1.2, b - s * (1.25 - Math.abs(a) * .5)); g.quadraticCurveTo(x + a * s * .2, b - s * .5, x, b); g.fill(); }); self.shape(g, 'flame', x, b - s * .9, s * .55, on ? css(C.sun) : css(bl(gr, C.pop, .4))); });
      }
    })[this.kind]();
  }

  /* Goal landmark, dark until reached */
  goal(g, kind, x, b, u, on, body, dim = 1) {
    const C = this.C, css = HorizonBar.css, c = css(body), lit = on ? css(C.sun) : css(C.plan, .75 * dim), P = (f, ...p) => { g.fillStyle = f; g.beginPath(); p.forEach(([a, y], i) => i ? g.lineTo(x + a * u, b - y * u) : g.moveTo(x + a * u, b - y * u)); g.fill(); }, O = (f, a, y, r) => { g.fillStyle = f; g.beginPath(); g.arc(x + a * u, b - y * u, r * u, 0, 7); g.fill(); };
    ({
      hills() { P(c, [-.2, 0], [-.14, .9], [-.22, 1], [-.22, 1.2], [.22, 1.2], [.22, 1], [.14, .9], [.2, 0]); O(lit, 0, .7, .07); },
      forge() { P(c, [-.4, 0], [-.34, .55], [-.14, .62], [-.12, 1.25], [.12, 1.25], [.14, .62], [.34, .55], [.4, 0]); O(lit, 0, .24, .15); P(lit, [-.15, 0], [-.15, .24], [.15, .24], [.15, 0]); },
      forest() { P(c, [-.16, 0], [-.07, .6], [.07, .6], [.16, 0]); [[0, 1.05, .3], [-.27, .8, .25], [.27, .8, .25], [0, .72, .26]].forEach(a => O(c, ...a)); [[-.2, .85], [.18, .95], [.02, 1.15], [.3, .72], [-.02, .75]].forEach(a => O(lit, ...a, .04)); },
      islands() { P(c, [0, 1.35], [.2, .95], [.14, 0], [-.14, 0], [-.2, .95]); P(c, [.28, .75], [.38, .55], [.34, 0], [.18, 0], [.18, .55]); P(lit, [0, 1.1], [.08, .9], [0, .55], [-.08, .9]); },
      hall() { P(c, [-.32, 0], [-.32, .42], [-.22, .42], [-.22, 1.05], [.22, 1.05], [.22, .42], [.32, .42], [.32, 0]); P(lit, [-.2, 1.1], [-.26, 1.4], [-.1, 1.25], [0, 1.46], [.1, 1.25], [.26, 1.4], [.2, 1.1]); },
      stones() { P(c, [-.42, 0], [-.4, 1.1], [.4, 1.1], [.42, 0], [.24, 0], [.24, .85], [-.24, .85], [-.24, 0]); P(c, [-.52, 1.08], [-.5, 1.26], [.5, 1.26], [.52, 1.08]); P(on ? css(C.sun, .85) : css(C.plan, .3), [-.24, 0], [-.24, .85], [.24, .85], [.24, 0]); },
      grid() { P(css(C.plan), [-.03, 0], [-.03, 1.25], [.03, 1.25], [.03, 0]); P(on ? css(C.plan) : css(C.plan, .4), [.03, 1.25], [.42, 1.25], [.42, .85], [.03, .85]); },
      peaks() { P(c, [-.34, 0], [-.34, .5], [.34, .5], [.34, 0]); P(on ? '#fff' : css(HorizonBar.blend(body, [255, 255, 255], .7)), [-.46, .45], [0, .95], [.46, .45]); P(c, [.14, .7], [.14, 1], [.26, 1], [.26, .6]); P(on ? '#ffd97a' : lit, [-.1, .12], [-.1, .36], [.1, .36], [.1, .12]); },
      blossom() { const r = on ? '#c4273f' : c; P(r, [-.34, 0], [-.29, 1], [-.19, 1], [-.23, 0]); P(r, [.34, 0], [.29, 1], [.19, 1], [.23, 0]); P(r, [-.42, .8], [-.42, .7], [.42, .7], [.42, .8]); P(r, [-.56, 1.16], [-.48, .98], [.48, .98], [.56, 1.16], [0, 1.08]); },
      karst() { for (let i = 0; i < 3; i++) { const y = i * .38, W = .34 - i * .07; P(c, [-W * .7, y], [-W * .7, y + .26], [W * .7, y + .26], [W * .7, y]); P(c, [-W * 1.4, y + .3], [-W * .8, y + .27], [W * .8, y + .27], [W * 1.4, y + .3], [W * .5, y + .42], [-W * .5, y + .42]); O(lit, -W * 1.4, y + .3, .028); O(lit, W * 1.4, y + .3, .028); if (dim === 1) P(lit, [-.05, y + .04], [-.05, y + .18], [.05, y + .18], [.05, y + .04]); } P(lit, [-.03, 1.18], [0, 1.45], [.03, 1.18]); }
    })[kind]();
  }

  /* Marker shapes */
  shape(g, type, x, y, r, fill, stroke, lw) {
    g.beginPath();
    if (type === 'square') g.rect(x - r * .8, y - r, r * 1.6, r * 2);
    else if (type === 'diamond') { g.moveTo(x, y - r * 1.4); g.lineTo(x + r, y); g.lineTo(x, y + r * 1.4); g.lineTo(x - r, y); }
    else if (type === 'star') for (let i = 0; i < 8; i++) { const a = i * Math.PI / 4 - Math.PI / 2, R = i % 2 ? r * .55 : r * 1.55; g.lineTo(x + Math.cos(a) * R, y + Math.sin(a) * R); }
    else if (type === 'flower') for (let i = 0; i < 5; i++) { const a = i * Math.PI * .4 - Math.PI / 2, q = a + Math.PI / 5; if (!i) g.moveTo(x + Math.cos(a - Math.PI / 5) * r * .5, y + Math.sin(a - Math.PI / 5) * r * .5); g.bezierCurveTo(x + Math.cos(a - .55) * r * 1.7, y + Math.sin(a - .55) * r * 1.7, x + Math.cos(a + .55) * r * 1.7, y + Math.sin(a + .55) * r * 1.7, x + Math.cos(q) * r * .5, y + Math.sin(q) * r * .5); }
    else if (type === 'flame') { g.moveTo(x, y - r * 1.9); g.bezierCurveTo(x + r * .25, y - r * 1.1, x + r * 1.15, y - r * .5, x + r, y + r * .3); g.bezierCurveTo(x + r * .8, y + r * 1.25, x - r * .8, y + r * 1.25, x - r, y + r * .3); g.bezierCurveTo(x - r * 1.05, y - r * .3, x - r * .35, y - r * .7, x, y - r * 1.9); }
    else g.arc(x, y, r, 0, 7);
    g.closePath(); g.fillStyle = fill; g.fill(); if (stroke) { g.strokeStyle = stroke; g.lineWidth = lw; g.stroke(); }
  }

  /* ---------- Data ---------- */
  sync(s) {
    // Polling a job updates the marker without replaying the save animation.
    // The tracker sends a new revision only for a new observation.
    const prev = this.s;
    if (!prev || prev.revision !== s.revision) {
      this.t0 = performance.now() / 1000;
      this.old = [];
      if (prev && prev.goal === s.goal && !s.planning) {
        const old = prev.plan.map(id => this.m.get(id));
        const changed = old.findIndex((node, i) => node.label !== s.nodes.find(n => n.id === s.plan[i])?.label);
        // Even a single replacement move needs a distinct fading path.
        if (changed >= 0) this.old = old.map((node, i) => i < changed ? node : { ...node, y: 1 - node.y });
      }
    }
    this.s = s;
    this.m = new Map(s.nodes.map(n => [n.id, n]));
    const cur = this.m.get(s.trail.at(-1));
    if (!prev || prev.goal !== s.goal) {
      this.pos = cur.x;
      this.p = s.progress;
      this.y = cur.y;
    }
  }
  X(i) {
    // All frames have a confirmed anchor at depth 1. Leave that anchor
    // fixed while the predicted marker travels along the next segment.
    const left = this.h * .12 + 4, right = this.w - this.h * .16 - 6;
    const anchor = left + (right - left) * this.p;
    if (i <= 1) return left + i * (anchor - left);
    const rem = this.s.goalX - 1, horizon = this.s.horizon;
    const width = (right - anchor) * (rem <= horizon ? 1 : Math.pow(horizon / rem, .45));
    if (rem <= horizon) return anchor + (i - 1) / Math.max(rem, 1) * width;
    if (i <= 1 + horizon) return anchor + (i - 1) / horizon * width;
    return anchor + width + (i - 1 - horizon) / (rem - horizon) * (right - anchor - width);
  }
  Y(y) { return this.h * (this.h < 40 ? .5 : .13 + y * .55); }
  heightAt(a, b, u) {
    if (this.kind === 'grid') return a.y + (b.y - a.y) * Math.max(0, Math.min(1, (u - .4) * 5));
    const base = a.y + (b.y - a.y) * u * u * (3 - 2 * u);
    // Let long stretches undulate like the hills without adding extra moves.
    const span = (this.X(b.x) - this.X(a.x)) / this.h;
    const amplitude = Math.min(.25, Math.max(0, (span - .8) * .11));
    return base + amplitude * Math.sin(u * Math.PI) * Math.sin(u * Math.PI * 3);
  }
  at(a, b, u) {
    return [this.X(a.x + (b.x - a.x) * u), this.Y(this.heightAt(a, b, u))];
  }
  path(ns, from, to) {
    const g = this.g; let on = false; g.beginPath();
    for (let i = 0; i < ns.length - 1; i++) {
      const a = ns[i], b = ns[i + 1]; if (!a || !b || b.x < from || a.x > to) continue;
      const start = Math.max(a.x, from), end = Math.min(b.x, to);
      if (end < start) continue;
      const samples = Math.min(96, Math.max(8, Math.ceil((this.X(end) - this.X(start)) / 9)));
      for (let j = 0; j <= samples; j++) {
        const x = start + (end - start) * j / samples;
        const point = this.at(a, b, (x - a.x) / (b.x - a.x));
        if (on) g.lineTo(...point);
        else g.moveTo(...point);
        on = true;
      }
    }
    g.stroke();
  }

  /* ---------- Frame ---------- */
  draw(now) {
    // Some WebViews report a new scale before delivering a resize event.
    if (this.ratio !== (window.devicePixelRatio || 1)) this.refresh();
    const dt = Math.min(.2, Math.max(0, now - this.t)); this.t = now; const s = this.s; if (!s || !this.mix) return;
    const g = this.g, { w, h, C } = this, css = HorizonBar.css, [headType, motion] = HorizonBar.KIT[this.kind], k = Math.max(.3, Math.min(1.1, h / 360)), big = h >= 200, thin = h < 40, ease = x => { x = Math.max(0, Math.min(1, x)); return x * x * (3 - 2 * x); };
    const T = this.still ? 99 : Math.max(0, now - this.t0), known = s.trail.concat(s.plan.slice(1)).map(i => this.m.get(i)), cur = this.m.get(s.trail[s.trail.length - 1]), done = cur.x >= s.goalX;
    const nxt = this.m.get(s.plan[1]);
    const glide = nxt && s.interval && !this.still ? Math.min(.85, Math.max(0, T - 2) / s.interval) : 0;
    const tp = cur.x + (nxt ? (nxt.x - cur.x) * glide : 0), tq = s.progress, f = this.still ? 1 : 1 - Math.exp(-dt * 5);
    this.pos += (tp - this.pos) * f; this.p += (tq - this.p) * f;
    const ty = nxt ? this.heightAt(cur, nxt, this.pos - cur.x) : cur.y;
    this.y += (ty - this.y) * (this.still ? 1 : 1 - Math.exp(-dt * 12));
    // Only the marker and the dashed line can move ahead of the latest save.
    const mx = this.X(this.pos), my = this.Y(this.y), edge = Math.min(s.goalX, this.pos + s.horizon), ex = this.X(edge);

    if (this.still) now = 0;
    // The full-resolution background only changes when the boundary moves.
    const boundary = done && this.p >= .985 ? null : Math.round(this.X(cur.x) * this.scaleX);
    if (boundary !== this.mixBoundary) {
      const m = this.mix.getContext('2d');
      m.globalCompositeOperation = 'copy';
      m.drawImage(this.day, 0, 0);
      if (boundary !== null) {
        const fade = h * this.scaleX;
        const mask = m.createLinearGradient(boundary - fade * .06, 0, boundary + fade * .22, 0);
        mask.addColorStop(0, '#000');
        mask.addColorStop(1, '#0000');
        m.globalCompositeOperation = 'destination-in';
        m.fillStyle = mask;
        m.fillRect(0, 0, this.mix.width, this.mix.height);
        m.globalCompositeOperation = 'destination-over';
        m.drawImage(this.night, 0, 0);
      }
      this.mixBoundary = boundary;
    }
    // Resizing clears a canvas. Keep the last frame visible until the
    // replacement is ready, including during a continuous window resize.
    if (this.c.width !== this.mix.width) this.c.width = this.mix.width;
    if (this.c.height !== this.mix.height) this.c.height = this.mix.height;
    g.resetTransform();
    g.drawImage(this.mix, 0, 0);
    g.scale(this.scaleX, this.scaleY);
    g.lineCap = g.lineJoin = 'round';

    // particles, using the same motions as the topbar scene
    if (!thin && motion !== 'none') for (let i = 0; i < Math.min(70, w / h * (big ? 16 : 7)); i++) {
      const r = n => { const v = Math.sin((i + 1) * n) * 43758.5; return v - Math.floor(v); }, t = this.still ? 0 : now * (.03 + r(3.7) * .04); let x = r(12.9), y = r(78.2), a = .8;
      if (motion === 'rise') { y = 1 - (y + t * 1.6) % 1; a = Math.min(1, y * 2); x += Math.sin(now * .8 + i) * .004; }
      else if (motion === 'fall') y = (y + t * 1.5) % 1;
      else if (motion === 'petal') { y = (y + t * 1.2) % 1; x = (x + t * .5 + Math.sin(now + i) * .006 + 1) % 1; }
      else if (motion === 'drift') { x = (x + t * .3 + Math.sin(now * .5 + i) * .02 + 1) % 1; y = (1 + y + Math.sin(now * .4 + i * 2) * .05) % 1; }
      if (motion === 'drift' || motion === 'twinkle') a = this.still ? .6 : .5 + .5 * Math.sin(now * (1 + r(5.1)) + i * 3);
      x *= w; y *= h; const q = Math.max(1, Math.round((r(9.3) > .7 ? 4 : 2.5) * k)); g.globalAlpha = a * (x < mx ? .95 : .55);
      g.fillStyle = css(motion === 'fall' ? (x < mx ? [255, 255, 255] : C.pop) : motion === 'drift' ? [232, 240, 138] : i % 3 ? C.pop : C.sun); g.fillRect(Math.round(x), Math.round(y), motion === 'petal' ? q * 2 : q, q);
    }
    g.globalAlpha = 1;

    // light reaching to the horizon
    if (!done) { const q = g.createLinearGradient(mx, 0, ex, 0); q.addColorStop(0, css(C.plan, .38)); q.addColorStop(.75, css(C.plan, .13)); q.addColorStop(1, css(C.plan, 0)); g.fillStyle = q;
      g.beginPath(); g.moveTo(mx, my); g.quadraticCurveTo((mx + ex) / 2, this.Y(-.05), ex, this.Y(-.2)); g.lineTo(ex, thin ? h : this.Y(1.2)); g.quadraticCurveTo((mx + ex) / 2, this.Y(1.05), mx, my); g.fill(); }
    const wave = this.pos + ease((T - .3) / .8) * s.horizon, lit = x => x <= edge + .01 ? Math.max(.45, 1 - (x - this.pos) / s.horizon * .5) : .17;
    if (!thin) {
      g.lineWidth = Math.max(.7, 1.5 * k); g.strokeStyle = css(C.graph);
      for (const [i, j] of s.edges) { const a = this.m.get(i), b = this.m.get(j); if (b.x <= this.pos) continue; g.globalAlpha = lit(b.x) * .6; this.path([a, b], Math.max(a.x, this.pos), b.x); }
      for (const n of s.nodes) { const past = n.x < this.pos, hit = T < 1.3 ? Math.max(0, 1 - Math.abs(n.x - wave) * 1.6) : 0; if (past && !big) continue;
        g.globalAlpha = past ? .22 : Math.min(1, lit(n.x) + hit); g.fillStyle = css(past ? C.trail : hit > .1 ? C.plan : C.graph); const r = (3.4 + hit * 6) * k, x = this.X(n.x), y = this.Y(n.y); if (this.kind === 'grid') g.fillRect(x - r, y - r, r * 2, r * 2); else { g.beginPath(); g.arc(x, y, r, 0, 7); g.fill(); } }
    }
    // old plan fades while candidates race
    if (this.old.length && T < 1.5 && !thin) { g.globalAlpha = (1 - T / 1.5) * .8; g.strokeStyle = css(C.old); g.lineWidth = 3 * k; g.setLineDash([5 * k, 7 * k]); this.path(this.old, this.pos, s.goalX); g.setLineDash([]); }
    if (s.edges.length && T > .7 && T < 1.7 && !done && !thin) {
      const out = new Map(); for (const [a, b] of s.edges) { if (!out.has(a)) out.set(a, []); out.get(a).push(b); }
      for (let r = 0; r < (big ? 16 : 7); r++) { let id = cur.id, ns = [cur], q = r * 7 + 1; while (out.get(id) && this.m.get(id).x < edge) { const o = out.get(id); q = (q * 31 + 17) % 997; id = o[q % o.length]; ns.push(this.m.get(id)); }
        const head = this.pos + ease((T - .7 - r * .012) / .75) * s.horizon; g.globalAlpha = .75 * (1 - Math.max(0, T - 1.3) / .4); g.strokeStyle = css(r % 3 ? C.graph : C.plan); g.lineWidth = 2 * k; this.path(ns, Math.max(this.pos, head - 1.1), Math.min(edge, head)); }
    }
    // chosen plan, with a casing so it reads over any scenery
    const pl = s.plan.map(i => this.m.get(i)), shown = this.pos + ease((T - 1.25) / .75) * s.horizon;
    if (T > 1.25 && nxt && !done) {
      const line = (lw, ns, to) => { if (!thin) { g.globalAlpha = .65; g.strokeStyle = css(C['ahead-1']); g.lineWidth = lw + 4 * k; this.path(ns, this.pos, to); } g.globalAlpha = 1; g.strokeStyle = css(C.plan); g.lineWidth = lw; this.path(ns, this.pos, to); };
      line(Math.max(1.6, 3.6 * k), pl, Math.min(edge, shown));
      if (nxt) { line(Math.max(3, 8 * k), pl.slice(0, 2), Math.min(nxt.x, shown));
        if (shown >= nxt.x) { const x = this.X(nxt.x), y = this.Y(nxt.y), b = this.still ? 0 : Math.sin(now * 3) * 1.5 * k;
          if (!thin) this.shape(g, headType === 'square' ? 'square' : 'orb', x, y, 9 * k + b, css(C['ahead-1']), css(C.plan), 3 * k);
          if (big && w >= 280) {
            g.font = '700 15px ' + this.font;
            const max = Math.min(380, w - 42);
            const title = nxt.label.split(' · ')[0];
            let label = title.slice(0, 90);
            while (label.length && g.measureText(label + '…').width > max) label = label.slice(0, -1);
            if (label !== title) label += '…';
            const tw = g.measureText(label).width;
            const tx = Math.max(14, Math.min(w - tw - 14, x - tw / 2));
            const yy = y >= 54 && (x > w - 90 || y < my) ? y - 22 : y + 38;
            g.fillStyle = css(C['ahead-1'], .94);
            g.strokeStyle = css(C.plan, .6);
            g.lineWidth = 1;
            g.beginPath();
            g.roundRect(tx - 10, yy - 19, tw + 20, 28, this.radius);
            g.fill(); g.stroke();
            g.fillStyle = css(C.plan);
            g.fillText(label, tx, yy);
          }
        }
      }
    }
    // The job API reports phase progress before it has a route to display.
    // Sweep light through the unexplored scenery without inventing steps.
    if (s.planning && !this.still) {
      g.save();
      for (let i = 0; i < 4; i++) {
        const u = (now * .55 + i * .25) % 1;
        const x = mx + u * (ex - mx);
        const y = my + Math.sin(u * 5 + i * 2) * h * .25 * u;
        const gradient = g.createLinearGradient(mx, 0, x + .1, 0);
        gradient.addColorStop(0, css(C.plan, 0));
        gradient.addColorStop(1, css(C.plan, 1 - u));
        g.strokeStyle = gradient;
        g.lineWidth = 1.5;
        g.beginPath(); g.moveTo(mx, my);
        g.quadraticCurveTo((mx + x) * .5, my + h * .16 * (i - 1.5), x, y);
        g.stroke();
      }
      g.restore();
    }
    // confirmed trail, and dashed prediction since the last save
    { const end = Math.min(cur.x, this.pos), lw = Math.max(3, 7 * k); if (!thin) { g.globalAlpha = .55; g.strokeStyle = css(this.kind === 'grid' ? C['done-ground'] : C['done-3']); g.lineWidth = lw + 5 * k; this.path(known, 0, end); } g.globalAlpha = 1; g.strokeStyle = css(C.trail); g.lineWidth = lw; this.path(known, 0, end);
      if (this.pos > cur.x + .02) { g.lineWidth = Math.max(2, 4 * k); g.setLineDash([2 * k, 9 * k]); this.path(known, cur.x, this.pos); g.setLineDash([]); } }

    const u = h * (thin ? .62 : .27), gx = this.X(s.goalX), gb = h * (thin ? .95 : .93), glow = (c, x, y, R, a) => { const q = g.createRadialGradient(x, y, 0, x, y, R); q.addColorStop(0, css(c, a)); q.addColorStop(.35, css(c, a * .4)); q.addColorStop(1, css(c, 0)); g.fillStyle = q; g.beginPath(); g.arc(x, y, R, 0, 7); g.fill(); };
    if (done) glow(C.sun, gx, gb - u * .6, u * 1.6, .7);
    this.goal(g, this.kind, gx, gb, u, done, done ? C.trail : HorizonBar.blend(C['ahead-ground'], C.graph, .32));

    const ring = (r, a, lw) => { g.globalAlpha = a; g.strokeStyle = css(C.sun); g.lineWidth = lw; g.beginPath(); if (headType === 'square') g.rect(mx - r, my - r, r * 2, r * 2); else if (headType === 'diamond') { g.moveTo(mx, my - r); g.lineTo(mx + r, my); g.lineTo(mx, my + r); g.lineTo(mx - r, my); g.closePath(); } else g.arc(mx, my, r, 0, 7); g.stroke(); g.globalAlpha = 1; };
    if (done && !thin) for (let i = 0; i < 3; i++) { const r = ((this.still ? .4 : now * .3) + i / 3) % 1; ring(r * h * .6, 1 - r, 3 * k); }
    if (T < 1.1) { const r = ease(T / 1.1); ring(r * h * .55, 1 - r, 4 * k); }
    // karst: an alchemist's seal turns around the flame while a new plan is solved
    if (this.kind === 'karst' && !thin && T < 2.4) { const a = Math.min(1, T * 3) * Math.min(1, (2.4 - T) * 2), R = 52 * k; g.save(); g.translate(mx, my); g.rotate(now * .7); g.globalAlpha = a; g.strokeStyle = g.fillStyle = css(C.plan); g.lineWidth = 1.5 * k; g.beginPath(); g.arc(0, 0, R, 0, 7); g.moveTo(R * 1.45, 0); g.arc(0, 0, R * 1.45, 0, 7); g.stroke(); for (let i = 0; i < 8; i++) { g.rotate(Math.PI / 4); for (let j = 0; j < 3; j++) { const y = -R * (1.12 + j * .1); if (i >> j & 1) { g.fillRect(-R * .16, y, R * .13, 3 * k); g.fillRect(R * .03, y, R * .13, 3 * k); } else g.fillRect(-R * .16, y, R * .32, 3 * k); } } g.restore(); }
    const r = thin ? h * .3 : 15 * k + (this.still ? 0 : Math.sin(now * 2) * k); glow(C.sun, mx, my, thin ? h * 1.4 : r * 5.5, .8);
    this.shape(g, headType, mx, my, r, css(C.sun), css(C.plan), Math.max(1, 3 * k));
    if (headType === 'flower') this.shape(g, 'orb', mx, my, r * .3, css(C.plan)); if (headType === 'flame') this.shape(g, 'flame', mx, my + r * .35, r * .4, css(C.plan));
  }
}
