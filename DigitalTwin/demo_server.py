#!/usr/bin/env python3
"""
Демо-режим цифрового двойника: локальный сервер вместо облака (PRD, риск «Облако недоступно на защите»).

Только стандартная библиотека Python 3.8+ — ничего ставить не нужно:
    python3 demo_server.py                  # http://127.0.0.1:8765/  — панель, /api/… — API
    python3 demo_server.py --port 9000 --host 0.0.0.0

Те же обработчики, что у облачной функции (twin_core.TwinCore), но хранилище в памяти и long-poll команд:
сцена держит GET /api/commands?wait=10 открытым, и команда из панели приходит в Unity за миллисекунды.
"""

import argparse
import json
import mimetypes
import os
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlsplit

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from twin_core import MemoryStore, TwinCore  # noqa: E402

PANEL_DIR = os.path.join(os.path.dirname(os.path.abspath(__file__)), "panel")
MAX_BODY = 4 * 1024 * 1024

core = TwinCore(MemoryStore(), mode="demo")


class Handler(BaseHTTPRequestHandler):
    server_version = "VillageTwinDemo/1"
    protocol_version = "HTTP/1.1"
    quiet = False

    # ---- служебное ----
    def _send(self, status, body, content_type, extra=None):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Access-Control-Allow-Headers", "Content-Type, X-Twin-Token")
        self.send_header("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
        self.send_header("Cache-Control", "no-store")
        for k, v in (extra or {}).items():
            self.send_header(k, v)
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(body)

    def _json(self, status, payload):
        body = json.dumps(payload, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        self._send(status, body, "application/json; charset=utf-8")

    def log_message(self, fmt, *args):
        # Телеметрия раз в секунду и long-poll зашумили бы консоль — пишем только ошибки и не-API запросы.
        if self.quiet:
            return
        line = fmt % args
        if '" 200 ' in line and "/api/" in line:
            return
        sys.stderr.write("[двойник] " + line + "\n")

    # ---- методы ----
    def do_OPTIONS(self):
        self._send(204, b"", "text/plain")

    def do_GET(self):
        url = urlsplit(self.path)
        if url.path.startswith("/api/"):
            status, payload = core.handle("GET", url.path, parse_qs(url.query), None)
            return self._json(status, payload)
        self._static(url.path)

    def do_HEAD(self):
        self.do_GET()

    def do_POST(self):
        url = urlsplit(self.path)
        length = int(self.headers.get("Content-Length") or 0)
        if length > MAX_BODY:
            return self._json(413, {"ok": False, "error": "Слишком большое тело запроса"})
        body = self.rfile.read(length) if length > 0 else b""
        if not url.path.startswith("/api/"):
            return self._json(404, {"ok": False, "error": "Нет такого метода"})
        status, payload = core.handle("POST", url.path, parse_qs(url.query), body)
        self._json(status, payload)

    def _static(self, path):
        if path in ("", "/"):
            path = "/index.html"
        rel = os.path.normpath(path.lstrip("/"))
        if rel.startswith("panel" + os.sep):
            rel = rel[len("panel" + os.sep):]
        full = os.path.join(PANEL_DIR, rel)
        if rel.startswith("..") or not os.path.abspath(full).startswith(PANEL_DIR) or not os.path.isfile(full):
            return self._send(404, "Не найдено".encode("utf-8"), "text/plain; charset=utf-8")
        ctype = mimetypes.guess_type(full)[0] or "application/octet-stream"
        if ctype.startswith("text/") or ctype in ("application/javascript", "application/json"):
            ctype += "; charset=utf-8"
        with open(full, "rb") as f:
            self._send(200, f.read(), ctype)


def main():
    ap = argparse.ArgumentParser(description="Демо-сервер цифрового двойника «Деревня»")
    ap.add_argument("--host", default="127.0.0.1", help="адрес (0.0.0.0 — доступ из локальной сети)")
    ap.add_argument("--port", type=int, default=8765)
    ap.add_argument("--quiet", action="store_true", help="не писать журнал запросов")
    args = ap.parse_args()
    Handler.quiet = args.quiet
    mimetypes.add_type("application/javascript", ".js")
    mimetypes.add_type("text/css", ".css")
    try:
        srv = ThreadingHTTPServer((args.host, args.port), Handler)
    except OSError as e:
        sys.exit(f"Порт {args.port} занят ({e.strerror}). Запустите с --port N и укажите тот же адрес "
                 f"в компоненте TwinClient (поле serverUrl) или переменной окружения VILLAGE_TWIN_URL.")
    srv.daemon_threads = True
    print(f"Цифровой двойник (демо-режим): панель http://{args.host}:{args.port}/  API http://{args.host}:{args.port}/api/health")
    print("Остановить — Ctrl+C")
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        srv.server_close()


if __name__ == "__main__":
    main()
