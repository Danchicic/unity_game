// Карта цифрового двойника: canvas 2D, мировые координаты Unity (x вправо, z вверх — север сверху).
// Статика (поля, дороги, река…) из /api/map, живые метки — из снимка телеметрии с плавной интерполяцией.
'use strict';

(function (global) {
  const COLORS = {
    outside: '#0c1410',
    bg: '#14231b',
    grid: 'rgba(220, 255, 230, 0.05)',
    gridMajor: 'rgba(220, 255, 230, 0.09)',
    road: '#59625b',
    roadEdge: '#323a35',
    rail: '#8d8173',
    railTie: '#2b2621',
    water: '#3a78a6',
    waterFill: 'rgba(58, 120, 166, 0.65)',
    vehicle: '#8cc4f5',
    routable: '#ffb84d',
    train: '#d9dde0',
    an2: '#f2efcf',
    cow: '#efe6d6',
    calf: '#d3b07e',
    bull: '#d06650',
    person: 'rgba(255, 222, 140, 0.8)',
    draft: '#ffb84d',
    plan: '#5ee2cf',
    sent: '#ffb84d',
    select: '#5ee2cf',
    label: 'rgba(232, 240, 228, 0.92)',
    labelDim: 'rgba(232, 240, 228, 0.6)',
    halo: 'rgba(10, 18, 14, 0.85)',
  };

  // Стили прямоугольников карты по kind.
  const AREA_STYLE = {
    field: { fill: 'rgba(196, 160, 84, 0.26)', edge: 'rgba(222, 188, 112, 0.8)' },
    meadow: { fill: 'rgba(104, 172, 86, 0.28)', edge: 'rgba(132, 196, 108, 0.7)' },
    airstrip: { fill: 'rgba(150, 156, 160, 0.32)', edge: 'rgba(190, 196, 200, 0.75)' },
    construction: { fill: 'rgba(214, 128, 58, 0.22)', edge: 'rgba(226, 146, 72, 0.85)', hatch: true },
    center: { fill: 'rgba(140, 146, 196, 0.24)', edge: 'rgba(168, 174, 220, 0.7)' },
    farm: { fill: 'rgba(170, 116, 86, 0.28)', edge: 'rgba(200, 144, 108, 0.75)' },
    other: { fill: 'rgba(160, 160, 160, 0.18)', edge: 'rgba(190, 190, 190, 0.6)' },
  };

  const isNum = (v) => typeof v === 'number' && Number.isFinite(v);
  const clamp = (v, a, b) => Math.max(a, Math.min(b, v));
  const lerp = (a, b, k) => a + (b - a) * k;

  // Интерполяция угла (градусы) по кратчайшей дуге.
  function lerpAngle(a, b, k) {
    let d = ((b - a) % 360 + 540) % 360 - 180;
    return a + d * k;
  }

  function normRect(r) {
    if (!r || !isNum(r.x0) || !isNum(r.z0) || !isNum(r.x1) || !isNum(r.z1)) return null;
    return {
      x0: Math.min(r.x0, r.x1), x1: Math.max(r.x0, r.x1),
      z0: Math.min(r.z0, r.z1), z1: Math.max(r.z0, r.z1),
    };
  }

  function validPts(pts) {
    if (!Array.isArray(pts)) return [];
    return pts.filter((p) => Array.isArray(p) && isNum(p[0]) && isNum(p[1]));
  }

  class MapView {
    constructor(canvas) {
      this.canvas = canvas;
      this.ctx = canvas.getContext('2d');
      this.wrap = canvas.parentElement;
      this.w = 1;
      this.h = 1;
      this.dpr = 1;
      this.map = null;
      this.bounds = { x0: 0, z0: 0, x1: 1536, z1: 1536 };
      this.view = { cx: 768, cz: 768, s: 0.5 };
      this.userMoved = false;
      this.layers = {
        grid: true, fields: true, areas: true, roads: true, rail: true, water: true, labels: true,
        vehicles: true, train: true, an2: true, herd: true, people: true, routes: true,
      };
      // Живые метки: сущность = { from, to, t0, dur, data }.
      this.live = { vehicles: new Map(), train: null, an2: null, herd: null, people: null };
      this.lastSnapAt = 0;
      // Наложения от панели маршрутов.
      this.overlay = { draft: [], plan: null, sent: [], rect: null, rectStart: null, selectedField: null, flash: null };
      this.mode = 'none'; // none | draw | rect
      this.mouse = null; // {px, py}
      this.hoverId = null;
      this.onClick = null; // (world, event) => void
      this.onContext = null; // (world, event) => void
      this.onHover = null; // (info|null, px, py) => void

      this._bindEvents();
      this._resize();
      if (typeof ResizeObserver !== 'undefined') {
        new ResizeObserver(() => this._resize()).observe(this.wrap);
      } else {
        global.addEventListener('resize', () => this._resize());
      }
      this._frame = this._frame.bind(this);
      requestAnimationFrame(this._frame);
    }

    // ---------------- система координат ----------------
    sx(x) { return (x - this.view.cx) * this.view.s + this.w / 2; }
    sy(z) { return (this.view.cz - z) * this.view.s + this.h / 2; }
    toWorld(px, py) {
      return { x: (px - this.w / 2) / this.view.s + this.view.cx, z: this.view.cz - (py - this.h / 2) / this.view.s };
    }

    fitScale() {
      const b = this.bounds;
      return Math.min(this.w / Math.max(1, b.x1 - b.x0), this.h / Math.max(1, b.z1 - b.z0)) * 0.94;
    }

    fit() {
      const b = this.bounds;
      this.view.cx = (b.x0 + b.x1) / 2;
      this.view.cz = (b.z0 + b.z1) / 2;
      this.view.s = this.fitScale();
      this.userMoved = false;
    }

    focus(x, z) {
      if (!isNum(x) || !isNum(z)) return;
      const px = this.sx(x), py = this.sy(z);
      if (px < 40 || py < 40 || px > this.w - 40 || py > this.h - 40) {
        this.view.cx = x;
        this.view.cz = z;
        this.userMoved = true;
      }
      this.overlay.flash = { x, z, t0: performance.now() };
    }

    _resize() {
      const r = this.wrap.getBoundingClientRect();
      const w = Math.max(50, Math.floor(r.width));
      const h = Math.max(50, Math.floor(r.height));
      const dpr = global.devicePixelRatio || 1;
      if (w === this.w && h === this.h && dpr === this.dpr) return;
      this.w = w;
      this.h = h;
      this.dpr = dpr;
      this.canvas.width = Math.round(w * dpr);
      this.canvas.height = Math.round(h * dpr);
      this.canvas.style.width = w + 'px';
      this.canvas.style.height = h + 'px';
      if (!this.userMoved) this.fit();
    }

    // ---------------- данные ----------------
    setMap(m) {
      this.map = m || null;
      const b = m && m.bounds;
      if (b && isNum(b.x0) && isNum(b.z0) && isNum(b.x1) && isNum(b.z1) && b.x1 > b.x0 && b.z1 > b.z0) {
        this.bounds = { x0: b.x0, z0: b.z0, x1: b.x1, z1: b.z1 };
      }
      if (!this.userMoved) this.fit();
    }

    _pos(e, now) {
      const k = clamp((now - e.t0) / e.dur, 0, 1);
      return { x: lerp(e.from.x, e.to.x, k), z: lerp(e.from.z, e.to.z, k), h: lerpAngle(e.from.h, e.to.h, k) };
    }

    // Новая цель для сущности: стартуем из текущего отображаемого положения, чтобы не было скачков.
    _track(prev, x, z, h, data, now, dur, deriveHeading) {
      if (!isNum(x) || !isNum(z)) return null;
      let heading = isNum(h) ? h : (prev ? prev.to.h : 0);
      if (deriveHeading && prev) {
        const dx = x - prev.to.x, dz = z - prev.to.z;
        if (Math.hypot(dx, dz) > 1.5) heading = (Math.atan2(dx, dz) * 180 / Math.PI + 360) % 360;
      }
      const to = { x, z, h: heading };
      if (!prev || dur <= 0) return { from: to, to, t0: now, dur: 1, data };
      const cur = this._pos(prev, now);
      if (Math.hypot(cur.x - x, cur.z - z) > 400) return { from: to, to, t0: now, dur: 1, data };
      return { from: cur, to, t0: now, dur, data };
    }

    _railHeading() {
      const r = validPts(this.map && this.map.rail);
      if (r.length < 2) return 90;
      const a = r[0], b = r[r.length - 1];
      return (Math.atan2(b[0] - a[0], b[1] - a[1]) * 180 / Math.PI + 360) % 360;
    }

    // Облако точек (стадо, жители) — интерполируем по индексу, если число точек не изменилось.
    _trackCloud(prev, pts, now, dur) {
      const to = validPts(pts);
      if (!to.length) return null;
      let from = to;
      if (prev && prev.to.length === to.length && dur > 0) {
        const k = clamp((now - prev.t0) / prev.dur, 0, 1);
        from = prev.to.map((p, i) => {
          const f = prev.from[i] || p;
          return [lerp(f[0], p[0], k), lerp(f[1], p[1], k), p[2]];
        });
      }
      return { from, to, t0: now, dur: dur > 0 ? dur : 1 };
    }

    setSnapshot(snap) {
      const now = performance.now();
      const dur = this.lastSnapAt ? clamp(now - this.lastSnapAt, 300, 2500) * 1.05 : 0;
      this.lastSnapAt = now;
      snap = snap || {};

      const vmap = new Map();
      const list = Array.isArray(snap.vehicles) ? snap.vehicles : [];
      const routable = new Set(Array.isArray(snap.routable) ? snap.routable : []);
      list.forEach((v, i) => {
        if (!v || typeof v !== 'object') return;
        const id = v.id != null ? String(v.id) : '#' + i;
        const data = Object.assign({}, v, { id, isRoutable: v.routable === true || routable.has(id) });
        const e = this._track(this.live.vehicles.get(id), v.x, v.z, v.heading, data, now, dur, false);
        if (e) vmap.set(id, e);
      });
      this.live.vehicles = vmap;

      const tr = snap.train;
      // Курс поезда берём из движения; для только что появившегося — вдоль пути, к его началу.
      const trH = this.live.train ? null : (isNum(tr && tr.heading) ? tr.heading : this._railHeading() + 180);
      this.live.train = tr && tr.active && isNum(tr.x) && isNum(tr.z)
        ? this._track(this.live.train, tr.x, tr.z, trH, tr, now, dur, true) : null;

      const an = snap.an2;
      this.live.an2 = an && an.present !== false && isNum(an.x) && isNum(an.z)
        ? this._track(this.live.an2, an.x, an.z, an.heading, an, now, dur, true) : null;

      const herd = snap.herd && snap.herd.animals;
      this.live.herd = this._trackCloud(this.live.herd, herd, now, dur);
      const people = snap.people && snap.people.points;
      this.live.people = this._trackCloud(this.live.people, people, now, dur);
    }

    // ---------------- события мыши ----------------
    _bindEvents() {
      const c = this.canvas;
      let drag = null;
      // Координаты курсора относительно canvas (offsetX ненадёжен для синтетических событий и при масштабе страницы).
      const at = (e) => {
        const r = c.getBoundingClientRect();
        return { x: e.clientX - r.left, y: e.clientY - r.top };
      };
      c.addEventListener('pointerdown', (e) => {
        if (e.button !== 0) return;
        const q = at(e);
        drag = { x: q.x, y: q.y, cx: this.view.cx, cz: this.view.cz, moved: false, id: e.pointerId };
        try { c.setPointerCapture(e.pointerId); } catch (_) { /* не критично */ }
      });
      c.addEventListener('pointermove', (e) => {
        const q = at(e);
        this.mouse = { px: q.x, py: q.y };
        if (drag) {
          const dx = q.x - drag.x, dy = q.y - drag.y;
          if (!drag.moved && Math.hypot(dx, dy) > 4) drag.moved = true;
          if (drag.moved) {
            this.view.cx = drag.cx - dx / this.view.s;
            this.view.cz = drag.cz + dy / this.view.s;
            this.userMoved = true;
            c.classList.add('dragging');
          }
        }
        this._updateHover();
      });
      const end = (e) => {
        if (!drag) return;
        const wasDrag = drag.moved;
        drag = null;
        c.classList.remove('dragging');
        try { c.releasePointerCapture(e.pointerId); } catch (_) { /* не критично */ }
        if (!wasDrag && e.type === 'pointerup' && this.onClick) {
          const q = at(e);
          this.onClick(this.toWorld(q.x, q.y), e);
        }
      };
      c.addEventListener('pointerup', end);
      c.addEventListener('pointercancel', end);
      c.addEventListener('pointerleave', () => {
        this.mouse = null;
        this.hoverId = null;
        if (this.onHover) this.onHover(null);
      });
      c.addEventListener('contextmenu', (e) => {
        if (this.mode === 'none') return;
        e.preventDefault();
        const q = at(e);
        if (this.onContext) this.onContext(this.toWorld(q.x, q.y), e);
      });
      c.addEventListener('wheel', (e) => {
        e.preventDefault();
        const k = Math.exp(-e.deltaY * (e.deltaMode === 1 ? 0.05 : 0.0015));
        const q = at(e);
        const before = this.toWorld(q.x, q.y);
        const fs = this.fitScale();
        this.view.s = clamp(this.view.s * k, fs * 0.5, 25);
        const after = this.toWorld(q.x, q.y);
        this.view.cx += before.x - after.x;
        this.view.cz += before.z - after.z;
        this.userMoved = true;
        this._updateHover();
      }, { passive: false });
    }

    // Ближайшая живая метка под курсором (техника, поезд, Ан-2).
    _pick(px, py, now) {
      let best = null, bestD = 14;
      const test = (kind, id, e) => {
        if (!e) return;
        const p = this._pos(e, now);
        const d = Math.hypot(this.sx(p.x) - px, this.sy(p.z) - py);
        if (d < bestD) { bestD = d; best = { kind, id, data: e.data, x: p.x, z: p.z }; }
      };
      if (this.layers.vehicles) this.live.vehicles.forEach((e, id) => test('vehicle', id, e));
      if (this.layers.train) test('train', 'train', this.live.train);
      if (this.layers.an2) test('an2', 'an2', this.live.an2);
      return best;
    }

    _updateHover() {
      if (!this.mouse) return;
      const hit = this._pick(this.mouse.px, this.mouse.py, performance.now());
      this.hoverId = hit ? hit.kind + ':' + hit.id : null;
      if (this.onHover) this.onHover(hit, this.mouse.px, this.mouse.py);
    }

    // ---------------- отрисовка ----------------
    _frame() {
      try {
        this.draw(performance.now());
      } catch (_) {
        // Ошибка в данных не должна останавливать цикл отрисовки.
      }
      requestAnimationFrame(this._frame);
    }

    draw(now) {
      const ctx = this.ctx;
      ctx.setTransform(this.dpr, 0, 0, this.dpr, 0, 0);
      ctx.fillStyle = COLORS.outside;
      ctx.fillRect(0, 0, this.w, this.h);
      const b = this.bounds;
      ctx.fillStyle = COLORS.bg;
      ctx.fillRect(this.sx(b.x0), this.sy(b.z1), (b.x1 - b.x0) * this.view.s, (b.z1 - b.z0) * this.view.s);

      const m = this.map || {};
      if (this.layers.grid) this._drawGrid();
      if (this.layers.water) this._drawWater(m);
      if (this.layers.areas) (m.areas || []).forEach((a) => this._drawRect(a, false));
      if (this.layers.fields) (m.fields || []).forEach((f) => this._drawRect(f, true));
      if (this.layers.roads) this._drawRoads(m.roads);
      if (this.layers.rail) this._drawRail(m.rail);
      if (this.layers.labels) this._drawLabels(m);

      this._drawSelection();
      if (this.layers.routes) this._drawRoutes(now);

      if (this.layers.people) this._drawCloud(this.live.people, now, 'people');
      if (this.layers.herd) this._drawCloud(this.live.herd, now, 'herd');
      if (this.layers.train && this.live.train) this._drawTrain(this.live.train, now);
      if (this.layers.vehicles) this.live.vehicles.forEach((e, id) => this._drawVehicle(e, id, now));
      if (this.layers.an2 && this.live.an2) this._drawAn2(this.live.an2, now);

      this._drawFlash(now);
      this._drawCursorInfo();
      this._drawScaleBar();
    }

    _drawGrid() {
      const ctx = this.ctx, b = this.bounds, s = this.view.s;
      const steps = [10, 25, 50, 100, 250, 500, 1000];
      const step = steps.find((v) => v * s >= 45) || 1000;
      const x0 = Math.max(b.x0, this.toWorld(0, 0).x), x1 = Math.min(b.x1, this.toWorld(this.w, 0).x);
      const z1 = Math.min(b.z1, this.toWorld(0, 0).z), z0 = Math.max(b.z0, this.toWorld(0, this.h).z);
      if (x1 <= x0 || z1 <= z0) return;
      ctx.lineWidth = 1;
      for (let x = Math.ceil(x0 / step) * step; x <= x1; x += step) {
        ctx.strokeStyle = x % (step * 5) === 0 ? COLORS.gridMajor : COLORS.grid;
        const px = Math.round(this.sx(x)) + 0.5;
        ctx.beginPath(); ctx.moveTo(px, this.sy(z0)); ctx.lineTo(px, this.sy(z1)); ctx.stroke();
      }
      for (let z = Math.ceil(z0 / step) * step; z <= z1; z += step) {
        ctx.strokeStyle = z % (step * 5) === 0 ? COLORS.gridMajor : COLORS.grid;
        const py = Math.round(this.sy(z)) + 0.5;
        ctx.beginPath(); ctx.moveTo(this.sx(x0), py); ctx.lineTo(this.sx(x1), py); ctx.stroke();
      }
    }

    _polyline(pts) {
      const ctx = this.ctx;
      ctx.beginPath();
      pts.forEach((p, i) => (i ? ctx.lineTo(this.sx(p[0]), this.sy(p[1])) : ctx.moveTo(this.sx(p[0]), this.sy(p[1]))));
    }

    _drawWater(m) {
      const ctx = this.ctx, s = this.view.s;
      const river = validPts(m.river);
      if (river.length > 1) {
        ctx.lineJoin = 'round';
        ctx.lineCap = 'round';
        ctx.strokeStyle = COLORS.water;
        ctx.lineWidth = Math.max(2.5, 14 * s);
        this._polyline(river);
        ctx.stroke();
      }
      const p = m.pond;
      if (p && isNum(p.x) && isNum(p.z)) {
        const r = isNum(p.r) ? p.r : 20;
        ctx.fillStyle = COLORS.waterFill;
        ctx.strokeStyle = COLORS.water;
        ctx.lineWidth = 1.5;
        ctx.beginPath();
        ctx.arc(this.sx(p.x), this.sy(p.z), Math.max(3, r * s), 0, Math.PI * 2);
        ctx.fill();
        ctx.stroke();
      }
    }

    _drawRect(a, isField) {
      const r = normRect(a);
      if (!r) return;
      const ctx = this.ctx, s = this.view.s;
      const st = AREA_STYLE[isField ? 'field' : a.kind] || AREA_STYLE.other;
      const x = this.sx(r.x0), y = this.sy(r.z1), w = (r.x1 - r.x0) * s, h = (r.z1 - r.z0) * s;
      ctx.fillStyle = st.fill;
      ctx.fillRect(x, y, w, h);
      if (isField && w > 30) {
        // Борозды поля — тонкие параллельные линии.
        ctx.save();
        ctx.beginPath();
        ctx.rect(x, y, w, h);
        ctx.clip();
        ctx.strokeStyle = 'rgba(222, 188, 112, 0.12)';
        ctx.lineWidth = 1;
        const gap = Math.max(5, 8 * s);
        for (let gx = x + gap / 2; gx < x + w; gx += gap) {
          ctx.beginPath(); ctx.moveTo(gx, y); ctx.lineTo(gx, y + h); ctx.stroke();
        }
        ctx.restore();
      }
      if (st.hatch && w > 12) {
        ctx.save();
        ctx.beginPath();
        ctx.rect(x, y, w, h);
        ctx.clip();
        ctx.strokeStyle = 'rgba(226, 146, 72, 0.3)';
        ctx.lineWidth = 1;
        for (let d = -h; d < w; d += 8) {
          ctx.beginPath(); ctx.moveTo(x + d, y + h); ctx.lineTo(x + d + h, y); ctx.stroke();
        }
        ctx.restore();
      }
      ctx.strokeStyle = st.edge;
      ctx.lineWidth = 1.2;
      ctx.strokeRect(x + 0.5, y + 0.5, w, h);
    }

    _drawRoads(roads) {
      if (!Array.isArray(roads)) return;
      const ctx = this.ctx, s = this.view.s;
      ctx.lineJoin = 'round';
      ctx.lineCap = 'round';
      for (const pass of [0, 1]) {
        for (const r of roads) {
          const pts = validPts(r && r.points);
          if (pts.length < 2) continue;
          const w = Math.max(1.5, (isNum(r.width) ? r.width : 6) * s);
          ctx.strokeStyle = pass ? COLORS.road : COLORS.roadEdge;
          ctx.lineWidth = pass ? w : w + 2;
          this._polyline(pts);
          ctx.stroke();
        }
      }
    }

    _drawRail(rail) {
      const pts = validPts(rail);
      if (pts.length < 2) return;
      const ctx = this.ctx, s = this.view.s;
      ctx.lineCap = 'butt';
      ctx.strokeStyle = COLORS.rail;
      ctx.lineWidth = Math.max(3, 4 * s);
      this._polyline(pts);
      ctx.stroke();
      ctx.strokeStyle = COLORS.railTie;
      ctx.lineWidth = Math.max(1, 1.5 * s);
      ctx.setLineDash([Math.max(2, 1.5 * s), Math.max(4, 3 * s)]);
      this._polyline(pts);
      ctx.stroke();
      ctx.setLineDash([]);
    }

    _text(str, x, y, opts) {
      const ctx = this.ctx;
      const o = opts || {};
      ctx.font = `${o.weight || 500} ${o.size || 11}px system-ui, -apple-system, "Segoe UI", Roboto, sans-serif`;
      ctx.textAlign = o.align || 'center';
      ctx.textBaseline = o.baseline || 'middle';
      ctx.lineJoin = 'round';
      ctx.strokeStyle = COLORS.halo;
      ctx.lineWidth = 3;
      ctx.strokeText(str, x, y);
      ctx.fillStyle = o.color || COLORS.label;
      ctx.fillText(str, x, y);
    }

    _drawLabels(m) {
      const s = this.view.s;
      const put = (a, size, color) => {
        const r = normRect(a);
        if (!r || !a.name) return;
        const w = (r.x1 - r.x0) * s;
        if (w < 44 && (r.z1 - r.z0) * s < 44) return;
        // Подпись шире прямоугольника налезала бы на соседей — показываем её только при приближении.
        this.ctx.font = `500 ${size}px system-ui, sans-serif`;
        if (this.ctx.measureText(String(a.name)).width > w + 6) return;
        this._text(String(a.name), this.sx((r.x0 + r.x1) / 2), this.sy((r.z0 + r.z1) / 2), { size, color });
      };
      if (this.layers.areas) (m.areas || []).forEach((a) => put(a, 10.5, COLORS.labelDim));
      if (this.layers.fields) (m.fields || []).forEach((f) => put(f, 12, COLORS.label));
    }

    _drawSelection() {
      const ctx = this.ctx, o = this.overlay;
      const strokeRect = (r, dash) => {
        const n = normRect(r);
        if (!n) return;
        ctx.save();
        ctx.strokeStyle = COLORS.select;
        ctx.lineWidth = 2;
        ctx.setLineDash(dash);
        ctx.fillStyle = 'rgba(94, 226, 207, 0.08)';
        const x = this.sx(n.x0), y = this.sy(n.z1), w = (n.x1 - n.x0) * this.view.s, h = (n.z1 - n.z0) * this.view.s;
        ctx.fillRect(x, y, w, h);
        ctx.strokeRect(x, y, w, h);
        ctx.restore();
      };
      if (o.selectedField) strokeRect(o.selectedField, [6, 4]);
      if (o.rect) strokeRect(o.rect, []);
      if (this.mode === 'rect' && o.rectStart && this.mouse) {
        const p = this.toWorld(this.mouse.px, this.mouse.py);
        strokeRect({ x0: o.rectStart.x, z0: o.rectStart.z, x1: p.x, z1: p.z }, [4, 4]);
      }
      if (this.mode === 'rect' && o.rectStart) {
        ctx.fillStyle = COLORS.select;
        ctx.beginPath();
        ctx.arc(this.sx(o.rectStart.x), this.sy(o.rectStart.z), 4, 0, Math.PI * 2);
        ctx.fill();
      }
    }

    // Стрелки направления вдоль полилинии каждые ~gap пикселей.
    _arrows(pts, color, gap) {
      const ctx = this.ctx;
      let acc = gap / 2;
      ctx.fillStyle = color;
      for (let i = 1; i < pts.length; i++) {
        const ax = this.sx(pts[i - 1][0]), ay = this.sy(pts[i - 1][1]);
        const bx = this.sx(pts[i][0]), by = this.sy(pts[i][1]);
        const len = Math.hypot(bx - ax, by - ay);
        if (len < 0.01) continue;
        let t = acc;
        while (t < len) {
          const k = t / len;
          const x = ax + (bx - ax) * k, y = ay + (by - ay) * k;
          const ang = Math.atan2(by - ay, bx - ax);
          ctx.save();
          ctx.translate(x, y);
          ctx.rotate(ang);
          ctx.beginPath();
          ctx.moveTo(5, 0); ctx.lineTo(-4, -4); ctx.lineTo(-2, 0); ctx.lineTo(-4, 4);
          ctx.closePath();
          ctx.fill();
          ctx.restore();
          t += gap;
        }
        acc = t - len;
      }
    }

    _endpoint(p, label, color) {
      const ctx = this.ctx;
      const x = this.sx(p[0]), y = this.sy(p[1]);
      ctx.fillStyle = color;
      ctx.beginPath();
      ctx.arc(x, y, 7, 0, Math.PI * 2);
      ctx.fill();
      ctx.fillStyle = '#0d1611';
      ctx.font = '700 9px system-ui, sans-serif';
      ctx.textAlign = 'center';
      ctx.textBaseline = 'middle';
      ctx.fillText(label, x, y + 0.5);
    }

    _drawRoutes(now) {
      const ctx = this.ctx, o = this.overlay;
      ctx.lineJoin = 'round';
      ctx.lineCap = 'round';

      // Отправленные маршруты (по одному на машину) — пунктир от машины по ещё не пройденным точкам.
      (Array.isArray(o.sent) ? o.sent : []).forEach((r) => {
        const pts = validPts(r && r.points);
        if (pts.length < 2) return;
        const e = r.vehicle && this.live.vehicles.get(r.vehicle);
        let rest = pts;
        if (e) {
          const p = this._pos(e, now);
          // Прогресс: точка считается пройденной, когда машина подъехала к ней ближе 6 м
          // (смотрим несколько точек вперёд — машина может срезать).
          r.idx = r.idx || 0;
          if (r.seek) {
            r.seek = false;
            let best = Infinity;
            pts.forEach((q, j) => {
              const d = Math.hypot(q[0] - p.x, q[1] - p.z);
              if (d < best) { best = d; r.idx = j; }
            });
          }
          for (let j = Math.min(pts.length - 1, r.idx + 8); j >= r.idx; j--) {
            if (Math.hypot(pts[j][0] - p.x, pts[j][1] - p.z) < 6) { r.idx = j + 1; break; }
          }
          rest = [[p.x, p.z]].concat(pts.slice(Math.min(r.idx, pts.length - 1)));
          if (r.idx >= pts.length) rest = [];
        }
        ctx.save();
        ctx.globalAlpha = 0.85;
        ctx.strokeStyle = COLORS.sent;
        ctx.lineWidth = 2;
        if (rest.length > 1) {
          ctx.setLineDash([7, 5]);
          ctx.lineDashOffset = -(now / 60) % 12;
          this._polyline(rest);
          ctx.stroke();
          ctx.setLineDash([]);
        }
        // Пройденная часть — тонкой линией.
        if (e && r.idx > 0) {
          ctx.globalAlpha = 0.35;
          ctx.lineWidth = 1;
          this._polyline(pts.slice(0, Math.min(r.idx, pts.length - 1) + 1));
          ctx.stroke();
          ctx.globalAlpha = 0.85;
        }
        this._endpoint(pts[pts.length - 1], 'Ф', COLORS.sent);
        ctx.restore();
      });

      // Рассчитанная змейка.
      const plan = o.plan && validPts(o.plan);
      if (plan && plan.length > 1) {
        ctx.strokeStyle = COLORS.plan;
        ctx.lineWidth = 2;
        this._polyline(plan);
        ctx.stroke();
        this._arrows(plan, COLORS.plan, 70);
        this._endpoint(plan[0], 'С', COLORS.plan);
        this._endpoint(plan[plan.length - 1], 'Ф', COLORS.plan);
      }

      // Рисуемый вручную маршрут.
      const d = validPts(o.draft);
      if (d.length) {
        ctx.strokeStyle = COLORS.draft;
        ctx.lineWidth = 2.5;
        if (d.length > 1) {
          this._polyline(d);
          ctx.stroke();
          this._arrows(d, COLORS.draft, 90);
        }
        if (this.mode === 'draw' && this.mouse) {
          const p = this.toWorld(this.mouse.px, this.mouse.py);
          ctx.save();
          ctx.setLineDash([4, 4]);
          ctx.lineWidth = 1.5;
          ctx.globalAlpha = 0.7;
          this._polyline([d[d.length - 1], [p.x, p.z]]);
          ctx.stroke();
          ctx.restore();
        }
        d.forEach((p, i) => {
          const x = this.sx(p[0]), y = this.sy(p[1]);
          ctx.fillStyle = COLORS.draft;
          ctx.beginPath();
          ctx.arc(x, y, 8, 0, Math.PI * 2);
          ctx.fill();
          ctx.fillStyle = '#1a1206';
          ctx.font = '700 9px system-ui, sans-serif';
          ctx.textAlign = 'center';
          ctx.textBaseline = 'middle';
          ctx.fillText(String(i + 1), x, y + 0.5);
        });
      }
    }

    _drawCloud(e, now, kind) {
      if (!e) return;
      const ctx = this.ctx, s = this.view.s;
      const k = clamp((now - e.t0) / e.dur, 0, 1);
      const base = kind === 'herd' ? Math.max(1.8, 1.1 * s) : Math.max(1.2, 0.5 * s);
      const groups = {};
      e.to.forEach((p, i) => {
        const f = e.from[i] || p;
        const x = this.sx(lerp(f[0], p[0], k)), y = this.sy(lerp(f[1], p[1], k));
        if (x < -5 || y < -5 || x > this.w + 5 || y > this.h + 5) return;
        const kindId = kind === 'herd' ? (p[2] | 0) : -1;
        (groups[kindId] = groups[kindId] || []).push(x, y);
      });
      Object.keys(groups).forEach((g) => {
        const gi = Number(g);
        let r = base, color = COLORS.person;
        if (gi === 0) color = COLORS.cow;
        else if (gi === 1) { color = COLORS.calf; r = base * 0.75; }
        else if (gi === 2) { color = COLORS.bull; r = base * 1.2; }
        ctx.fillStyle = color;
        ctx.beginPath();
        const arr = groups[g];
        for (let i = 0; i < arr.length; i += 2) {
          ctx.moveTo(arr[i] + r, arr[i + 1]);
          ctx.arc(arr[i], arr[i + 1], r, 0, Math.PI * 2);
        }
        ctx.fill();
      });
    }

    _drawVehicle(e, id, now) {
      const ctx = this.ctx, s = this.view.s, v = e.data || {};
      const p = this._pos(e, now);
      const x = this.sx(p.x), y = this.sy(p.z);
      if (x < -60 || y < -60 || x > this.w + 60 || y > this.h + 60) return;
      const hover = this.hoverId === 'vehicle:' + id;
      const len = Math.max(13, 7 * s), wid = Math.max(8, 3.2 * s);
      const color = v.isRoutable ? COLORS.routable : COLORS.vehicle;
      ctx.save();
      ctx.translate(x, y);
      ctx.rotate(p.h * Math.PI / 180); // курс 0 = +z (вверх), по часовой — как поворот canvas
      if (v.isRoutable) {
        ctx.strokeStyle = 'rgba(255, 184, 77, 0.45)';
        ctx.lineWidth = 1.5;
        ctx.beginPath();
        ctx.arc(0, 0, len * 0.85, 0, Math.PI * 2);
        ctx.stroke();
      }
      ctx.globalAlpha = v.engine === false && !(v.speed > 0) ? 0.75 : 1;
      ctx.fillStyle = color;
      ctx.strokeStyle = hover ? '#ffffff' : '#0b120e';
      ctx.lineWidth = hover ? 2 : 1.2;
      ctx.beginPath();
      ctx.moveTo(0, -len / 2 - wid * 0.45);
      ctx.lineTo(wid / 2, -len / 2 + wid * 0.2);
      ctx.lineTo(wid / 2, len / 2);
      ctx.lineTo(-wid / 2, len / 2);
      ctx.lineTo(-wid / 2, -len / 2 + wid * 0.2);
      ctx.closePath();
      ctx.fill();
      ctx.stroke();
      ctx.restore();
      if (this.layers.labels || hover) {
        this._text(String(v.name || id), x + len * 0.6 + 4, y - 2, { align: 'left', size: 11, weight: 600, color: color });
      }
    }

    _drawTrain(e, now) {
      const ctx = this.ctx, s = this.view.s, t = e.data || {};
      const p = this._pos(e, now);
      const x = this.sx(p.x), y = this.sy(p.z);
      const hover = this.hoverId === 'train:train';
      const ang = p.h * Math.PI / 180;
      const carLen = Math.max(10, 14 * s), carW = Math.max(6, 3.4 * s), gap = Math.max(2, 1.5 * s);
      ctx.save();
      ctx.translate(x, y);
      ctx.rotate(ang);
      for (let i = 0; i < 6; i++) {
        const cy = i * (carLen + gap);
        ctx.fillStyle = i === 0 ? '#e8655a' : COLORS.train;
        ctx.strokeStyle = hover ? '#fff' : '#0b120e';
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.rect(-carW / 2, cy, carW, carLen);
        ctx.fill();
        ctx.stroke();
      }
      ctx.restore();
      const kmh = isNum(t.speedKmh) ? ` · ${Math.round(t.speedKmh)} км/ч` : '';
      this._text('Поезд' + kmh, x, y - Math.max(12, carW + 6), { size: 11, weight: 600, color: COLORS.train });
    }

    _drawAn2(e, now) {
      const ctx = this.ctx, a = e.data || {};
      const p = this._pos(e, now);
      const x = this.sx(p.x), y = this.sy(p.z);
      const hover = this.hoverId === 'an2:an2';
      const k = clamp(this.view.s * 1.1, 0.9, 2.4);
      ctx.save();
      ctx.translate(x, y);
      ctx.rotate(p.h * Math.PI / 180);
      ctx.scale(k, k);
      if (a.spraying) {
        ctx.fillStyle = 'rgba(180, 230, 255, 0.18)';
        ctx.fillRect(-14, 2, 28, 40);
      }
      ctx.fillStyle = COLORS.an2;
      ctx.strokeStyle = hover ? '#fff' : '#0b120e';
      ctx.lineWidth = 1 / k + 0.4;
      ctx.beginPath();
      // фюзеляж
      ctx.moveTo(0, -11); ctx.lineTo(2, -8); ctx.lineTo(1.6, 8); ctx.lineTo(0, 10); ctx.lineTo(-1.6, 8); ctx.lineTo(-2, -8);
      ctx.closePath();
      ctx.fill(); ctx.stroke();
      // крылья (биплан — рисуем одно широкое)
      ctx.beginPath();
      ctx.rect(-13, -5, 26, 4.5);
      ctx.fill(); ctx.stroke();
      // хвост
      ctx.beginPath();
      ctx.rect(-5, 6.5, 10, 2.5);
      ctx.fill(); ctx.stroke();
      ctx.restore();
      const phase = a.phase === 'Parked' || a.available === true && !(a.alt > 0) ? 'стоянка' : null;
      const alt = isNum(a.alt) ? `${Math.round(a.alt)} м` : '';
      const label = 'Ан-2' + (phase ? ' · ' + phase : alt ? ' · ' + alt : '') + (a.spraying ? ' · опрыскивает' : '');
      this._text(label, x, y - 16 * k, { size: 11, weight: 600, color: COLORS.an2 });
    }

    _drawFlash(now) {
      const f = this.overlay.flash;
      if (!f) return;
      const t = (now - f.t0) / 1000;
      if (t > 3) { this.overlay.flash = null; return; }
      const ctx = this.ctx;
      const x = this.sx(f.x), y = this.sy(f.z);
      for (let i = 0; i < 2; i++) {
        const ph = (t + i * 0.5) % 1;
        ctx.strokeStyle = `rgba(255, 230, 120, ${1 - ph})`;
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.arc(x, y, 6 + ph * 26, 0, Math.PI * 2);
        ctx.stroke();
      }
    }

    _drawCursorInfo() {
      if (!this.mouse) return;
      const p = this.toWorld(this.mouse.px, this.mouse.py);
      this._text(`x ${p.x.toFixed(0)}  z ${p.z.toFixed(0)}`, this.w - 10, this.h - 12,
        { align: 'right', size: 11, color: COLORS.labelDim });
    }

    _drawScaleBar() {
      const s = this.view.s;
      const opts = [5, 10, 20, 50, 100, 200, 500, 1000];
      const m = opts.find((v) => v * s >= 70) || 1000;
      const ctx = this.ctx;
      const x = 12, y = this.h - 14, w = m * s;
      ctx.strokeStyle = COLORS.label;
      ctx.lineWidth = 1.5;
      ctx.beginPath();
      ctx.moveTo(x, y - 4); ctx.lineTo(x, y); ctx.lineTo(x + w, y); ctx.lineTo(x + w, y - 4);
      ctx.stroke();
      this._text(m >= 1000 ? `${m / 1000} км` : `${m} м`, x + w / 2, y - 9, { size: 10.5, color: COLORS.label });
    }
  }

  global.TwinMap = { MapView, COLORS, AREA_STYLE };
})(window);
