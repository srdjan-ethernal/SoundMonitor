{
  // World is in metres: the monitored square is 3000 x 3000 around (0, 0), y points north.
  const cv = document.getElementById('map'), g = cv.getContext('2d'), $ = id => document.getElementById(id);
  const HALF = 1500, C = 337, FAST = 2;
  const S = [[-1180, 1090], [40, 1240], [1230, 1010], [-1290, -80], [-120, 180], [1120, -60], [-960, -1190], [250, -1020], [1260, -1200]].map(([x, y], i) => ({ x, y, id: 'S' + (i + 1) }));
  const hills = [[-700, 500, 620, 330], [650, 250, 480, 240], [1700, 1500, 800, 300], [-1900, -900, 900, 380], [300, -1500, 700, 210], [-3200, 700, 1000, 420], [-4600, -400, 1300, 460], [2700, -600, 900, 340], [-2600, 1900, 700, 260], [900, 1900, 420, 160]];
  const h = (x, y) => hills.reduce((s, [a, b, r, z]) => s + z * Math.exp(-((x - a) ** 2 + (y - b) ** 2) / (r * r)), 40 * Math.sin(x / 420 + y / 610) + 26 * Math.sin(y / 260 - x / 530));
  let W = 0, H = 0, k = 1, ox = 0, oy = 0, base = null, shot = null, raf = 0;
  const X = x => ox + x * k, Y = y => oy - y * k;
  const css = n => { const e = document.createElement('i'); e.style.color = `var(--${n})`; document.body.append(e); const c = getComputedStyle(e).color; e.remove(); return c; };
  let col = {};

  function layout() {
    const r = Math.min(2, devicePixelRatio || 1), w = cv.clientWidth, hh = cv.clientHeight;
    if (!w || !hh) return;
    cv.width = w * r; cv.height = hh * r; W = w; H = hh; g.setTransform(r, 0, 0, r, 0, 0);
    for (const n of ['land', 'wood', 'ink', 'contour', 'hot', 'sea']) col[n] = css(n);
    const wide = innerWidth > 860, left = wide ? Math.max(.04 * w, 16) + Math.min(430, .38 * w) + 34 : 0;
    k = Math.min(w - left - 28, hh - 60) / (2 * HALF);
    ox = left + (w - left) / 2; oy = hh / 2;
    base = document.createElement('canvas'); base.width = cv.width; base.height = cv.height;
    const b = base.getContext('2d'); b.setTransform(r, 0, 0, r, 0, 0); terrain(b); draw();
  }

  function terrain(b) {
    b.fillStyle = col.land; b.fillRect(0, 0, W, H);
    const st = 7, nx = Math.ceil(W / st) + 1, ny = Math.ceil(H / st) + 1, z = new Float32Array(nx * ny);
    for (let j = 0; j < ny; j++) for (let i = 0; i < nx; i++) z[j * nx + i] = h((i * st - ox) / k, (oy - j * st) / k);
    const cell = (lev, seg, fill) => {
      for (let j = 0; j < ny - 1; j++) for (let i = 0; i < nx - 1; i++) {
        const p = [[i, j], [i + 1, j], [i + 1, j + 1], [i, j + 1]], v = p.map(([a, c]) => z[c * nx + a]), poly = [], cut = [];
        for (let e = 0; e < 4; e++) {
          const f = (e + 1) % 4;
          if (v[e] >= lev) poly.push([p[e][0] * st, p[e][1] * st]);
          if (v[e] >= lev !== v[f] >= lev) { const t = (lev - v[e]) / (v[f] - v[e]), q = [(p[e][0] + (p[f][0] - p[e][0]) * t) * st, (p[e][1] + (p[f][1] - p[e][1]) * t) * st]; poly.push(q); cut.push(q); }
        }
        if (fill && poly.length) { poly.forEach((q, n) => n ? b.lineTo(...q) : b.moveTo(...q)); b.closePath(); }
        if (seg) for (let n = 0; n + 1 < cut.length; n += 2) { b.moveTo(...cut[n]); b.lineTo(...cut[n + 1]); }
      }
    };
    b.fillStyle = b.strokeStyle = col.wood; b.lineWidth = .7; b.beginPath(); cell(70, 0, 1); b.fill(); b.stroke();
    b.strokeStyle = col.contour;
    for (let l = -40; l < 520; l += 20) { const major = l % 100 === 0; b.globalAlpha = major ? .85 : .42; b.lineWidth = major ? 1.5 : .8; b.beginPath(); cell(l, 1, 0); b.stroke(); }
    b.globalAlpha = 1; b.strokeStyle = col.ink; b.lineWidth = 1.5; b.setLineDash([9, 6]);
    b.strokeRect(X(-HALF), Y(HALF), 2 * HALF * k, 2 * HALF * k); b.setLineDash([]);
    label(b, '3 × 3 km', X(-HALF) + 8, Y(-HALF) - 9, 600);
  }
  function label(c, t, x, y, w = 800) {
    c.font = `${w} 14px Overpass, "Segoe UI", sans-serif`; c.lineJoin = 'round'; c.lineWidth = 4; c.strokeStyle = col.land; c.strokeText(t, x, y); c.fillStyle = col.ink; c.fillText(t, x, y);
  }

  function draw() {
    if (!base) return;
    g.drawImage(base, 0, 0, W, H);
    const t = shot ? shot.t : 0;
    if (shot) {
      const heard = shot.hits.filter(q => q.at <= t);
      if (!shot.done) {
        g.strokeStyle = col.hot;
        for (let n = 0; n < 3; n++) { const r = (t - n * .16) * C * k; if (r > 0) { g.globalAlpha = Math.max(0, .9 - n * .3); g.lineWidth = 3 - n; g.beginPath(); g.arc(X(shot.x), Y(shot.y), r, 0, 7); g.stroke(); } }
        g.globalAlpha = 1;
      } else {
        // each ring is the distance the sound had to cover to that sensor; they meet at the source
        g.strokeStyle = col.hot; g.lineWidth = 1.2; g.globalAlpha = .5; g.save(); g.beginPath(); g.rect(X(-HALF), Y(HALF), 2 * HALF * k, 2 * HALF * k); g.clip();
        for (const q of shot.hits) { g.beginPath(); g.arc(X(q.s.x), Y(q.s.y), (q.at - shot.fix.t0) * C * k, 0, 7); g.stroke(); }
        g.restore(); g.globalAlpha = 1;
      }
      const x = X(shot.x), y = Y(shot.y);
      if (shot.done) { g.fillStyle = col.hot; g.beginPath(); g.arc(X(shot.fix.x), Y(shot.fix.y), 13, 0, 7); g.fill(); }
      for (const [w, c] of [[6, col.land], [2.6, col.ink]]) { g.strokeStyle = c; g.lineWidth = w; g.beginPath(); g.moveTo(x - 6, y - 6); g.lineTo(x + 6, y + 6); g.moveTo(x + 6, y - 6); g.lineTo(x - 6, y + 6); g.stroke(); }
      for (const q of heard) mark(q.s, true);
      for (const q of shot.hits) if (q.at > t) mark(q.s, false);
    } else S.forEach(s => mark(s, false));
  }
  function mark(s, on) {
    const x = X(s.x), y = Y(s.y), r = on ? 12 : 10;
    g.beginPath(); g.moveTo(x, y - r); g.lineTo(x + r * .95, y + r * .7); g.lineTo(x - r * .95, y + r * .7); g.closePath();
    g.lineWidth = 5; g.strokeStyle = col.land; g.stroke(); g.fillStyle = on ? col.hot : col.ink; g.fill(); label(g, s.id, x + 15, y + 6);
  }

  const gauss = () => Math.sqrt(-2 * Math.log(1 - Math.random())) * Math.cos(2 * Math.PI * Math.random());
  // Uses only arrival times and sensor positions, never the true place.
  function locate(hits) {
    const err = (x, y) => {
      const o = hits.map(q => q.at - Math.hypot(x - q.s.x, y - q.s.y) / C), t0 = o.reduce((a, b) => a + b) / o.length;
      return { e: o.reduce((a, b) => a + (b - t0) ** 2, 0), x, y, t0 };
    };
    let best = { e: Infinity, x: 0, y: 0 };
    for (let span = 1700, st = 100; st > .5; span = st * 1.5, st /= 4) {
      const { x: cx, y: cy } = best;
      for (let x = cx - span; x <= cx + span; x += st) for (let y = cy - span; y <= cy + span; y += st) { const r = err(x, y); if (r.e < best.e) best = r; }
    }
    return best;
  }

  function fire(x, y, still) {
    cancelAnimationFrame(raf);
    const lim = HALF - 60; x = Math.max(-lim, Math.min(lim, x)); y = Math.max(-lim, Math.min(lim, y));
    // wind and temperature change the speed a little, and sensor positions are only known to a few metres
    const wind = .008 * gauss(), dir = Math.random() * 7;
    const hits = S.map(s => { const d = Math.hypot(s.x - x, s.y - y), a = Math.atan2(s.y - y, s.x - x); return { s, at: (d * (1 + wind * Math.cos(a - dir)) + 3 * gauss()) / C }; }).sort((a, b) => a.at - b.at);
    shot = { x, y, hits, t: 0, done: false, fix: locate(hits) };
    const end = hits.at(-1).at + .25;
    const finish = () => { shot.t = end; shot.done = true; show(); draw(); };
    if (still || matchMedia('(prefers-reduced-motion: reduce)').matches) return finish();
    $('result').textContent = 'Listening…'; $('detail').textContent = 'The sound is travelling to the sensors.'; $('bars').replaceChildren();
    const t0 = performance.now(), me = shot;
    let n = 0;
    const tick = now => {
      if (shot !== me) return;
      me.t = Math.max(0, now - t0) / 1000 * FAST;
      const heard = hits.filter(q => q.at <= me.t).length;
      if (heard !== n) { n = heard; bars(n); }
      if (me.t >= end) return finish();
      draw(); raf = requestAnimationFrame(tick);
    };
    raf = requestAnimationFrame(tick);
  }
  function bars(n) {
    const f = shot.hits[0].at, m = shot.hits.at(-1).at - f || 1;
    $('bars').innerHTML = shot.hits.slice(0, Math.min(n, 6)).map(q => `<div><span>${q.s.id}</span><i style="width:${(q.at - f) / m * 100}%"></i><span>+${(q.at - f).toFixed(2)} s</span></div>`).join('');
  }
  function show() {
    const e = Math.hypot(shot.fix.x - shot.x, shot.fix.y - shot.y);
    bars(9); $('result').textContent = `Found, ${Math.max(1, Math.round(e))} m from the true place`;
    $('detail').textContent = `The cross is the true place. First six of ${S.length} sensors, delay after the first:`;
  }
  const rnd = () => fire((Math.random() - .5) * 2500, (Math.random() - .5) * 2500);
  cv.addEventListener('click', e => { const r = cv.getBoundingClientRect(); fire((e.clientX - r.left - ox) / k, (oy - e.clientY + r.top) / k); });
  cv.addEventListener('keydown', e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); rnd(); } });
  $('again').addEventListener('click', rnd);
  const ro = new ResizeObserver(layout); ro.observe(cv);
  matchMedia('(prefers-color-scheme: dark)').addEventListener('change', layout);
  document.fonts?.ready.then(layout);
  layout(); fire(430, 560, true);
}
