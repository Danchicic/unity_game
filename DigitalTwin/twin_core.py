"""
Ядро цифрового двойника фермы «Деревня»: общая логика облачных функций и локального демо-сервера.

Один и тот же модуль работает:
  * в демо-режиме (demo_server.py, чистая стандартная библиотека, хранилище в памяти, long-poll команд);
  * в Yandex Cloud Functions (cloud/index.py, хранилище — Object Storage, команды — частый опрос).

Только стандартная библиотека Python 3.8+. Хранилище передаётся снаружи (интерфейс Store ниже),
поэтому обработчики не знают, где лежат данные.

Схема телеметрии и API — в README.md (раздел «Схема данных»).
"""

import json
import math
import re
import threading
import time

SCHEMA = "village-twin/1"

# Сколько хранить: история 1 Гц × 2 часа, команды — последние 200, живут 30 с (старые не исполняются
# при переподключении сцены — иначе после перезапуска Unity она повторила бы вчерашний «вызвать поезд»).
HISTORY_CAP = 7200
COMMANDS_CAP = 200
COMMAND_TTL_MS = 30_000
TELEMETRY_STALE_MS = 5_000
MAX_LONG_POLL_S = 25.0

# Пороги алертов (PRD: «топливо < 10 %, элеватор заполнен на 90 %, корова не подоена»).
FUEL_CAPACITY_L = 1800.0
ELEVATOR_CAPACITY_T = 600.0
MILKING_NEED_LOW = 15.0  # потребность «Дойка» (100 — только что подоена, убывает 100/12 в игровой час)

COMMAND_TYPE_RE = re.compile(r"^[A-Za-z][A-Za-z0-9_.-]{0,31}$")
VEHICLE_ID_RE = re.compile(r"^[A-Za-z0-9_.-]{1,32}$")


def now_ms():
    return int(time.time() * 1000)


# ---------------------------------------------------------------------------------------------------------
# Карта по умолчанию (мировые координаты Unity: мир = локальные + 768). Сцена присылает свою карту
# (POST /api/map), эта нужна, чтобы панель и планировщик работали ещё до подключения Unity.
# ---------------------------------------------------------------------------------------------------------

def _w(x, z):
    return [x + 768.0, z + 768.0]


def _rect(rid, name, x0, z0, x1, z1, kind):
    a, b = _w(x0, z0), _w(x1, z1)
    return {"id": rid, "name": name, "kind": kind, "x0": a[0], "z0": a[1], "x1": b[0], "z1": b[1]}


def _river():
    pts = []
    for i in range(0, 65):
        x = -768.0 + i * 24.0
        z = -270.0 + 35.0 * math.sin(x / 170.0) + 15.0 * math.sin(x / 57.0 + 1.0)
        pts.append(_w(x, z))
    return pts


DEFAULT_MAP = {
    "schema": SCHEMA,
    "source": "default",
    "bounds": {"x0": 0.0, "z0": 0.0, "x1": 1536.0, "z1": 1536.0},
    "fields": [
        _rect("west", "Западное поле", -520, -150, -310, 90, "field"),
        _rect("north", "Северное поле", -150, 300, 80, 480, "field"),
        _rect("northeast", "Северо-восточное поле", 330, 300, 520, 470, "field"),
        _rect("south", "Южное поле", -250, -470, -30, -340, "field"),
    ],
    "areas": [
        _rect("meadow", "Луг", -300, -235, 300, -165, "meadow"),
        _rect("airstrip", "Взлётка", 60, -400, 660, -370, "airstrip"),
        _rect("construction", "Стройка", -310, -95, -250, -20, "construction"),
        _rect("center", "Центр", 60, -25, 170, 25, "center"),
        _rect("dairy", "Молочная ферма", -270, 110, -100, 240, "farm"),
        _rect("livestock", "Скотный двор", -90, 110, 30, 240, "farm"),
        _rect("machine", "Машинный двор", 60, 110, 150, 200, "farm"),
        _rect("grain", "Ток и элеватор", 170, 150, 300, 258, "farm"),
    ],
    "roads": [
        {"width": 8, "points": [_w(-240, 0), _w(400, 0), _w(540, 0)]},
        {"width": 7, "points": [_w(-240, -110), _w(50, -110), _w(50, 0)]},
        {"width": 7, "points": [_w(-240, 100), _w(-240, -110)]},
        {"width": 7, "points": [_w(-240, 100), _w(260, 100)]},
        {"width": 7, "points": [_w(260, 0), _w(260, 245)]},
        {"width": 6, "points": [_w(400, 0), _w(400, 330)]},
        {"width": 6, "points": [_w(40, 100), _w(40, 300)]},
        {"width": 6, "points": [_w(-240, 0), _w(-310, 0)]},
        {"width": 6, "points": [_w(0, -110), _w(0, -385), _w(60, -385)]},
    ],
    "rail": [_w(100, 262), _w(768, 262)],
    "river": _river(),
    "pond": {"x": 120 + 768.0, "z": -195 + 768.0, "r": 22.0},
}


# ---------------------------------------------------------------------------------------------------------
# Хранилище
# ---------------------------------------------------------------------------------------------------------

class Store:
    """Интерфейс хранилища: JSON-значения по ключу. Реализации — MemoryStore (демо) и S3Store (облако)."""

    long_poll = False

    def load(self, key, default):
        raise NotImplementedError

    def save(self, key, value):
        raise NotImplementedError

    def lock(self):
        """Контекст-менеджер на чтение-изменение-запись (в памяти — мьютекс; в облаке — без блокировки)."""
        return _NullLock()

    def notify(self):
        """Появилась новая команда — разбудить ждущий long-poll."""

    def wait(self, predicate, timeout_s):
        """Ждать, пока predicate() не станет истинным (только демо). Облако отвечает сразу."""
        return predicate()


class _NullLock:
    def __enter__(self):
        return self

    def __exit__(self, *exc):
        return False


class MemoryStore(Store):
    """Хранилище в памяти процесса для демо-сервера: всё живёт до остановки сервера."""

    long_poll = True

    def __init__(self):
        self._data = {}
        self._cond = threading.Condition(threading.RLock())

    def load(self, key, default):
        with self._cond:
            return self._data.get(key, default)

    def save(self, key, value):
        with self._cond:
            self._data[key] = value

    def lock(self):
        return self._cond

    def notify(self):
        with self._cond:
            self._cond.notify_all()

    def wait(self, predicate, timeout_s):
        deadline = time.monotonic() + timeout_s
        with self._cond:
            while True:
                result = predicate()
                left = deadline - time.monotonic()
                if result or left <= 0:
                    return result
                self._cond.wait(left)


# ---------------------------------------------------------------------------------------------------------
# Планирование маршрута: змейка (челнок) по прямоугольному полю
# ---------------------------------------------------------------------------------------------------------

def _arc(cx, cz, r, a0, a1, step_deg=15.0):
    """Точки дуги окружности (центр, радиус) от угла a0 до a1 (рад), шаг не больше step_deg."""
    n = max(2, int(math.ceil(abs(a1 - a0) / math.radians(step_deg))) + 1)
    return [[cx + r * math.cos(a0 + (a1 - a0) * i / (n - 1)), cz + r * math.sin(a0 + (a1 - a0) * i / (n - 1))]
            for i in range(n)]


def turn_points(d, r):
    """
    Разворот между соседними проходами в ЛОКАЛЬНОЙ системе: старт (0,0) с курсом +y, финиш (d,0) с курсом −y.
    Возвращает (точки, вылет за конец прохода по y).

    • d ≥ 2r — «плоский» разворот: четверть окружности, прямая d − 2r, четверть окружности; вылет r.
    • d < 2r — «петля Ω» (трактор не может развернуться в полосу уже 2r): малая дуга от поля (центр C1 = (−r, 0)),
      большая дуга (центр C2) и малая дуга к финишу (центр C3 = (d + r, 0)). Окружности касаются:
      |C1C2| = |C2C3| = 2r ⇒ C2 = (d/2, h), h = √((2r)² − ((d + 2r)/2)²); точки касания — середины C1C2 и C2C3;
      φ = atan2(h, d/2 + r) — угол первой дуги; вылет h + r.
    """
    if d >= 2 * r:
        pts = _arc(r, 0.0, r, math.pi, math.pi / 2)              # по часовой: курс +y → +x
        pts += _arc(d - r, 0.0, r, math.pi / 2, 0.0)[1:]           # прямая между дугами — отрезок между точками
        return pts, r
    half = (d + 2 * r) / 2.0
    h = math.sqrt(max(0.0, (2 * r) ** 2 - half * half))
    phi = math.atan2(h, half)
    c1, c2, c3 = (-r, 0.0), (d / 2.0, h), (d + r, 0.0)
    pts = _arc(c1[0], c1[1], r, 0.0, phi)                          # против часовой (влево, от соседнего прохода)
    pts += _arc(c2[0], c2[1], r, math.pi + phi, -phi)[1:]          # по часовой, большая дуга π + 2φ
    pts += _arc(c3[0], c3[1], r, math.pi - phi, math.pi)[1:]       # против часовой, выход на курс −y
    return pts, h + r


def plan_snake(rect, width=6.0, turn_radius=4.0, axis="auto", headland_passes=1, start="near"):
    """
    Маршрут обработки прямоугольного поля «змейкой» (задача покрытия полосами шириной захвата w).

    Проходы идут вдоль оси axis ("x", "z" или "auto" — вдоль длинной стороны: меньше разворотов).
    Поперёк — n = ⌈B / w⌉ проходов на расстоянии w (B — ширина поля поперёк проходов), оси проходов
    c_i = b0 + w/2 + i·w (последняя прижата к краю). Концы проходов отступают от краёв на вылет разворота e,
    чтобы разворот поместился внутри поля; эти «поворотные полосы» обрабатываются в конце headland_passes
    кругами по периметру (отступ w/2, w/2 + w, …).

    Возвращает словарь: points [[x, z], …] (мировые x, z), lanes, turns, lengthM, areaHa, turnKind.
    """
    x0, x1 = sorted((float(rect["x0"]), float(rect["x1"])))
    z0, z1 = sorted((float(rect["z0"]), float(rect["z1"])))
    w = max(1.0, float(width))
    r = max(1.0, float(turn_radius))
    if axis not in ("x", "z"):
        axis = "z" if (z1 - z0) >= (x1 - x0) else "x"

    # Работаем в системе (u — поперёк проходов, v — вдоль), потом возвращаем в (x, z).
    if axis == "z":
        u0, u1, v0, v1 = x0, x1, z0, z1
        to_world = lambda u, v: [u, v]
    else:
        u0, u1, v0, v1 = z0, z1, x0, x1
        to_world = lambda u, v: [v, u]

    across = u1 - u0
    n = max(1, int(math.ceil(across / w - 1e-9)))
    lanes = [min(u0 + w / 2 + i * w, u1 - w / 2) for i in range(n)]
    _, excursion = turn_points(w, r)
    e = min(excursion + 1.0, (v1 - v0) / 3.0)   # вылет разворота + 1 м запаса, но поле не короче 3e
    va, vb = v0 + e, v1 - e

    pts_uv = []
    turns = 0
    for i, u in enumerate(lanes):
        up = (i % 2 == 0)
        a, b = (va, vb) if up else (vb, va)
        if not pts_uv:
            pts_uv.append([u, a])
        pts_uv.append([u, b])
        if i + 1 < n:
            d = lanes[i + 1] - u
            local, _ = turn_points(d, r)
            # Локальная система разворота: ось x — к следующему проходу (+u), ось y — по ходу (±v).
            sy = 1.0 if up else -1.0
            for lx, ly in local[1:]:
                pts_uv.append([u + lx, b + sy * ly])
            turns += 1

    # Круги по периметру (поворотные полосы): отступ k·w + w/2 от края, обход против часовой.
    for k in range(max(0, int(headland_passes))):
        m = w / 2 + k * w
        if u1 - u0 <= 2 * m or v1 - v0 <= 2 * m:
            break
        corners = [[u0 + m, v0 + m], [u1 - m, v0 + m], [u1 - m, v1 - m], [u0 + m, v1 - m]]
        # Начинаем круг с угла, ближайшего к концу змейки, — без лишнего перегона через всё поле.
        last = pts_uv[-1]
        s = min(range(4), key=lambda j: math.hypot(corners[j][0] - last[0], corners[j][1] - last[1]))
        pts_uv.extend(corners[(s + j) % 4] for j in range(5))

    points = [to_world(u, v) for u, v in pts_uv]
    if start == "far":
        points.reverse()
    points = [[round(p[0], 2), round(p[1], 2)] for p in points]
    length = sum(math.hypot(b[0] - a[0], b[1] - a[1]) for a, b in zip(points, points[1:]))
    return {
        "points": points,
        "lanes": n,
        "turns": turns,
        "axis": axis,
        "width": w,
        "turnRadius": r,
        "turnKind": "flat" if w >= 2 * r else "omega",
        "lengthM": round(length, 1),
        "areaHa": round((x1 - x0) * (z1 - z0) / 10_000.0, 2),
    }


# ---------------------------------------------------------------------------------------------------------
# Аналитика: алерты и суточный отчёт («облачные вычисления» PRD)
# ---------------------------------------------------------------------------------------------------------

def compute_alerts(snap, age_ms):
    alerts = []
    if age_ms is None:
        alerts.append({"level": "warn", "code": "no-scene", "text": "Сцена ещё не присылала телеметрию"})
        return alerts
    if age_ms > TELEMETRY_STALE_MS:
        alerts.append({"level": "error", "code": "stale", "text": f"Нет телеметрии {age_ms / 1000:.0f} с — сцена офлайн"})
    stock = snap.get("stock") or {}
    fuel = stock.get("fuelLiters")
    if isinstance(fuel, (int, float)) and fuel < 0.1 * FUEL_CAPACITY_L:
        alerts.append({"level": "error", "code": "fuel", "text": f"Топливо {fuel:.0f} л — меньше 10 % ёмкости"})
    grain = stock.get("grainTons")
    if isinstance(grain, (int, float)) and grain >= 0.9 * ELEVATOR_CAPACITY_T:
        alerts.append({"level": "warn", "code": "elevator",
                       "text": f"Элеватор заполнен на {grain / ELEVATOR_CAPACITY_T * 100:.0f} % — вызовите поезд"})
    herd = snap.get("herd") or {}
    nm = herd.get("notMilked")
    if isinstance(nm, int) and nm > 0:
        alerts.append({"level": "warn", "code": "milking", "text": f"Не подоено коров: {nm}"})
    for v in snap.get("vehicles") or []:
        if v.get("blockedS", 0) > 30:
            alerts.append({"level": "warn", "code": "blocked", "text": f"{v.get('name', 'Машина')} стоит в помехе {v['blockedS']:.0f} с"})
    life = snap.get("life") or {}
    err = life.get("trainStopErrorCm")
    if isinstance(err, (int, float)) and err > 30:
        alerts.append({"level": "warn", "code": "train", "text": f"Поезд встал с ошибкой {err:.0f} см (> 30 см)"})
    return alerts


def history_point(snap, received_at):
    clock = snap.get("clock") or {}
    stock = snap.get("stock") or {}
    herd = snap.get("herd") or {}
    train = snap.get("train") or {}
    people = snap.get("people") or {}
    return {
        "t": received_at,
        "day": clock.get("day"),
        "hour": clock.get("hour"),
        "grain": stock.get("grainTons"),
        "milk": stock.get("milkLiters"),
        "eggs": stock.get("eggs"),
        "fuel": stock.get("fuelLiters"),
        "meadow": herd.get("onMeadow"),
        "pen": herd.get("inPen"),
        "agents": people.get("active"),
        "trainKmh": train.get("speedKmh") if train.get("active") else 0,
        "fps": (snap.get("perf") or {}).get("fps"),
    }


def daily_report(history):
    """Суточный отчёт по истории: удой (сумма приростов молока), отгружено зерна, расход топлива, яйца."""
    days = {}
    prev = None
    for p in history:
        d = p.get("day")
        if d is None:
            continue
        rep = days.setdefault(d, {"day": d, "milkLiters": 0.0, "grainShippedTons": 0.0, "fuelUsedLiters": 0.0,
                                  "eggs": 0, "samples": 0})
        rep["samples"] += 1
        if prev is not None and prev.get("day") is not None:
            for key, out, sign in (("milk", "milkLiters", 1), ("grain", "grainShippedTons", -1),
                                   ("fuel", "fuelUsedLiters", -1), ("eggs", "eggs", 1)):
                a, b = prev.get(key), p.get(key)
                if isinstance(a, (int, float)) and isinstance(b, (int, float)):
                    delta = (b - a) * sign
                    if delta > 0:
                        rep[out] += delta
        prev = p
    out = []
    for d in sorted(days):
        r = days[d]
        out.append({k: (round(v, 1) if isinstance(v, float) else v) for k, v in r.items()})
    return out


# ---------------------------------------------------------------------------------------------------------
# Обработчики HTTP (общие для облака и демо)
# ---------------------------------------------------------------------------------------------------------

class HttpError(Exception):
    def __init__(self, status, message):
        super().__init__(message)
        self.status = status
        self.message = message


def _num(v, name, lo=None, hi=None):
    if isinstance(v, bool) or not isinstance(v, (int, float)) or not math.isfinite(v):
        raise HttpError(400, f"Поле {name} должно быть числом")
    if (lo is not None and v < lo) or (hi is not None and v > hi):
        raise HttpError(400, f"Поле {name} вне диапазона [{lo}; {hi}]")
    return v


class TwinCore:
    """Маршрутизатор API. handle(...) → (status, payload: dict)."""

    def __init__(self, store, mode="demo"):
        self.store = store
        self.mode = mode

    # ---- вход ----
    def handle(self, method, path, query, body):
        method = method.upper()
        path = "/" + path.strip("/")
        if path.startswith("/api/"):
            path = path[4:]
        try:
            data = None
            if method == "POST":
                if body:
                    try:
                        data = json.loads(body if isinstance(body, str) else body.decode("utf-8"))
                    except (ValueError, UnicodeDecodeError):
                        raise HttpError(400, "Тело запроса — не JSON")
                if not isinstance(data, dict):
                    raise HttpError(400, "Ожидается JSON-объект")
            route = (method, path)
            if route == ("GET", "/health"):
                return 200, self.health()
            if route == ("POST", "/telemetry"):
                return 200, self.post_telemetry(data)
            if route == ("GET", "/state"):
                return 200, self.get_state()
            if route == ("GET", "/history"):
                return 200, self.get_history(query)
            if route == ("GET", "/map"):
                return 200, self.store.load("map", DEFAULT_MAP)
            if route == ("POST", "/map"):
                return 200, self.post_map(data)
            if route == ("POST", "/commands"):
                return 200, self.post_command(data)
            if route == ("GET", "/commands"):
                return 200, self.get_commands(query)
            if route == ("POST", "/ack"):
                return 200, self.post_ack(data)
            if route == ("POST", "/route/plan"):
                return 200, self.plan_route(data)
            if route == ("GET", "/report"):
                return 200, {"days": daily_report(self.store.load("history", []))}
            raise HttpError(404, f"Нет такого метода: {method} {path}")
        except HttpError as e:
            return e.status, {"ok": False, "error": e.message}

    # ---- методы ----
    def health(self):
        return {"ok": True, "schema": SCHEMA, "mode": self.mode, "serverTime": now_ms(),
                "longPoll": self.store.long_poll}

    def post_telemetry(self, snap):
        if snap.get("schema") != SCHEMA:
            raise HttpError(400, f"Ожидается schema = {SCHEMA}")
        t = now_ms()
        with self.store.lock():
            hist = self.store.load("history", [])
            hist.append(history_point(snap, t))
            if len(hist) > HISTORY_CAP:
                del hist[: len(hist) - HISTORY_CAP]
            self.store.save("history", hist)
            self.store.save("state", {"receivedAt": t, "snapshot": snap})
            pending = sum(1 for c in self._live_commands() if c["status"] == "pending")
        has_map = self.store.load("map", DEFAULT_MAP).get("source") == "scene"
        return {"ok": True, "serverTime": t, "needMap": not has_map, "pending": pending}

    def post_map(self, m):
        if not isinstance(m.get("fields"), list):
            raise HttpError(400, "В карте нет fields")
        m = dict(m)
        m["source"] = "scene"
        m["schema"] = SCHEMA
        self.store.save("map", m)
        return {"ok": True}

    def get_state(self):
        t = now_ms()
        st = self.store.load("state", None)
        age = t - st["receivedAt"] if st else None
        snap = st["snapshot"] if st else {}
        cmds = self.store.load("commands", [])
        return {
            "ok": True,
            "serverTime": t,
            "mode": self.mode,
            "online": age is not None and age <= TELEMETRY_STALE_MS,
            "ageMs": age,
            "snapshot": snap,
            "alerts": compute_alerts(snap, age),
            "commands": cmds[-20:],
            "lastAck": self.store.load("lastAck", None),
        }

    def get_history(self, query):
        hist = self.store.load("history", [])
        since = int(_q(query, "since", 0))
        limit = int(min(max(_q(query, "limit", 600), 1), HISTORY_CAP))
        pts = [p for p in hist if p["t"] > since][-limit:]
        return {"ok": True, "points": pts}

    def _live_commands(self):
        """Команды, у которых истёк срок, помечаются expired (вызывать под lock)."""
        cmds = self.store.load("commands", [])
        t = now_ms()
        changed = False
        for c in cmds:
            if c["status"] == "pending" and t - c["createdAt"] > COMMAND_TTL_MS:
                c["status"] = "expired"
                changed = True
        if changed:
            self.store.save("commands", cmds)
        return cmds

    def post_command(self, data):
        ctype = data.get("type")
        if not isinstance(ctype, str) or not COMMAND_TYPE_RE.match(ctype):
            raise HttpError(400, "Неверный type команды")
        cmd = {"type": ctype}
        if ctype == "setSpeed":
            cmd["value"] = int(_num(data.get("value"), "value", 0, 3))
        elif ctype == "route":
            vid = data.get("vehicle")
            if not isinstance(vid, str) or not VEHICLE_ID_RE.match(vid):
                raise HttpError(400, "Неверный vehicle")
            pts = data.get("points")
            if not isinstance(pts, list) or not 2 <= len(pts) <= 2000:
                raise HttpError(400, "points: от 2 до 2000 точек [x, z]")
            flat = []
            for p in pts:
                if not isinstance(p, (list, tuple)) or len(p) < 2:
                    raise HttpError(400, "Точка маршрута — [x, z]")
                flat += [round(_num(p[0], "x", -10_000, 10_000), 2), round(_num(p[1], "z", -10_000, 10_000), 2)]
            cmd["vehicle"] = vid
            cmd["task"] = str(data.get("task") or "drive")[:24]
            cmd["points"] = flat
        elif ctype in ("train", "an2"):
            pass
        else:
            # Расширения (ворота, свет в доме, погода…) — сцена регистрирует обработчик TwinCommands.Register.
            # value — число, arg — строка: так их без потерь читает JsonUtility на стороне Unity.
            if "value" in data:
                cmd["value"] = _num(data["value"], "value")
            if "arg" in data:
                cmd["arg"] = str(data["arg"])[:200]
        client = data.get("clientSentAt")
        if isinstance(client, (int, float)) and not isinstance(client, bool):
            cmd["clientSentAt"] = int(client)
        if isinstance(data.get("source"), str):
            cmd["source"] = data["source"][:24]
        with self.store.lock():
            cmds = self._live_commands()
            next_id = self.store.load("nextCommandId", 1)
            cmd.update({"id": next_id, "createdAt": now_ms(), "status": "pending"})
            cmds.append(cmd)
            if len(cmds) > COMMANDS_CAP:
                del cmds[: len(cmds) - COMMANDS_CAP]
            self.store.save("commands", cmds)
            self.store.save("nextCommandId", next_id + 1)
        self.store.notify()
        return {"ok": True, "command": cmd}

    def get_commands(self, query):
        after = int(_q(query, "after", 0))
        wait = float(_q(query, "wait", 0))
        wait = min(max(wait, 0.0), MAX_LONG_POLL_S) if self.store.long_poll else 0.0

        def pending():
            with self.store.lock():
                live = self._live_commands()
            # after больше последнего id — сервер перезапустился, а сцена помнит старые номера: отдаём всё живое.
            last_id = live[-1]["id"] if live else 0
            floor = after if after <= last_id else 0
            return [c for c in live if c["status"] == "pending" and c["id"] > floor]

        cmds = self.store.wait(pending, wait) if wait > 0 else pending()
        last_id = self.store.load("nextCommandId", 1) - 1
        return {"ok": True, "serverTime": now_ms(), "lastId": last_id, "commands": cmds or []}

    def post_ack(self, data):
        cid = data.get("id")
        if not isinstance(cid, int):
            raise HttpError(400, "Нужен id команды")
        ok = bool(data.get("ok"))
        ack = {
            "id": cid,
            "ok": ok,
            "message": str(data.get("message") or "")[:300],
            "appliedAt": data.get("appliedAt"),
            "latencyMs": data.get("latencyMs"),
            "receivedAt": now_ms(),
        }
        with self.store.lock():
            cmds = self.store.load("commands", [])
            found = None
            for c in cmds:
                if c["id"] == cid:
                    c["status"] = "applied" if ok else "failed"
                    c["ack"] = ack
                    found = c
            self.store.save("commands", cmds)
            if found is not None:
                ack["type"] = found["type"]
                self.store.save("lastAck", ack)
        return {"ok": True, "known": found is not None}

    def plan_route(self, data):
        rect = data.get("rect")
        field_id = data.get("field")
        if rect is None:
            m = self.store.load("map", DEFAULT_MAP)
            rect = next((f for f in m.get("fields", []) if f.get("id") == field_id), None)
            if rect is None:
                raise HttpError(404, f"Нет поля {field_id!r}")
        for k in ("x0", "z0", "x1", "z1"):
            _num(rect.get(k), "rect." + k, -10_000, 10_000)
        width = _num(data.get("width", 6.0), "width", 1.0, 50.0)
        radius = _num(data.get("turnRadius", 4.0), "turnRadius", 1.0, 30.0)
        passes = int(_num(data.get("headlandPasses", 1), "headlandPasses", 0, 5))
        route = plan_snake(rect, width, radius, data.get("axis", "auto"), passes, data.get("start", "near"))
        if len(route["points"]) > 2000:
            raise HttpError(400, "Слишком много точек — увеличьте ширину захвата")
        out = {"ok": True, "route": route, "field": rect.get("id") or "custom"}
        if data.get("send"):
            cmd = {"type": "route", "vehicle": data.get("vehicle"), "task": data.get("task") or "plough",
                   "points": route["points"], "source": "planner"}
            if "clientSentAt" in data:
                cmd["clientSentAt"] = data["clientSentAt"]
            out["command"] = self.post_command(cmd)["command"]
        return out


def _q(query, name, default):
    v = (query or {}).get(name)
    if isinstance(v, list):
        v = v[0] if v else None
    if v is None or v == "":
        return default
    try:
        return float(v)
    except ValueError:
        raise HttpError(400, f"Параметр {name} должен быть числом")
