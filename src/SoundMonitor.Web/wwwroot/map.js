const N = 101;

export function create(canvas, net) {
  let heights = null, HALF = 2500, ZONE = 1500, STEP = 50, label = '';
  const ctx = canvas.getContext('2d');
  let state = { sensors: [], teams: [] }, base = null, size = 0, ring = null, drag = null, dead = false;

  const X = x => (x + HALF) / (2 * HALF) * size;
  const Y = y => (HALF - y) / (2 * HALF) * size;
  const world = e => {
    const r = canvas.getBoundingClientRect();
    return { x: (e.clientX - r.left) / r.width * 2 * HALF - HALF, y: HALF - (e.clientY - r.top) / r.height * 2 * HALF };
  };
  const h = (fx, fy) => {
    fx = Math.min(N - 1.001, Math.max(0, fx)); fy = Math.min(N - 1.001, Math.max(0, fy));
    const i = fx | 0, j = fy | 0, u = fx - i, v = fy - j, k = j * N + i;
    return (heights[k] * (1 - u) + heights[k + 1] * u) * (1 - v) + (heights[k + N] * (1 - u) + heights[k + N + 1] * u) * v;
  };

  function relief() {
    const c = document.createElement('canvas'); c.width = c.height = size;
    const g = c.getContext('2d'), img = g.createImageData(size, size);
    const min = Math.min(...heights), max = Math.max(...heights), s = (N - 1) / size;
    for (let py = 0; py < size; py++) for (let px = 0; px < size; px++) {
      const fx = px * s, fy = (size - 1 - py) * s, z = h(fx, fy);
      const dx = (h(fx + .5, fy) - h(fx - .5, fy)) / STEP, dy = (h(fx, fy + .5) - h(fx, fy - .5)) / STEP;
      const light = (1 + .7 * dx - .7 * dy) / Math.sqrt(1 + dx * dx + dy * dy) / 1.41;
      const t = (z - min) / (max - min || 1), l = .62 + .55 * light;
      // contour lines every 50 m, thicker every 200 m
      const slope = Math.hypot(dx, dy) * STEP * s + .01, off = v => { const m = z % v; return Math.min(m, v - m) / slope; };
      const line = off(200) < .9 ? .72 : off(50) < .55 ? .86 : 1, k = (py * size + px) * 4;
      img.data[k] = (168 + 62 * t) * l * line; img.data[k + 1] = (196 + 28 * t) * l * line;
      img.data[k + 2] = (160 + 48 * t) * l * line; img.data[k + 3] = 255;
    }
    g.putImageData(img, 0, 0);
    return c;
  }

  function resize() {
    const s = Math.round(canvas.clientWidth * Math.min(2, devicePixelRatio || 1));
    if (!s || s === size) return;
    size = s; canvas.width = canvas.height = s; base = heights && relief(); paint();
  }

  function text(t, x, y, px, color = '#13221a') {
    ctx.font = `600 ${px}px "Segoe UI", system-ui, sans-serif`; ctx.lineWidth = px / 4; ctx.lineJoin = 'round';
    ctx.strokeStyle = 'rgba(255,255,255,.9)'; ctx.strokeText(t, x, y); ctx.fillStyle = color; ctx.fillText(t, x, y);
  }
  const circle = (x, y, r) => { ctx.beginPath(); ctx.arc(x, y, r, 0, 7); };

  function paint() {
    if (!base) return;
    const u = size / canvas.clientWidth, m = size / (2 * HALF);
    ctx.drawImage(base, 0, 0);
    for (const [x, y, n] of state.cover ?? []) {
      ctx.fillStyle = n >= 4 ? 'rgba(29,122,79,.42)' : n === 3 ? 'rgba(224,161,0,.5)' : 'rgba(179,38,30,.45)';
      ctx.fillRect(X(x - state.coverHalf), Y(y + state.coverHalf), 2 * state.coverHalf * m + .5, 2 * state.coverHalf * m + .5);
    }
    ctx.setLineDash([8 * u, 5 * u]); ctx.strokeStyle = '#13221a'; ctx.lineWidth = 1.5 * u;
    ctx.strokeRect(X(-ZONE), Y(ZONE), 2 * ZONE * m, 2 * ZONE * m); ctx.setLineDash([]);
    text(label, X(-ZONE) + 6 * u, Y(ZONE) - 6 * u, 12 * u);

    if (ring) {
      ctx.lineWidth = 3 * u; ctx.strokeStyle = `rgba(179,38,30,${Math.max(0, 1 - ring.r / 3600)})`;
      circle(X(ring.x), Y(ring.y), ring.r * m); ctx.stroke();
    }
    if (state.fix) {
      const f = state.fix;
      if (state.truth) for (const s of state.sensors) if (s.heard) {
        ctx.strokeStyle = 'rgba(19,34,26,.35)'; ctx.lineWidth = u; ctx.beginPath(); ctx.moveTo(X(s.x), Y(s.y)); ctx.lineTo(X(f.x), Y(f.y)); ctx.stroke();
      }
      circle(X(f.x), Y(f.y), Math.max(f.r * m, 7 * u)); ctx.fillStyle = 'rgba(179,38,30,.25)'; ctx.fill();
      ctx.strokeStyle = '#b3261e'; ctx.lineWidth = 2.5 * u; ctx.stroke();
      circle(X(f.x), Y(f.y), 3 * u); ctx.fillStyle = '#b3261e'; ctx.fill();
    }
    if (state.truth) {
      const x = X(state.truth.x), y = Y(state.truth.y), d = 6 * u;
      for (const [w, c] of [[5, '#fff'], [2.2, '#13221a']]) {
        ctx.strokeStyle = c; ctx.lineWidth = w * u; ctx.beginPath();
        ctx.moveTo(x - d, y - d); ctx.lineTo(x + d, y + d); ctx.moveTo(x + d, y - d); ctx.lineTo(x - d, y + d); ctx.stroke();
      }
    }
    for (const q of state.teams) {
      const t = drag?.o === q ? { name: q.name, x: drag.x, y: drag.y } : q;
      ctx.fillStyle = '#1c4f8a'; ctx.strokeStyle = '#fff'; ctx.lineWidth = 2 * u;
      ctx.fillRect(X(t.x) - 6 * u, Y(t.y) - 6 * u, 12 * u, 12 * u); ctx.strokeRect(X(t.x) - 6 * u, Y(t.y) - 6 * u, 12 * u, 12 * u);
      text(t.name, X(t.x) + 11 * u, Y(t.y) + 4 * u, 12 * u, '#1c4f8a');
    }
    for (const s of state.sensors) {
      const p = drag?.o === s ? drag : s;
      const hit = s.heard || ring && Math.hypot(ring.x - s.x, ring.y - s.y) < ring.r;
      circle(X(p.x), Y(p.y), 7 * u); ctx.fillStyle = hit ? '#e0a100' : '#1f5a40'; ctx.fill();
      ctx.strokeStyle = '#fff'; ctx.lineWidth = 2 * u; ctx.stroke();
      text(s.id, X(p.x) + 10 * u, Y(p.y) + 4 * u, 11 * u);
    }
  }

  const items = () => [...state.sensors.map(s => ({ kind: 'sensor', id: s.id, o: s })), ...state.teams.map(t => ({ kind: 'team', id: t.name, o: t }))];
  const near = w => items().find(i => Math.hypot(i.o.x - w.x, i.o.y - w.y) < 14 / canvas.clientWidth * 2 * HALF);
  const down = e => { const w = world(e), s = near(w); if (s) { drag = { ...s, x: s.o.x, y: s.o.y, moved: false }; canvas.setPointerCapture(e.pointerId); } };
  const move = e => {
    const w = world(e);
    if (!drag) { canvas.style.cursor = near(w) ? 'grab' : 'crosshair'; return; }
    drag.x = w.x; drag.y = w.y; drag.moved = true; paint();
  };
  const up = e => {
    if (drag) {
      const d = drag; drag = null;
      if (d.moved) { d.o.x = d.x; d.o.y = d.y; net.invokeMethodAsync('OnMoved', d.kind, d.id, d.x, d.y); }
      paint(); return;
    }
    const w = world(e); net.invokeMethodAsync('OnMapClick', w.x, w.y);
  };
  if (net) { canvas.addEventListener('pointerdown', down); canvas.addEventListener('pointermove', move); canvas.addEventListener('pointerup', up); }
  else canvas.style.cursor = 'default';
  const ro = new ResizeObserver(resize); ro.observe(canvas); resize();

  return {
    terrain(h, half, zone, name) { heights = h; HALF = half; ZONE = zone; STEP = 2 * half / (N - 1); label = name; if (size) base = relief(); },
    draw(s) { state = s; paint(); },
    wave(x, y) {
      const t0 = performance.now(), still = matchMedia('(prefers-reduced-motion: reduce)').matches;
      const tick = t => {
        if (dead) return;
        const k = (t - t0) / 2500;
        ring = k >= 1 || still ? null : { x, y, r: Math.max(0, k) * 3500 };
        paint(); if (ring) requestAnimationFrame(tick);
      };
      requestAnimationFrame(tick);
    },
    dispose() { dead = true; ro.disconnect(); }
  };
}
