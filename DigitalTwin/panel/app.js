// Панель цифрового двойника «Деревня»: опрос API, шапка, команды, маршруты, графики, журнал, отчёт.
// API — относительные пути «api/…» (работает и под демо-сервером, и под API Gateway Yandex Cloud);
// базу можно переопределить параметром ?api=https://host/path, ключ доступа — ?token=… (заголовок X-Twin-Token).
'use strict';

(function () {
  const $ = (id) => document.getElementById(id);
  const isNum = (v) => typeof v === 'number' && Number.isFinite(v);
  const params = new URLSearchParams(location.search);

  // ---------------------------------------------------------------------------------------------
  // Подключение к API
  // ---------------------------------------------------------------------------------------------
  const API_BASE = (() => {
    const a = params.get('api');
    return a ? a.replace(/\/+$/, '') + '/api/' : 'api/';
  })();

  const TOKEN_KEY = 'villageTwin.token';
  let token = '';
  try {
    if (params.has('token')) {
      token = params.get('token') || '';
      if (token) localStorage.setItem(TOKEN_KEY, token); else localStorage.removeItem(TOKEN_KEY);
    } else {
      token = localStorage.getItem(TOKEN_KEY) || '';
    }
  } catch (_) {
    token = params.get('token') || '';
  }

  class ApiError extends Error {
    constructor(message, status) {
      super(message);
      this.status = status;
    }
  }

  async function api(path, opts) {
    const o = opts || {};
    const ctl = new AbortController();
    const timer = setTimeout(() => ctl.abort(), o.timeout || 6000);
    const headers = {};
    if (o.body !== undefined) headers['Content-Type'] = 'application/json';
    if (token) headers['X-Twin-Token'] = token;
    try {
      let r;
      try {
        r = await fetch(API_BASE + path, {
          method: o.method || 'GET',
          headers,
          body: o.body !== undefined ? JSON.stringify(o.body) : undefined,
          signal: ctl.signal,
          cache: 'no-store',
        });
      } catch (e) {
        throw new ApiError(e && e.name === 'AbortError' ? 'нет ответа от сервера' : 'сервер недоступен', 0);
      }
      let data = null;
      try { data = await r.json(); } catch (_) { data = null; }
      if (!r.ok || !data || data.ok === false) {
        const msg = (data && (data.error || data.message)) || `HTTP ${r.status}`;
        throw new ApiError(msg, r.status || 0);
      }
      return data;
    } finally {
      clearTimeout(timer);
    }
  }

  // ---------------------------------------------------------------------------------------------
  // Состояние панели
  // ---------------------------------------------------------------------------------------------
  const S = {
    mode: null,
    state: null,
    snap: {},
    snapKey: null,
    map: null,
    mapJson: '',
    history: [],
    lastHistT: 0,
    net: { ok: null, fails: 0, error: '', retryAt: 0 },
    lastCmd: null, // последняя команда, отправленная из этой панели: {id, title}
    route: {
      tab: 'draw',
      drawing: false,
      draft: [],
      plan: null,
      rect: null,
      rectStart: null,
      picking: false,
      sent: [], // [{vehicle, points, cmdId, applied, idx}] — по одному на машину
    },
    seenEvents: new Set(),
  };

  const SPEEDS = ['пауза', '×1', '×3', '×10'];
  const TASKS = { drive: 'Ехать', plough: 'Пахать', sow: 'Сеять', harvest: 'Убирать' };
  const STATUS = { pending: 'ожидает', applied: 'применена', failed: 'ошибка', expired: 'просрочена' };
  const LATENCY_LIMIT_MS = 2000;

  const esc = (v) => String(v == null ? '' : v).replace(/[&<>"']/g, (c) => (
    { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

  // Перерисовка DOM только при изменении содержимого — не сбивает скролл и выделение.
  function setHTML(el, html) {
    if (el._html !== html) {
      el._html = html;
      el.innerHTML = html;
    }
  }

  function fmt(v, digits, unit) {
    if (!isNum(v)) return '—';
    const s = v.toLocaleString('ru-RU', { minimumFractionDigits: digits, maximumFractionDigits: digits });
    return unit ? `${s} ${unit}` : s;
  }

  function vehicleName(id) {
    const v = (S.snap.vehicles || []).find((x) => x && String(x.id) === String(id));
    return v && v.name ? v.name : id;
  }

  function cmdTitle(c) {
    if (!c) return '';
    switch (c.type) {
      case 'setSpeed': return `Скорость: ${SPEEDS[c.value] || c.value}`;
      case 'train': return 'Вызвать поезд';
      case 'an2': return 'Вылет Ан-2';
      case 'route': {
        const pts = Array.isArray(c.points) ? (Array.isArray(c.points[0]) ? c.points.length : Math.floor(c.points.length / 2)) : 0;
        return `Маршрут: ${vehicleName(c.vehicle)} — ${TASKS[c.task] || c.task || ''}, ${pts} точ.`;
      }
      default: return c.type;
    }
  }

  // ---------------------------------------------------------------------------------------------
  // Карта
  // ---------------------------------------------------------------------------------------------
  const mapView = new window.TwinMap.MapView($('map'));
  window.twinMap = mapView; // для отладки из консоли браузера
  const tooltip = $('tooltip');

  mapView.onHover = (hit, px, py) => {
    if (!hit) { tooltip.hidden = true; return; }
    const d = hit.data || {};
    const rows = [];
    let title = '';
    if (hit.kind === 'vehicle') {
      title = `${esc(d.name || d.id)} <span class="muted">${esc(d.id)}</span>`;
      rows.push(['Статус', d.status || '—']);
      rows.push(['Скорость', isNum(d.speed) ? `${fmt(d.speed, 1)} м/с (${fmt(d.speed * 3.6, 0)} км/ч)` : '—']);
      rows.push(['Двигатель', d.engine === true ? 'работает' : d.engine === false ? 'заглушен' : '—']);
      if (isNum(d.blockedS) && d.blockedS > 0) rows.push(['Стоит в помехе', `${fmt(d.blockedS, 0)} с`]);
      rows.push(['Маршруты', d.isRoutable ? 'принимает' : 'нет']);
    } else if (hit.kind === 'train') {
      title = 'Поезд';
      rows.push(['Статус', d.status || '—']);
      rows.push(['Скорость', isNum(d.speedKmh) ? `${fmt(d.speedKmh, 0)} км/ч` : '—']);
    } else {
      title = 'Ан-2';
      rows.push(['Фаза', d.phase || d.status || '—']);
      rows.push(['Высота', isNum(d.alt) ? `${fmt(d.alt, 0)} м` : '—']);
      rows.push(['Скорость', isNum(d.speed) ? `${fmt(d.speed, 0)} м/с` : '—']);
      rows.push(['Опрыскивание', d.spraying ? 'да' : 'нет']);
    }
    rows.push(['Координаты', `x ${fmt(hit.x, 0)}, z ${fmt(hit.z, 0)}`]);
    tooltip.innerHTML = `<b>${title}</b>` + rows.map((r) => `<div class="tt-row">${esc(r[0])}: <span>${esc(r[1])}</span></div>`).join('');
    tooltip.hidden = false;
    const wrap = $('mapWrap');
    const tw = tooltip.offsetWidth, th = tooltip.offsetHeight;
    let x = px + 14, y = py + 14;
    if (x + tw > wrap.clientWidth - 6) x = px - tw - 14;
    if (y + th > wrap.clientHeight - 6) y = py - th - 14;
    tooltip.style.left = Math.max(4, x) + 'px';
    tooltip.style.top = Math.max(4, y) + 'px';
  };

  $('fitBtn').addEventListener('click', () => mapView.fit());

  // На узком экране легенда свёрнута, чтобы не закрывать карту.
  if (window.innerWidth < 1280) $('legend').open = false;

  // Слои: чекбоксы легенды, состояние сохраняется между перезагрузками.
  const LAYERS_KEY = 'villageTwin.layers';
  try {
    const saved = JSON.parse(localStorage.getItem(LAYERS_KEY) || '{}');
    Object.keys(saved).forEach((k) => { if (k in mapView.layers) mapView.layers[k] = !!saved[k]; });
  } catch (_) { /* нет сохранённых слоёв */ }
  document.querySelectorAll('#legend input[data-layer]').forEach((cb) => {
    cb.checked = mapView.layers[cb.dataset.layer] !== false;
    cb.addEventListener('change', () => {
      mapView.layers[cb.dataset.layer] = cb.checked;
      try { localStorage.setItem(LAYERS_KEY, JSON.stringify(mapView.layers)); } catch (_) { /* приватный режим */ }
    });
  });

  // ---------------------------------------------------------------------------------------------
  // Шапка
  // ---------------------------------------------------------------------------------------------
  function renderMode() {
    const el = $('mode');
    const m = S.mode || '—';
    el.textContent = m === 'demo' ? 'demo · локальный' : m === 'cloud' ? 'cloud · Yandex Cloud' : m;
    el.className = 'badge' + (m === 'demo' ? ' demo' : m === 'cloud' ? ' cloud' : '');
  }

  function renderClock(snap) {
    const c = snap.clock;
    if (!c) { $('clock').textContent = '—'; return; }
    let t = c.text;
    if (!t && isNum(c.hour)) {
      const h = ((c.hour % 24) + 24) % 24;
      t = `${String(Math.floor(h)).padStart(2, '0')}:${String(Math.floor((h % 1) * 60)).padStart(2, '0')}`;
    }
    const parts = [];
    if (c.day != null) parts.push(`День ${c.day}`);
    if (t) parts.push(t);
    const sp = isNum(c.speedIndex) ? SPEEDS[c.speedIndex] : isNum(c.speed) ? (c.speed === 0 ? 'пауза' : `×${c.speed}`) : null;
    if (sp) parts.push(sp);
    if (c.night === true) parts.push('ночь');
    $('clock').textContent = parts.join(' · ') || '—';
  }

  function renderLink() {
    const el = $('link'), txt = $('linkText');
    const st = S.state;
    if (S.net.ok === false) {
      el.className = 'link off';
      const left = Math.max(0, Math.ceil((S.net.retryAt - Date.now()) / 1000));
      txt.textContent = `сервер недоступен${S.net.error && S.net.error !== 'сервер недоступен' ? ': ' + S.net.error : ''}${left ? ` · повтор через ${left} с` : ''}`;
      return;
    }
    if (!st) { el.className = 'link wait'; txt.textContent = 'подключение…'; return; }
    if (st.ageMs == null) { el.className = 'link wait'; txt.textContent = 'сцена ещё не подключалась'; return; }
    const age = (st.ageMs / 1000).toFixed(1).replace('.', ',');
    if (st.online) { el.className = 'link on'; txt.textContent = `сцена онлайн · ${age} с назад`; }
    else { el.className = 'link off'; txt.textContent = `сцена офлайн · нет данных ${Math.round(st.ageMs / 1000)} с`; }
  }

  function renderLatency(st, snap) {
    const ack = st.lastAck;
    const linkLat = snap.link && isNum(snap.link.lastCommandLatencyMs) ? snap.link.lastCommandLatencyMs : null;
    const lat = ack && isNum(ack.latencyMs) ? ack.latencyMs : linkLat;
    const badge = $('latencyBadge');
    if (!isNum(lat)) {
      $('latency').textContent = 'команд ещё не было';
      badge.hidden = true;
      return;
    }
    const TYPE_RU = { setSpeed: 'скорость', train: 'поезд', an2: 'Ан-2', route: 'маршрут' };
    const who = ack ? `#${ack.id} ${TYPE_RU[ack.type] || ack.type || ''}`.trim() : 'последняя';
    $('latency').textContent = `${who}: ${fmt(lat, 0)} мс`;
    badge.hidden = false;
    const good = lat < LATENCY_LIMIT_MS;
    badge.className = 'ok-badge ' + (good ? 'good' : 'bad');
    badge.textContent = good ? '✓ < 2 с' : '✗ ≥ 2 с';
    $('latencyBox').title = 'Задержка «нажатие в панели → команда применена в сцене» (по clientSentAt). ' +
      'Критерий приёмки PRD: меньше 2 с.' + (linkLat != null ? ` По данным сцены: ${linkLat} мс.` : '');
  }

  // ---------------------------------------------------------------------------------------------
  // Опрос состояния
  // ---------------------------------------------------------------------------------------------
  function netOk() {
    S.net.ok = true;
    S.net.fails = 0;
    S.net.error = '';
  }

  function netFail(e) {
    S.net.ok = false;
    S.net.fails += 1;
    S.net.error = e && e.message ? e.message : 'сервер недоступен';
  }

  async function pollState() {
    let delay = 500;
    try {
      const st = await api('state', { timeout: 4000 });
      netOk();
      applyState(st);
    } catch (e) {
      netFail(e);
      delay = Math.min(5000, 500 * Math.pow(2, Math.min(S.net.fails, 4)));
      S.net.retryAt = Date.now() + delay;
    }
    renderLink();
    setTimeout(pollState, delay);
  }

  function applyState(st) {
    S.state = st;
    const snap = st.snapshot && typeof st.snapshot === 'object' ? st.snapshot : {};
    S.snap = snap;
    if (st.mode && !S.mode) { S.mode = st.mode; renderMode(); }

    // Новый снимок — по seq, а если его нет — по времени приёма на сервере.
    const receivedAt = isNum(st.serverTime) && isNum(st.ageMs) ? Math.round((st.serverTime - st.ageMs) / 100) : null;
    const key = snap.seq != null ? 'seq' + snap.seq + ':' + receivedAt : 'r' + receivedAt;
    if (key !== S.snapKey) {
      S.snapKey = key;
      mapView.setSnapshot(snap);
      renderJournal(snap);
      renderScene(snap);
      renderVehicles(snap);
    }
    renderClock(snap);
    renderLatency(st, snap);
    renderAlerts(st.alerts);
    renderCommands(st.commands);
    renderControls(snap);
  }

  // ---------------------------------------------------------------------------------------------
  // Команды
  // ---------------------------------------------------------------------------------------------
  function setCmdStatus(text, cls) {
    const el = $('cmdStatus');
    el.textContent = text;
    el.className = 'cmd-status' + (cls ? ' ' + cls : '');
  }

  async function sendCommand(payload) {
    const body = Object.assign({}, payload, { clientSentAt: Date.now(), source: 'panel' });
    const title = cmdTitle(body);
    setCmdStatus(`Отправка: ${title}…`, 'pending');
    try {
      const r = await api('commands', { method: 'POST', body });
      const c = r.command || {};
      S.lastCmd = { id: c.id, title };
      setCmdStatus(`#${c.id} ${title} — ждём сцену…`, 'pending');
      return c;
    } catch (e) {
      setCmdStatus(`Не отправлено: ${e.message}`, 'err');
      return null;
    }
  }

  document.querySelectorAll('#speedGroup [data-speed]').forEach((b) => {
    b.addEventListener('click', () => sendCommand({ type: 'setSpeed', value: Number(b.dataset.speed) }));
  });
  $('trainBtn').addEventListener('click', () => sendCommand({ type: 'train' }));
  $('an2Btn').addEventListener('click', () => sendCommand({ type: 'an2' }));

  function renderControls(snap) {
    const an = snap.an2;
    const btn = $('an2Btn');
    btn.disabled = !!an && an.available === false;
    btn.title = an ? (an.available === false ? `Ан-2 недоступен: ${an.status || an.phase || 'в полёте'}` : 'Ан-2 на стоянке — можно вылетать')
      : 'Сцена не сообщила состояние Ан-2';
    const si = snap.clock && isNum(snap.clock.speedIndex) ? snap.clock.speedIndex : null;
    document.querySelectorAll('#speedGroup [data-speed]').forEach((b) => {
      b.classList.toggle('active', si !== null && Number(b.dataset.speed) === si);
    });
    const tr = snap.train;
    $('trainBtn').title = tr && tr.status ? `Поезд: ${tr.status}` : '';
  }

  function renderCommands(cmds) {
    const list = Array.isArray(cmds) ? cmds.slice().reverse() : [];
    if (!list.length) {
      setHTML($('cmdList'), '<li class="muted">команд ещё не было</li>');
    } else {
      setHTML($('cmdList'), list.map((c) => {
        const ack = c.ack || {};
        const lat = isNum(ack.latencyMs) ? ack.latencyMs : null;
        const latHtml = lat != null ? ` <span class="${lat < LATENCY_LIMIT_MS ? 'lat-good' : 'lat-bad'}">${fmt(lat, 0)} мс</span>` : '';
        const src = c.source && c.source !== 'panel' ? ` <span class="muted">(${esc(c.source)})</span>` : '';
        const msg = ack.message ? `<span class="msg">${esc(ack.message)}</span>` : '';
        return `<li><span class="id">#${esc(c.id)}</span><span>${esc(cmdTitle(c))}${src}</span>` +
          `<span><span class="st st-${esc(c.status)}">${esc(STATUS[c.status] || c.status)}</span>${latHtml}</span>${msg}</li>`;
      }).join(''));
    }

    // Итог последней команды из этой панели.
    if (S.lastCmd && S.lastCmd.id != null) {
      const c = list.find((x) => x.id === S.lastCmd.id);
      if (c && c.status !== 'pending') {
        const lat = c.ack && isNum(c.ack.latencyMs) ? ` за ${fmt(c.ack.latencyMs, 0)} мс` : '';
        const msg = c.ack && c.ack.message ? ` (${c.ack.message})` : '';
        if (c.status === 'applied') setCmdStatus(`#${c.id} ${S.lastCmd.title} — применена${lat}${msg}`, 'ok');
        else setCmdStatus(`#${c.id} ${S.lastCmd.title} — ${STATUS[c.status] || c.status}${msg}`, 'err');
        S.lastCmd = null;
      }
    }

    // После перезагрузки страницы восстанавливаем последние маршруты машин из списка команд сервера.
    if (!S.route.restored) {
      S.route.restored = true;
      const seen = new Set(S.route.sent.map((s) => s.vehicle));
      list.forEach((c) => {
        if (c.type !== 'route' || !c.vehicle || seen.has(c.vehicle) || !Array.isArray(c.points)) return;
        if (c.status !== 'applied' && c.status !== 'pending') return;
        seen.add(c.vehicle);
        const pts = [];
        for (let i = 0; i + 1 < c.points.length; i += 2) pts.push([c.points[i], c.points[i + 1]]);
        if (pts.length > 1) setSent(c.vehicle, pts, c.id, true);
      });
    }

    // Отправленный маршрут убираем, если сцена его отвергла или команда просрочена.
    S.route.sent.slice().forEach((sent) => {
      const c = list.find((x) => x.id === sent.cmdId);
      if (c && (c.status === 'failed' || c.status === 'expired')) {
        setRouteMsg(`Маршрут #${c.id} не принят: ${(c.ack && c.ack.message) || STATUS[c.status]}`, 'err');
        clearSent(sent.vehicle);
      } else if (c && c.status === 'applied' && !sent.applied) {
        sent.applied = true;
        renderSent();
      }
    });
  }

  // ---------------------------------------------------------------------------------------------
  // Алерты, журнал, сцена
  // ---------------------------------------------------------------------------------------------
  function renderAlerts(alerts) {
    const list = Array.isArray(alerts) ? alerts : [];
    const errs = list.filter((a) => a && a.level === 'error').length;
    const cnt = $('alertsCount');
    cnt.textContent = list.length ? String(list.length) : '';
    cnt.className = 'count' + (errs ? ' err' : list.length ? ' warn' : '');
    const sorted = list.slice().sort((a, b) => (a.level === 'error' ? 0 : 1) - (b.level === 'error' ? 0 : 1));
    setHTML($('alerts'), sorted.length
      ? sorted.map((a) => `<li class="${a.level === 'error' ? 'error' : 'warn'}">${esc(a.text || a.code)}</li>`).join('')
      : '<li class="okmsg">Всё в норме</li>');
  }

  function renderJournal(snap) {
    const ev = Array.isArray(snap.events) ? snap.events.filter((e) => e && typeof e === 'object') : [];
    if (!ev.length) { setHTML($('journal'), '<li class="muted">событий нет</li>'); return; }
    const first = S.seenEvents.size === 0;
    const keys = new Set();
    const html = ev.slice().reverse().map((e, i) => {
      const k = `${e.time}|${e.text}|${e.x}|${e.z}`;
      keys.add(k);
      const fresh = !first && !S.seenEvents.has(k);
      const go = isNum(e.x) && isNum(e.z) && (e.x !== 0 || e.z !== 0)
        ? `<button type="button" class="go" data-x="${e.x}" data-z="${e.z}" title="Показать на карте">на карте</button>` : '<span></span>';
      return `<li${fresh ? ' class="new"' : ''} data-i="${i}"><span class="time">${esc(e.time || '')}</span><span>${esc(e.text || '')}</span>${go}</li>`;
    }).join('');
    S.seenEvents = keys;
    setHTML($('journal'), html);
  }

  $('journal').addEventListener('click', (e) => {
    const b = e.target.closest('.go');
    if (b) mapView.focus(Number(b.dataset.x), Number(b.dataset.z));
  });

  function compactJson(v) {
    let s;
    try { s = JSON.stringify(v); } catch (_) { s = String(v); }
    if (s === undefined) s = String(v);
    return s.length > 160 ? s.slice(0, 157) + '…' : s;
  }

  function renderScene(snap) {
    const rows = [];
    const add = (k, v) => { if (v != null && v !== '') rows.push([k, v]); };
    const perf = snap.perf || {};
    add('FPS', isNum(perf.fps) ? fmt(perf.fps, 0) : null);
    if (snap.scene) add('Источник', snap.scene);
    const p = snap.people;
    if (p) {
      add('Жители', `всего ${fmt(p.total, 0)}, активны ${fmt(p.active, 0)}, семья ${fmt(p.family, 0)}`);
      if (p.byState && typeof p.byState === 'object') {
        add('Занятия', Object.entries(p.byState).map(([k, v]) => `${k}: ${v}`).join(', '));
      }
    }
    const h = snap.herd;
    if (h) {
      add('Стадо', `на лугу ${fmt(h.onMeadow, 0)}, в загоне ${fmt(h.inPen, 0)}, на дойке ${fmt(h.atMilking, 0)}, в пути ${fmt(h.onRoute, 0)}`);
      if (isNum(h.notMilked)) add('Не подоены', fmt(h.notMilked, 0));
    }
    if (Array.isArray(snap.pens) && snap.pens.length) {
      add('Загоны', snap.pens.filter(Boolean).map((x) => x.label || `${x.title || 'загон'}: ${x.count} / ${x.capacity}`).join('; '));
    }
    const tr = snap.train;
    if (tr) add('Поезд', tr.active ? `${tr.status || 'в пути'}${isNum(tr.speedKmh) ? `, ${fmt(tr.speedKmh, 0)} км/ч` : ''}` : (tr.status || 'нет'));
    const an = snap.an2;
    if (an) add('Ан-2', an.present === false ? 'нет в сцене' : `${an.status || an.phase || '—'}${isNum(an.alt) && an.alt > 0 ? `, ${fmt(an.alt, 0)} м` : ''}${an.available === false ? ' (занят)' : ''}`);
    const env = snap.env;
    if (env && isNum(env.windSpeed)) add('Ветер', `${fmt(env.windSpeed, 1)} м/с`);
    const life = snap.life;
    if (life && typeof life === 'object') {
      add('Жизнь', Object.entries(life).filter(([, v]) => v != null).map(([k, v]) => `${k}: ${typeof v === 'object' ? compactJson(v) : v}`).join(', '));
    }
    const link = snap.link;
    if (link) add('Связь сцены', `применено команд ${fmt(link.commandsApplied, 0)}, последняя #${link.lastCommandId ?? '—'}`);
    const vs = Array.isArray(snap.vehicles) ? snap.vehicles.filter(Boolean) : [];
    if (vs.length) add('Техника', vs.map((v) => `${v.name || v.id}: ${v.status || '—'}`).join('; '));
    const extra = snap.extra;
    const extraRows = extra && typeof extra === 'object' ? Object.entries(extra) : [];
    let html = rows.map(([k, v]) => `<dt>${esc(k)}</dt><dd>${esc(v)}</dd>`).join('');
    html += extraRows.map(([k, v]) => `<dt>${esc(k)}</dt><dd><code>${esc(compactJson(v))}</code></dd>`).join('');
    setHTML($('scene'), html || '<dt>нет данных</dt><dd></dd>');
  }

  // ---------------------------------------------------------------------------------------------
  // Маршрут: выбор машины, рисование, змейка
  // ---------------------------------------------------------------------------------------------
  function setRouteMsg(text, cls) {
    const el = $('routeMsg');
    el.textContent = text || '';
    el.className = 'route-msg' + (cls ? ' ' + cls : '');
  }

  function routableIds(snap) {
    if (Array.isArray(snap.routable)) return snap.routable.filter((x) => x != null).map(String);
    return (Array.isArray(snap.vehicles) ? snap.vehicles : []).filter((v) => v && v.routable === true && v.id != null).map((v) => String(v.id));
  }

  function renderVehicles(snap) {
    const sel = $('vehicleSelect');
    const ids = routableIds(snap);
    const opts = ids.map((id) => {
      const name = vehicleName(id);
      return [id, name !== id ? `${name} (${id})` : id];
    });
    const key = JSON.stringify(opts);
    if (sel._key !== key) {
      sel._key = key;
      const prev = sel.value;
      sel.innerHTML = opts.length ? opts.map(([id, label]) => `<option value="${esc(id)}">${esc(label)}</option>`).join('')
        : '<option value="">—</option>';
      if (ids.includes(prev)) sel.value = prev;
    }
    sel.disabled = !opts.length;
    $('noVehicles').hidden = !!opts.length || !S.state;
    updateRouteButtons();
  }

  function updateRouteButtons() {
    const hasVehicle = !!$('vehicleSelect').value;
    $('draftSend').disabled = !hasVehicle || S.route.draft.length < 2;
    $('draftUndo').disabled = !S.route.draft.length;
    $('draftClear').disabled = !S.route.draft.length;
    $('planSend').disabled = !hasVehicle;
  }

  $('vehicleSelect').addEventListener('change', updateRouteButtons);

  // Вкладки.
  document.querySelectorAll('#routeCard .tab').forEach((t) => {
    t.addEventListener('click', () => {
      S.route.tab = t.dataset.tab;
      document.querySelectorAll('#routeCard .tab').forEach((x) => x.classList.toggle('active', x === t));
      document.querySelectorAll('#routeCard .tab-body').forEach((b) => { b.hidden = b.dataset.body !== S.route.tab; });
      setMapMode('none');
    });
  });

  function setMapMode(mode) {
    S.route.drawing = mode === 'draw';
    S.route.picking = mode === 'rect';
    if (mode !== 'rect') { S.route.rectStart = null; mapView.overlay.rectStart = null; }
    mapView.mode = mode;
    const c = $('map');
    c.classList.toggle('mode-draw', mode === 'draw');
    c.classList.toggle('mode-rect', mode === 'rect');
    $('drawToggle').classList.toggle('active', mode === 'draw');
    $('drawToggle').textContent = mode === 'draw' ? 'Закончить рисование' : 'Рисовать на карте';
    $('rectPick').classList.toggle('active', mode === 'rect');
    renderHint();
  }

  function renderHint() {
    const h = $('mapHint');
    if (S.route.drawing) {
      h.textContent = 'Клик — добавить точку · Backspace или правая кнопка — убрать последнюю · Esc — закончить';
      h.hidden = false;
    } else if (S.route.picking) {
      h.textContent = S.route.rectStart ? 'Кликните противоположный угол прямоугольника · Esc — отмена'
        : 'Кликните первый угол прямоугольника поля · Esc — отмена';
      h.hidden = false;
    } else {
      h.hidden = true;
    }
  }

  // --- рисование ---
  function polyLength(pts) {
    let s = 0;
    for (let i = 1; i < pts.length; i++) s += Math.hypot(pts[i][0] - pts[i - 1][0], pts[i][1] - pts[i - 1][1]);
    return s;
  }

  function renderDraft() {
    mapView.overlay.draft = S.route.draft;
    const n = S.route.draft.length;
    $('draftInfo').textContent = n ? `Точек: ${n} · длина ${fmt(polyLength(S.route.draft), 0)} м` : 'Точек: 0 — нажмите «Рисовать на карте» и кликайте по карте';
    updateRouteButtons();
  }

  function undoPoint() {
    if (S.route.draft.length) { S.route.draft.pop(); renderDraft(); }
  }

  $('drawToggle').addEventListener('click', () => setMapMode(S.route.drawing ? 'none' : 'draw'));
  $('draftUndo').addEventListener('click', undoPoint);
  $('draftClear').addEventListener('click', () => { S.route.draft = []; renderDraft(); });
  $('draftSend').addEventListener('click', async () => {
    const vehicle = $('vehicleSelect').value;
    const pts = S.route.draft.slice();
    if (!vehicle || pts.length < 2) return;
    const c = await sendCommand({ type: 'route', vehicle, task: $('drawTask').value, points: pts });
    if (c) {
      setSent(vehicle, pts, c.id);
      setRouteMsg(`Маршрут #${c.id} отправлен: ${vehicleName(vehicle)}, ${pts.length} точек`, 'ok');
      S.route.draft = [];
      renderDraft();
      setMapMode('none');
    } else {
      setRouteMsg('Маршрут не отправлен — см. статус команды', 'err');
    }
  });

  // --- змейка ---
  const CUSTOM = '__rect__';

  function renderFields() {
    const sel = $('fieldSelect');
    const fields = (S.map && Array.isArray(S.map.fields) ? S.map.fields : []).filter((f) => f && f.id != null);
    const opts = fields.map((f) => [String(f.id), f.name ? String(f.name) : String(f.id)]);
    opts.push([CUSTOM, S.route.rect ? 'Свой прямоугольник (выделен)' : 'Свой прямоугольник на карте']);
    const key = JSON.stringify(opts);
    if (sel._key === key) return;
    sel._key = key;
    const prev = sel.value;
    sel.innerHTML = opts.map(([id, name]) => `<option value="${esc(id)}">${esc(name)}</option>`).join('');
    if (opts.some((o) => o[0] === prev)) sel.value = prev;
    onFieldChange();
  }

  function currentRect() {
    const id = $('fieldSelect').value;
    if (id === CUSTOM) return S.route.rect;
    const f = (S.map && S.map.fields || []).find((x) => x && String(x.id) === id);
    return f || null;
  }

  function onFieldChange() {
    const id = $('fieldSelect').value;
    if (id === CUSTOM) {
      mapView.overlay.selectedField = null;
      mapView.overlay.rect = S.route.rect;
    } else {
      mapView.overlay.rect = null;
      mapView.overlay.selectedField = currentRect();
    }
    renderFormula();
  }

  $('fieldSelect').addEventListener('change', () => {
    onFieldChange();
    if ($('fieldSelect').value === CUSTOM && !S.route.rect) setMapMode('rect');
    else if (S.route.picking) setMapMode('none');
  });
  $('rectPick').addEventListener('click', () => {
    if (S.route.picking) { setMapMode('none'); return; }
    $('fieldSelect').value = CUSTOM;
    onFieldChange();
    setMapMode('rect');
  });

  function planParams() {
    const num = (id, def) => { const v = parseFloat($(id).value); return isNum(v) ? v : def; };
    return {
      width: Math.min(50, Math.max(1, num('pWidth', 12))),
      turnRadius: Math.min(30, Math.max(1, num('pRadius', 4))),
      axis: $('pAxis').value,
      headlandPasses: Math.min(3, Math.max(0, Math.round(num('pPasses', 1)))),
    };
  }

  // Подстановка чисел в формулу для выбранного поля.
  function renderFormula() {
    const r = currentRect();
    const p = planParams();
    const base = 'n = ⌈B / w⌉ проходов (B — ширина поля поперёк проходов, w — ширина захвата), между ними n − 1 разворотов. ' +
      'Если w ≥ 2R — «плоский» разворот (две четверти окружности и прямая), иначе «петля Ω» ' +
      '(три касающиеся дуги, вылет h + R, h = √(4R² − ((w + 2R)/2)²)). ' +
      'Концы проходов отступают от края на вылет разворота, поворотные полосы закрываются кругами по краю.';
    let extra = '';
    if (r && isNum(r.x0) && isNum(r.x1) && isNum(r.z0) && isNum(r.z1)) {
      const dx = Math.abs(r.x1 - r.x0), dz = Math.abs(r.z1 - r.z0);
      const axis = p.axis === 'x' || p.axis === 'z' ? p.axis : (dz >= dx ? 'z' : 'x');
      const B = axis === 'z' ? dx : dz;
      const n = Math.max(1, Math.ceil(B / p.width - 1e-9));
      const kind = p.width >= 2 * p.turnRadius ? 'плоский' : 'петля Ω';
      extra = `<br><b>Сейчас:</b> поле ${fmt(dx, 0)} × ${fmt(dz, 0)} м, проходы вдоль ${axis.toUpperCase()}, ` +
        `B = ${fmt(B, 0)} м, w = ${fmt(p.width, 1)} м → n = ⌈${fmt(B / p.width, 2)}⌉ = <b>${n}</b>, ` +
        `разворотов ${n - 1}, тип: ${kind} (2R = ${fmt(2 * p.turnRadius, 1)} м).`;
    }
    setHTML($('formula'), esc(base) + extra);
  }
  ['pWidth', 'pRadius', 'pAxis', 'pPasses'].forEach((id) => {
    $(id).addEventListener('input', renderFormula);
    $(id).addEventListener('change', renderFormula);
  });

  function planBody() {
    const body = planParams();
    const id = $('fieldSelect').value;
    if (id === CUSTOM) {
      const r = S.route.rect;
      if (!r) throw new Error('Выделите прямоугольник на карте двумя кликами');
      body.rect = { x0: r.x0, z0: r.z0, x1: r.x1, z1: r.z1 };
    } else if (id) {
      body.field = id;
    } else {
      throw new Error('Выберите поле');
    }
    return body;
  }

  function fmtDuration(sec) {
    if (!isNum(sec)) return '—';
    const m = Math.round(sec / 60);
    if (m < 60) return `≈ ${m} мин`;
    return `≈ ${Math.floor(m / 60)} ч ${m % 60} мин`;
  }

  function renderPlan(route) {
    const stats = $('planStats');
    if (!route) { setHTML(stats, ''); mapView.overlay.plan = null; return; }
    mapView.overlay.plan = route.points;
    const cells = [
      ['Проходов', fmt(route.lanes, 0)],
      ['Разворотов', fmt(route.turns, 0)],
      ['Разворот', route.turnKind === 'flat' ? 'плоский' : route.turnKind === 'omega' ? 'петля Ω' : (route.turnKind || '—')],
      ['Длина', isNum(route.lengthM) ? `${fmt(route.lengthM / 1000, 2)} км` : '—'],
      ['Площадь', isNum(route.areaHa) ? `${fmt(route.areaHa, 2)} га` : '—'],
      ['Время при 3 м/с', fmtDuration(route.lengthM / 3)],
      ['Вдоль оси', route.axis ? String(route.axis).toUpperCase() : '—'],
      ['Точек', fmt(Array.isArray(route.points) ? route.points.length : NaN, 0)],
      ['Захват / R', `${fmt(route.width, 1)} / ${fmt(route.turnRadius, 1)} м`],
    ];
    setHTML(stats, cells.map(([k, v]) => `<div><span>${esc(k)}</span><b>${esc(v)}</b></div>`).join(''));
  }

  $('planBtn').addEventListener('click', async () => {
    let body;
    try { body = planBody(); } catch (e) { setRouteMsg(e.message, 'err'); return; }
    setRouteMsg('Расчёт в облаке…');
    const t0 = performance.now();
    try {
      const r = await api('route/plan', { method: 'POST', body });
      S.route.plan = r.route;
      renderPlan(r.route);
      setRouteMsg(`Маршрут рассчитан на сервере за ${fmt(performance.now() - t0, 0)} мс`, 'ok');
    } catch (e) {
      setRouteMsg(`Ошибка расчёта: ${e.message}`, 'err');
    }
  });

  $('planSend').addEventListener('click', async () => {
    const vehicle = $('vehicleSelect').value;
    if (!vehicle) { setRouteMsg('Выберите машину', 'err'); return; }
    let body;
    try { body = planBody(); } catch (e) { setRouteMsg(e.message, 'err'); return; }
    Object.assign(body, { send: true, vehicle, task: $('snakeTask').value, clientSentAt: Date.now(), source: 'panel' });
    setRouteMsg('Расчёт и отправка…');
    try {
      const r = await api('route/plan', { method: 'POST', body });
      S.route.plan = r.route;
      renderPlan(r.route);
      const c = r.command;
      if (c) {
        S.lastCmd = { id: c.id, title: cmdTitle(c) };
        setCmdStatus(`#${c.id} ${S.lastCmd.title} — ждём сцену…`, 'pending');
        setSent(vehicle, r.route.points, c.id);
        setRouteMsg(`Змейка отправлена: ${vehicleName(vehicle)}, команда #${c.id}, ${r.route.points.length} точек`, 'ok');
      }
    } catch (e) {
      setRouteMsg(`Не отправлено: ${e.message}`, 'err');
    }
  });

  $('planClear').addEventListener('click', () => {
    S.route.plan = null;
    renderPlan(null);
    setRouteMsg('');
  });

  // --- отправленный маршрут ---
  // У каждой машины на карте держим последний отправленный ей маршрут.
  function setSent(vehicle, points, cmdId, restored) {
    S.route.sent = S.route.sent.filter((s) => s.vehicle !== vehicle);
    // seek — маршрут восстановлен после перезагрузки: прогресс ищем по ближайшей к машине точке.
    S.route.sent.push({ vehicle, points, cmdId, applied: !!restored, idx: 0, seek: !!restored });
    mapView.overlay.sent = S.route.sent;
    renderSent();
  }

  function clearSent(vehicle) {
    S.route.sent = S.route.sent.filter((s) => s.vehicle !== vehicle);
    mapView.overlay.sent = S.route.sent;
    renderSent();
  }

  function renderSent() {
    const el = $('sentInfo');
    const list = S.route.sent;
    if (!list.length) { el.hidden = true; el.innerHTML = ''; return; }
    el.hidden = false;
    el.innerHTML = list.map((s) => `<div class="sent-row"><span>На карте: #${esc(s.cmdId)} → ${esc(vehicleName(s.vehicle))}, ` +
      `${s.points.length} точек${s.applied ? ' (принят сценой)' : ''}</span>` +
      `<button type="button" class="btn small ghost" data-hide="${esc(s.vehicle)}">Скрыть</button></div>`).join('');
  }

  $('sentInfo').addEventListener('click', (e) => {
    const b = e.target.closest('[data-hide]');
    if (b) clearSent(b.dataset.hide);
  });

  // --- клики по карте ---
  mapView.onClick = (w) => {
    const pt = [Math.round(w.x * 10) / 10, Math.round(w.z * 10) / 10];
    if (S.route.drawing) {
      if (S.route.draft.length >= 2000) { setRouteMsg('Не больше 2000 точек', 'err'); return; }
      S.route.draft.push(pt);
      renderDraft();
    } else if (S.route.picking) {
      if (!S.route.rectStart) {
        S.route.rectStart = { x: pt[0], z: pt[1] };
        mapView.overlay.rectStart = S.route.rectStart;
        renderHint();
      } else {
        const a = S.route.rectStart;
        const r = { id: 'custom', x0: Math.min(a.x, pt[0]), z0: Math.min(a.z, pt[1]), x1: Math.max(a.x, pt[0]), z1: Math.max(a.z, pt[1]) };
        if (r.x1 - r.x0 < 10 || r.z1 - r.z0 < 10) {
          setRouteMsg('Прямоугольник слишком мал (меньше 10 м) — выделите заново', 'err');
          S.route.rectStart = null;
          mapView.overlay.rectStart = null;
          renderHint();
          return;
        }
        S.route.rect = r;
        setMapMode('none');
        $('fieldSelect')._key = null;
        renderFields();
        $('fieldSelect').value = CUSTOM;
        onFieldChange();
        setRouteMsg(`Выделено ${fmt(r.x1 - r.x0, 0)} × ${fmt(r.z1 - r.z0, 0)} м (${fmt((r.x1 - r.x0) * (r.z1 - r.z0) / 1e4, 2)} га) — нажмите «Рассчитать»`, 'ok');
      }
    }
  };
  mapView.onContext = () => { if (S.route.drawing) undoPoint(); };

  document.addEventListener('keydown', (e) => {
    const tag = e.target && e.target.tagName;
    if (tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA') return;
    if (e.key === 'Backspace' && (S.route.drawing || (S.route.tab === 'draw' && S.route.draft.length))) {
      e.preventDefault();
      undoPoint();
    } else if (e.key === 'Escape') {
      setMapMode('none');
    }
  });

  // ---------------------------------------------------------------------------------------------
  // Графики запасов
  // ---------------------------------------------------------------------------------------------
  const CHARTS = {
    grain: { color: '#e0b860', digits: 1 },
    milk: { color: '#e8eef0', digits: 0 },
    eggs: { color: '#f2a65a', digits: 0 },
    fuel: { color: '#6fb4e8', digits: 0 },
  };

  function gameHours(p) {
    return isNum(p.day) && isNum(p.hour) ? (p.day - 1) * 24 + p.hour : null;
  }

  function drawCharts() {
    const mode = $('xMode').value;
    const win = Number($('xWindow').value) || 0;
    const hist = S.history;
    const last = hist[hist.length - 1];
    let xMax, xMin;
    if (mode === 'game') {
      const g = last ? gameHours(last) : null;
      xMax = g;
      // Окно в игровом времени: берём реальные границы окна и переводим в игровые часы.
      if (win && last) {
        const from = hist.find((p) => p.t >= last.t - win);
        xMin = from ? gameHours(from) : undefined;
      }
    } else if (last) {
      xMax = last.t;
      xMin = win ? last.t - win : hist[0].t;
    }
    document.querySelectorAll('#charts canvas[data-chart]').forEach((cv) => {
      const k = cv.dataset.chart;
      const cfg = CHARTS[k];
      const pts = [];
      for (const p of hist) {
        const x = mode === 'game' ? gameHours(p) : p.t;
        if (isNum(x) && isNum(p[k])) pts.push([x, p[k]]);
      }
      window.TwinCharts.drawChart(cv, {
        points: pts, xMode: mode, xMin: isNum(xMin) ? xMin : undefined, xMax: isNum(xMax) ? xMax : undefined,
        color: cfg.color, gap: mode === 'game' ? 6 : 15000, nonNegative: true,
      });
      const lastV = pts.length ? pts[pts.length - 1][1] : null;
      $('v-' + k).textContent = isNum(lastV) ? fmt(lastV, cfg.digits) : '—';
    });
  }

  $('xMode').addEventListener('change', drawCharts);
  $('xWindow').addEventListener('change', drawCharts);
  if (typeof ResizeObserver !== 'undefined') {
    let pending = false;
    new ResizeObserver(() => {
      if (pending) return;
      pending = true;
      requestAnimationFrame(() => { pending = false; drawCharts(); });
    }).observe($('charts'));
  }

  async function pollHistory() {
    try {
      const limit = S.lastHistT ? 2000 : 7200;
      const r = await api(`history?since=${S.lastHistT}&limit=${limit}`);
      const pts = Array.isArray(r.points) ? r.points.filter((p) => p && isNum(p.t)) : [];
      if (pts.length) {
        // Сервер перезапустился — история начинается заново.
        if (S.history.length && pts[0].t < S.history[S.history.length - 1].t) S.history = [];
        S.history.push(...pts);
        if (S.history.length > 7200) S.history.splice(0, S.history.length - 7200);
        S.lastHistT = S.history[S.history.length - 1].t;
        drawCharts();
      }
    } catch (_) {
      // Состояние связи показывает опрос /state.
    }
    setTimeout(pollHistory, S.net.ok === false ? 6000 : 2000);
  }

  // ---------------------------------------------------------------------------------------------
  // Отчёт, карта, health
  // ---------------------------------------------------------------------------------------------
  async function pollReport() {
    try {
      const r = await api('report');
      const days = Array.isArray(r.days) ? r.days.slice().reverse() : [];
      setHTML($('report'), days.length ? days.map((d) => `<tr><td>${esc(d.day)}</td><td>${fmt(d.milkLiters, 1)}</td>` +
        `<td>${fmt(d.grainShippedTons, 1)}</td><td>${fmt(d.fuelUsedLiters, 1)}</td><td>${fmt(d.eggs, 0)}</td></tr>`).join('')
        : '<tr><td colspan="5" class="muted">нет данных</td></tr>');
    } catch (_) { /* повторим позже */ }
    setTimeout(pollReport, 10000);
  }

  async function pollMap() {
    let delay = 10000;
    try {
      const m = await api('map');
      const json = JSON.stringify(m);
      if (json !== S.mapJson) {
        S.mapJson = json;
        S.map = m;
        mapView.setMap(m);
        renderFields();
      }
      // Карта сцены приходит один раз; пока карта по умолчанию — проверяем чаще.
      delay = m.source === 'scene' ? 30000 : 5000;
    } catch (_) {
      delay = 6000;
    }
    setTimeout(pollMap, delay);
  }

  async function pollHealth() {
    try {
      const h = await api('health');
      S.mode = h.mode || S.mode;
      renderMode();
      $('mode').title = `Схема ${h.schema || '—'}; long-poll команд: ${h.longPoll ? 'да' : 'нет'}`;
    } catch (_) {
      setTimeout(pollHealth, 5000);
    }
  }

  // ---------------------------------------------------------------------------------------------
  // Настройки: ключ доступа
  // ---------------------------------------------------------------------------------------------
  $('apiBase').textContent = new URL(API_BASE, location.href).href;
  $('tokenInput').value = token;
  $('settingsForm').addEventListener('submit', (e) => {
    e.preventDefault();
    token = $('tokenInput').value.trim();
    try { if (token) localStorage.setItem(TOKEN_KEY, token); else localStorage.removeItem(TOKEN_KEY); } catch (_) { /* приватный режим */ }
    pollHealth();
  });
  $('tokenClear').addEventListener('click', () => {
    token = '';
    $('tokenInput').value = '';
    try { localStorage.removeItem(TOKEN_KEY); } catch (_) { /* приватный режим */ }
  });

  // ---------------------------------------------------------------------------------------------
  // Старт
  // ---------------------------------------------------------------------------------------------
  renderMode();
  renderDraft();
  renderFields();
  renderFormula();
  pollHealth();
  pollMap();
  pollState();
  pollHistory();
  pollReport();
  // Ось реального времени и счётчик «повтор через N с» обновляем и без новых данных.
  setInterval(() => { if (S.net.ok === false) renderLink(); }, 1000);
})();
