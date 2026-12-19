"""
Облачная часть цифрового двойника — Yandex Cloud Functions (среда python312).

Точки входа (одна функция, разные обработчики — см. deploy.sh):
  * index.handler        — HTTP API за API Gateway (тот же набор /api/…, что у демо-сервера);
  * index.timer_handler  — триггер-таймер: суточный отчёт и алерты в Object Storage (report.json);
  * index.iot_handler    — триггер Yandex IoT Core: телеметрия по MQTT (топик $devices/<id>/events/farm/telemetry).

Логика — общий модуль twin_core.py (тот же файл, что у демо-сервера; deploy.sh кладёт его в архив).
Хранилище — бакет Object Storage (S3 API, boto3): ключи twin/state.json, twin/history.json, twin/commands.json …
Long-poll в функции не используется (оплата за время выполнения) — сцена опрашивает команды каждые 0,4 с.

Переменные окружения:
  TWIN_BUCKET   — имя бакета (обязательно);
  TWIN_PREFIX   — префикс ключей (по умолчанию twin/);
  TWIN_TOKEN    — если задан, все запросы /api/* (кроме health) требуют заголовок X-Twin-Token;
  AWS_ACCESS_KEY_ID / AWS_SECRET_ACCESS_KEY — статический ключ сервисного аккаунта (из Lockbox, см. deploy.sh).
"""

import base64
import json
import os

import boto3
from botocore.exceptions import ClientError

from twin_core import Store, TwinCore, daily_report, compute_alerts, now_ms

S3_ENDPOINT = os.environ.get("S3_ENDPOINT", "https://storage.yandexcloud.net")


class S3Store(Store):
    """JSON-объекты в Object Storage. Без блокировок: для учебного двойника гонки «панель ↔ сцена» допустимы."""

    long_poll = False

    def __init__(self, bucket, prefix="twin/"):
        self.bucket = bucket
        self.prefix = prefix
        self.s3 = boto3.client("s3", endpoint_url=S3_ENDPOINT, region_name="ru-central1")
        self._cache = {}

    def load(self, key, default):
        if key in self._cache:
            return self._cache[key]
        try:
            obj = self.s3.get_object(Bucket=self.bucket, Key=self.prefix + key + ".json")
            value = json.loads(obj["Body"].read().decode("utf-8"))
        except ClientError as e:
            if e.response.get("Error", {}).get("Code") in ("NoSuchKey", "404"):
                value = default
            else:
                raise
        self._cache[key] = value
        return value

    def save(self, key, value):
        self._cache[key] = value
        self.s3.put_object(Bucket=self.bucket, Key=self.prefix + key + ".json",
                           Body=json.dumps(value, ensure_ascii=False, separators=(",", ":")).encode("utf-8"),
                           ContentType="application/json")


def _store():
    # Новый объект на вызов: кэш живёт только в пределах запроса (экземпляр функции переиспользуется).
    return S3Store(os.environ["TWIN_BUCKET"], os.environ.get("TWIN_PREFIX", "twin/"))


CORS = {
    "Access-Control-Allow-Origin": "*",
    "Access-Control-Allow-Headers": "Content-Type, X-Twin-Token",
    "Access-Control-Allow-Methods": "GET, POST, OPTIONS",
    "Cache-Control": "no-store",
}


def _response(status, payload):
    headers = dict(CORS)
    headers["Content-Type"] = "application/json; charset=utf-8"
    return {"statusCode": status, "headers": headers, "isBase64Encoded": False,
            "body": json.dumps(payload, ensure_ascii=False, separators=(",", ":"))}


def handler(event, context):
    """HTTP-запрос от API Gateway (расширение cloud_functions, payload 0.1) или прямой вызов функции."""
    method = event.get("httpMethod", "GET")
    if method == "OPTIONS":
        return {"statusCode": 204, "headers": CORS, "body": ""}
    # API Gateway кладёт исходный путь в url (с query) или в params.proxy; при прямом вызове — ?path=/api/…
    path = (event.get("params") or {}).get("proxy") or event.get("url") or event.get("path") or ""
    path = path.split("?", 1)[0]
    query = event.get("multiValueQueryStringParameters") or {}
    if not path or path == "/":
        path = (event.get("queryStringParameters") or {}).get("path", "/api/health")
    if not path.startswith("/"):
        path = "/" + path
    if not path.startswith("/api/"):
        path = "/api" + path

    token = os.environ.get("TWIN_TOKEN")
    if token and path != "/api/health":
        headers = {k.lower(): v for k, v in (event.get("headers") or {}).items()}
        if headers.get("x-twin-token") != token:
            return _response(401, {"ok": False, "error": "Нужен заголовок X-Twin-Token"})

    body = event.get("body") or ""
    if event.get("isBase64Encoded") and body:
        body = base64.b64decode(body).decode("utf-8")
    status, payload = TwinCore(_store(), mode="cloud").handle(method, path, query, body)
    return _response(status, payload)


def timer_handler(event, context):
    """Триггер-таймер (например, раз в 10 минут): суточный отчёт и алерты — «облачные вычисления по расписанию»."""
    store = _store()
    hist = store.load("history", [])
    st = store.load("state", None)
    age = now_ms() - st["receivedAt"] if st else None
    report = {"generatedAt": now_ms(), "days": daily_report(hist),
              "alerts": compute_alerts(st["snapshot"] if st else {}, age)}
    store.save("report", report)
    return {"statusCode": 200, "body": json.dumps({"ok": True, "days": len(report["days"])})}


def iot_handler(event, context):
    """
    Триггер Yandex IoT Core: сцена (или шлюз) публикует ту же телеметрию village-twin/1 по MQTT
    в топик $devices/<deviceId>/events/farm/telemetry — функция кладёт её в хранилище, как POST /api/telemetry.
    """
    core = TwinCore(_store(), mode="cloud")
    accepted = 0
    for msg in event.get("messages", []):
        details = msg.get("details") or {}
        payload = details.get("payload") or ""
        try:
            body = base64.b64decode(payload).decode("utf-8")
        except (ValueError, UnicodeDecodeError):
            continue
        topic = details.get("mqtt_topic", "")
        path = "/api/map" if topic.endswith("/farm/map") else "/api/telemetry"
        status, _ = core.handle("POST", path, {}, body)
        accepted += status == 200
    return {"statusCode": 200, "body": json.dumps({"ok": True, "accepted": accepted})}
