// Лёгкие линейные графики на canvas 2D без библиотек: оси, сетка, подписи, текущее значение.
'use strict';

(function (global) {
  const FONT = '10.5px system-ui, -apple-system, "Segoe UI", Roboto, sans-serif';
  const AXIS = 'rgba(214, 230, 218, 0.55)';
  const GRID = 'rgba(214, 230, 218, 0.08)';

  const isNum = (v) => typeof v === 'number' && Number.isFinite(v);

  // «Красивый» шаг сетки: 1, 2, 5 × 10^k.
  function niceStep(range, target) {
    if (!(range > 0)) return 1;
    const raw = range / Math.max(1, target);
    const mag = Math.pow(10, Math.floor(Math.log10(raw)));
    const n = raw / mag;
    return (n < 1.5 ? 1 : n < 3 ? 2 : n < 7 ? 5 : 10) * mag;
  }

  function fmtNum(v, digits) {
    const a = Math.abs(v);
    if (a >= 10000) return (v / 1000).toFixed(a >= 100000 ? 0 : 1).replace('.', ',') + ' тыс';
    return v.toFixed(digits).replace('.', ',');
  }

  function pad2(n) { return String(n).padStart(2, '0'); }

  // Шаги оси времени: реальное время — миллисекунды, игровое — часы.
  const REAL_STEPS = [5e3, 10e3, 15e3, 30e3, 60e3, 120e3, 300e3, 600e3, 900e3, 1800e3, 3600e3, 7200e3];
  const GAME_STEPS = [1 / 12, 0.25, 0.5, 1, 2, 3, 6, 12, 24, 48];

  function fmtReal(t, step) {
    const d = new Date(t);
    return step < 60e3
      ? `${pad2(d.getHours())}:${pad2(d.getMinutes())}:${pad2(d.getSeconds())}`
      : `${pad2(d.getHours())}:${pad2(d.getMinutes())}`;
  }

  // Игровое время в часах от начала: g = (день − 1)·24 + час.
  function fmtGame(g) {
    const day = Math.floor(g / 24) + 1;
    const h = g - (day - 1) * 24;
    const hh = Math.floor(h + 1e-6);
    const mm = Math.round((h - hh) * 60) % 60;
    return `д${day} ${pad2(hh)}:${pad2(mm)}`;
  }

  function prepare(canvas) {
    const dpr = global.devicePixelRatio || 1;
    const w = Math.max(60, Math.floor(canvas.clientWidth));
    const h = Math.max(40, Math.floor(canvas.clientHeight));
    if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
      canvas.width = Math.round(w * dpr);
      canvas.height = Math.round(h * dpr);
    }
    const ctx = canvas.getContext('2d');
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);
    return { ctx, w, h };
  }

  /**
   * Нарисовать график.
   * opt.points — [[x, y], …] по возрастанию x; opt.xMode — 'real' (мс) | 'game' (часы);
   * opt.xMin/xMax — окно по x; opt.color; opt.digits — знаков после запятой; opt.gap — разрыв линии по x.
   */
  function drawChart(canvas, opt) {
    const { ctx, w, h } = prepare(canvas);
    const pts = (opt.points || []).filter((p) => isNum(p[0]) && isNum(p[1]));
    const padL = 46, padR = 10, padT = 8, padB = 18;
    const pw = w - padL - padR, ph = h - padT - padB;
    ctx.font = FONT;

    if (pts.length === 0) {
      ctx.fillStyle = AXIS;
      ctx.textAlign = 'center';
      ctx.textBaseline = 'middle';
      ctx.fillText('нет данных', w / 2, h / 2);
      return;
    }

    let xMin = isNum(opt.xMin) ? opt.xMin : pts[0][0];
    let xMax = isNum(opt.xMax) ? opt.xMax : pts[pts.length - 1][0];
    if (xMax <= xMin) xMax = xMin + (opt.xMode === 'game' ? 0.25 : 30e3);
    const vis = pts.filter((p) => p[0] >= xMin && p[0] <= xMax);
    const src = vis.length ? vis : [pts[pts.length - 1]];

    let yMin = Infinity, yMax = -Infinity;
    for (const p of src) { if (p[1] < yMin) yMin = p[1]; if (p[1] > yMax) yMax = p[1]; }
    if (yMax - yMin < 1e-9) {
      const d = Math.max(1, Math.abs(yMax) * 0.05);
      yMin -= d; yMax += d;
    }
    const yStep = niceStep(yMax - yMin, Math.max(2, Math.floor(ph / 26)));
    yMin = Math.floor(yMin / yStep) * yStep;
    yMax = Math.ceil(yMax / yStep) * yStep;
    if (opt.nonNegative && yMin < 0) yMin = 0;

    const X = (x) => padL + (x - xMin) / (xMax - xMin) * pw;
    const Y = (y) => padT + (1 - (y - yMin) / (yMax - yMin)) * ph;

    // Сетка и подписи по y.
    ctx.lineWidth = 1;
    ctx.textAlign = 'right';
    ctx.textBaseline = 'middle';
    const yDigits = yStep < 1 ? Math.min(3, Math.ceil(-Math.log10(yStep))) : 0;
    for (let y = yMin; y <= yMax + yStep * 1e-6; y += yStep) {
      const py = Math.round(Y(y)) + 0.5;
      ctx.strokeStyle = GRID;
      ctx.beginPath(); ctx.moveTo(padL, py); ctx.lineTo(w - padR, py); ctx.stroke();
      ctx.fillStyle = AXIS;
      ctx.fillText(fmtNum(y, yDigits), padL - 5, py);
    }

    // Подписи по x.
    const steps = opt.xMode === 'game' ? GAME_STEPS : REAL_STEPS;
    const want = Math.max(2, Math.floor(pw / 78));
    const xStep = steps.find((s) => (xMax - xMin) / s <= want) || steps[steps.length - 1];
    ctx.textAlign = 'center';
    ctx.textBaseline = 'top';
    // Для реального времени выравниваем деления по местному времени.
    const tz = opt.xMode === 'game' ? 0 : -new Date().getTimezoneOffset() * 60e3;
    for (let x = Math.ceil((xMin + tz) / xStep) * xStep - tz; x <= xMax; x += xStep) {
      const px = Math.round(X(x)) + 0.5;
      ctx.strokeStyle = GRID;
      ctx.beginPath(); ctx.moveTo(px, padT); ctx.lineTo(px, padT + ph); ctx.stroke();
      ctx.fillStyle = AXIS;
      const label = opt.xMode === 'game' ? fmtGame(x) : fmtReal(x, xStep);
      ctx.fillText(label, clampLabel(px, ctx.measureText(label).width, padL, w - padR), padT + ph + 4);
    }

    // Рамка осей.
    ctx.strokeStyle = AXIS;
    ctx.beginPath();
    ctx.moveTo(padL + 0.5, padT); ctx.lineTo(padL + 0.5, padT + ph + 0.5); ctx.lineTo(w - padR, padT + ph + 0.5);
    ctx.stroke();

    // Линия (с разрывами там, где данных долго не было) и заливка под ней.
    ctx.save();
    ctx.beginPath();
    ctx.rect(padL, padT - 2, pw + 2, ph + 4);
    ctx.clip();
    const color = opt.color || '#7fd18b';
    const gap = isNum(opt.gap) ? opt.gap : Infinity;
    // Прореживание: не больше ~2 точек на пиксель.
    const stride = Math.max(1, Math.floor(src.length / (pw * 2)));
    const segs = [];
    let cur = [];
    for (let i = 0; i < src.length; i += stride) {
      const p = src[i];
      if (cur.length && p[0] - cur[cur.length - 1][0] > gap) { segs.push(cur); cur = []; }
      cur.push(p);
    }
    const last = src[src.length - 1];
    if (cur.length && cur[cur.length - 1] !== last) cur.push(last);
    if (cur.length) segs.push(cur);

    for (const s of segs) {
      if (s.length > 1) {
        ctx.beginPath();
        ctx.moveTo(X(s[0][0]), Y(s[0][1]));
        for (let i = 1; i < s.length; i++) ctx.lineTo(X(s[i][0]), Y(s[i][1]));
        ctx.lineTo(X(s[s.length - 1][0]), padT + ph);
        ctx.lineTo(X(s[0][0]), padT + ph);
        ctx.closePath();
        ctx.fillStyle = hexA(color, 0.12);
        ctx.fill();
        ctx.beginPath();
        ctx.moveTo(X(s[0][0]), Y(s[0][1]));
        for (let i = 1; i < s.length; i++) ctx.lineTo(X(s[i][0]), Y(s[i][1]));
        ctx.strokeStyle = color;
        ctx.lineWidth = 1.6;
        ctx.lineJoin = 'round';
        ctx.stroke();
      }
    }
    ctx.restore();

    // Текущее значение — точка на конце линии.
    ctx.fillStyle = color;
    ctx.beginPath();
    ctx.arc(X(last[0]), Y(last[1]), 3, 0, Math.PI * 2);
    ctx.fill();
  }

  function clampLabel(px, tw, lo, hi) {
    return Math.max(lo + tw / 2, Math.min(hi - tw / 2, px));
  }

  function hexA(hex, a) {
    const m = /^#([0-9a-f]{6})$/i.exec(hex);
    if (!m) return hex;
    const n = parseInt(m[1], 16);
    return `rgba(${n >> 16}, ${(n >> 8) & 255}, ${n & 255}, ${a})`;
  }

  global.TwinCharts = { drawChart, fmtGame, fmtNum };
})(window);
