#!/usr/bin/env python3
"""
Имитатор сцены Unity для проверки сервера и панели без редактора (только стандартная библиотека).

    python3 tools/simulate_scene.py --url http://127.0.0.1:8765 [--seconds 60]

Шлёт карту и телеметрию 1 Гц той же схемы village-twin/1, что TwinClient, держит long-poll команд,
исполняет их «понарошку» (маршрут — трактор едет по точкам 6 м/с) и подтверждает /api/ack с латентностью.
"""

import argparse
import json
import math
import random
import sys
import threading
import time
import urllib.error
import urllib.request

SCHEMA = "village-twin/1"


def call(base, method, path, payload=None, timeout=5.0):
    data = json.dumps(payload).encode("utf-8") if payload is not None else None
    req = urllib.request.Request(base + path, data=data, method=method,
                                 headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read().decode("utf-8"))


class FakeScene:
    def __init__(self):
        self.lock = threading.Lock()
        self.hours = 9.5
        self.speed_index = 1
        self.stock = {"grainTons": 520.0, "milkLiters": 0.0, "eggs": 0, "fuelLiters": 1800.0}
        self.vehicles = {
            "mtz-1": {"name": "МТЗ-82", "x": 808.0, "z": 1060.0, "heading": 0.0, "speed": 0.0, "route": [], "status": "Стоит"},
            "k700-1": {"name": "К-700", "x": 1168.0, "z": 900.0, "heading": 90.0, "speed": 0.0, "route": [], "status": "Стоит"},
            "zil": {"name": "ЗИЛ-130", "x": 900.0, "z": 768.0, "heading": 90.0, "speed": 7.0, "route": [], "status": "Едет к току"},
        }
        self.train = {"active": False, "x": 1500.0, "z": 1030.0, "speedKmh": 0.0, "status": "нет поезда"}
        self.an2 = {"phase": "Parked", "x": 798.0, "z": 360.0, "alt": 0.0, "speed": 0.0, "t": 0.0}
        self.cows = [[600 + random.uniform(-60, 60), 568 + random.uniform(-25, 25), 0] for _ in range(24)]
        self.events = []
        self.seq = 0
        self.last_cmd = 0
        self.latency = None
        self.applied = 0

    def log(self, text, x=0.0, z=0.0):
        h = self.hours % 24
        self.events.append({"time": f"{int(h):02d}:{int(h % 1 * 60):02d}", "text": text, "x": x, "z": z})
        self.events = self.events[-40:]

    def step(self, dt):
        k = [0, 1, 3, 10][self.speed_index]
        sim = dt * k
        with self.lock:
            self.hours += sim / 60.0
            self.stock["milkLiters"] += sim * 0.05
            self.stock["fuelLiters"] = max(0.0, self.stock["fuelLiters"] - sim * 0.02)
            for vid, v in self.vehicles.items():
                if v["route"]:
                    tx, tz = v["route"][0]
                    dx, dz = tx - v["x"], tz - v["z"]
                    d = math.hypot(dx, dz)
                    move = 6.0 * sim
                    if d <= move:
                        v["x"], v["z"] = tx, tz
                        v["route"].pop(0)
                        if not v["route"]:
                            v["speed"] = 0.0
                            v["status"] = "Маршрут выполнен"
                            self.log(f"{v['name']}: маршрут выполнен", v["x"], v["z"])
                    else:
                        v["x"] += dx / d * move
                        v["z"] += dz / d * move
                        v["heading"] = math.degrees(math.atan2(dx, dz)) % 360
                        v["speed"] = 6.0
                elif vid == "zil":
                    v["x"] = 600 + (v["x"] - 600 + 7 * sim) % 600
            if self.train["active"]:
                self.train["x"] -= 8 * sim
                self.train["speedKmh"] = 29.0
                self.train["status"] = "прибывает, 29 км/ч"
                if self.train["x"] < 1014:
                    self.train.update(active=False, status="нет поезда", speedKmh=0.0, x=1500.0)
                    self.stock["grainTons"] -= 260
                    self.log("Поезд ушёл с зерном", 1014, 1030)
            if self.an2["phase"] != "Parked":
                self.an2["t"] += sim
                t = self.an2["t"]
                self.an2["x"] = 1100 + 300 * math.cos(t / 30)
                self.an2["z"] = 383 + 200 * math.sin(t / 30)
                self.an2["alt"] = min(60.0, t)
                self.an2["speed"] = 45.0
                if t > 190:
                    self.an2.update(phase="Parked", x=798.0, z=360.0, alt=0.0, speed=0.0)
                    self.log("Ан-2 на стоянке", 798, 360)
            for c in self.cows:
                c[0] += random.uniform(-0.3, 0.3) * sim
                c[1] += random.uniform(-0.3, 0.3) * sim

    def apply(self, cmd):
        t = cmd["type"]
        with self.lock:
            if t == "setSpeed":
                self.speed_index = int(cmd["value"])
                return True, f"скорость ×{[0, 1, 3, 10][self.speed_index]}"
            if t == "train":
                self.train["active"] = True
                self.log("Поезд вызван из двойника", 1500, 1030)
                return True, "поезд вызван"
            if t == "an2":
                if self.an2["phase"] != "Parked":
                    return False, "Ан-2 уже в полёте"
                self.an2.update(phase="Airborne", t=0.0)
                self.log("Ан-2 взлетает (команда двойника)", 798, 360)
                return True, "вылет"
            if t == "route":
                v = self.vehicles.get(cmd["vehicle"])
                if v is None:
                    return False, f"нет машины {cmd['vehicle']}"
                p = cmd["points"]
                v["route"] = [[p[i], p[i + 1]] for i in range(0, len(p) - 1, 2)]
                v["status"] = f"Маршрут из двойника ({cmd.get('task')}), {len(v['route'])} точек"
                self.log(f"{v['name']}: маршрут из облака", v["x"], v["z"])
                return True, f"{len(v['route'])} точек"
        return False, f"неизвестная команда {t}"

    def snapshot(self):
        with self.lock:
            self.seq += 1
            h = self.hours % 24
            return {
                "schema": SCHEMA, "seq": self.seq, "sentAt": int(time.time() * 1000), "scene": "simulator",
                "clock": {"day": int(self.hours // 24) + 1, "hour": round(h, 3),
                          "text": f"{int(h):02d}:{int(h % 1 * 60):02d}", "speedIndex": self.speed_index,
                          "speed": [0, 1, 3, 10][self.speed_index], "night": h < 6 or h > 21, "sunElevation": 30.0},
                "env": {"windX": -1.0, "windZ": 0.0, "windSpeed": 4.0},
                "stock": {k: (round(v, 2) if isinstance(v, float) else v) for k, v in self.stock.items()},
                "vehicles": [{"id": vid, "name": v["name"], "x": round(v["x"], 2), "z": round(v["z"], 2),
                              "heading": round(v["heading"], 1), "speed": v["speed"], "engine": v["speed"] > 0,
                              "status": v["status"], "routable": vid in ("mtz-1", "k700-1"), "blockedS": 0}
                             for vid, v in self.vehicles.items()],
                "routable": ["mtz-1", "k700-1"],
                "train": dict((k, v) for k, v in self.train.items()),
                "an2": {"present": True, "available": self.an2["phase"] == "Parked", "phase": self.an2["phase"],
                        "x": round(self.an2["x"], 1), "z": round(self.an2["z"], 1), "alt": self.an2["alt"],
                        "speed": self.an2["speed"], "heading": 0.0, "spraying": False, "status": self.an2["phase"]},
                "herd": {"onMeadow": 24, "inPen": 0, "atMilking": 0, "onRoute": 0, "notMilked": 0,
                         "animals": [[round(c[0], 1), round(c[1], 1), c[2]] for c in self.cows]},
                "pens": [{"label": "Загон КРС: 0 / 40", "title": "Загон КРС", "count": 0, "capacity": 40}],
                "people": {"total": 60, "active": 31, "family": 4, "byState": {"Idle": 20, "Walking": 25, "Acting": 15},
                           "points": [[700 + random.uniform(-100, 300), 768 + random.uniform(-120, 20)] for _ in range(60)]},
                "life": {"stuck": 0, "slides": 0, "actions": 12, "trainStopErrorCm": None},
                "events": list(self.events),
                "link": {"lastCommandId": self.last_cmd, "lastCommandLatencyMs": self.latency, "commandsApplied": self.applied},
                "perf": {"fps": 60.0},
                "extra": {},
            }


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--url", default="http://127.0.0.1:8765")
    ap.add_argument("--seconds", type=float, default=0, help="0 — без ограничения")
    args = ap.parse_args()
    base = args.url.rstrip("/") + "/api"
    scene = FakeScene()
    stop = threading.Event()

    def poll():
        while not stop.is_set():
            try:
                r = call(base, "GET", f"/commands?after={scene.last_cmd}&wait=10", timeout=15)
                for c in r.get("commands", []):
                    ok, msg = scene.apply(c)
                    now = int(time.time() * 1000)
                    lat = now - int(c.get("clientSentAt") or c["createdAt"])
                    scene.last_cmd = max(scene.last_cmd, c["id"])
                    scene.latency = lat
                    scene.applied += 1
                    call(base, "POST", "/ack", {"id": c["id"], "ok": ok, "message": msg, "appliedAt": now, "latencyMs": lat})
                    print(f"команда #{c['id']} {c['type']}: {msg}, латентность {lat} мс")
            except (urllib.error.URLError, OSError, ValueError):
                time.sleep(1.0)

    threading.Thread(target=poll, daemon=True).start()
    t0 = time.time()
    last = time.time()
    try:
        while not args.seconds or time.time() - t0 < args.seconds:
            now = time.time()
            scene.step(now - last)
            last = now
            try:
                r = call(base, "POST", "/telemetry", scene.snapshot())
                if r.get("needMap"):
                    m = call(base, "GET", "/map")
                    m["source"] = "scene"
                    call(base, "POST", "/map", m)
            except (urllib.error.URLError, OSError, ValueError) as e:
                print("нет связи с сервером:", e, file=sys.stderr)
            time.sleep(1.0)
    except KeyboardInterrupt:
        pass
    stop.set()


if __name__ == "__main__":
    main()
