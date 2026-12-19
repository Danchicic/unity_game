# Цифровой двойник фермы «Деревня» (практики 13–16)

Сцена деревни ведёт себя как ферма с датчиками: раз в секунду снимок состояния уходит в «облако», там
считаются алерты, суточный отчёт и маршруты обработки полей, а команды из веб-панели возвращаются в сцену
(скорость времени, поезд, вылет Ан-2, маршрут трактору). Связь двусторонняя — это и отличает двойник от дашборда.

```
 Unity (TwinClient)  ── POST /api/telemetry 1 Гц ──▶  сервер двойника  ◀── GET /api/state 2 Гц ──  веб-панель
                     ◀─ GET /api/commands (long-poll) ─   (демо: demo_server.py   ── POST /api/commands ──▶
                     ── POST /api/ack (латентность) ─▶     облако: Cloud Functions + Object Storage)
```

| Папка / файл | Что это |
|---|---|
| `twin_core.py` | Общая логика: все эндпоинты, хранилище, алерты, отчёт, планировщик «змейки». Один модуль и для облака, и для демо |
| `demo_server.py` | Демо-режим: локальный сервер (только стандартная библиотека Python 3.8+), отдаёт API и панель |
| `panel/` | Веб-панель: статический HTML/CSS/JS без сборки и внешних CDN |
| `cloud/` | Yandex Cloud: функция `index.py`, спецификация API Gateway, `deploy.sh` (yc CLI) |
| `tools/simulate_scene.py` | Имитатор сцены Unity — проверить сервер и панель без редактора |
| Unity: `Assets/Village/Scripts/Runtime/Twin/` | `TwinClient` (сеть, индикатор), `TwinTelemetry` (датчики), `TwinCommands` (исполнение команд), `TwinJson`, `TwinMap` |
| Unity: `Assets/Village/Scripts/Editor/World/TwinBuilder.cs` | Объект «Цифровой двойник» в сцене 01_Village со схемой фермы в мировых координатах |

## Демо-режим (без интернета, для защиты)

```bash
cd "DigitalTwin"
python3 demo_server.py                 # http://127.0.0.1:8765/ — панель, /api/health — API
python3 demo_server.py --port 8780     # если 8765 занят; тот же адрес укажите сцене (ниже)
```

Ничего устанавливать не нужно (ни pip, ни Mosquitto). Затем в Unity — Play в сцене 01_Village: объект
«Жизнь/Цифровой двойник» (компонент `TwinClient`) сам подключится. Индикатор справа вверху: «Двойник: на связи»
и латентность последней команды. Без сервера сцена работает как обычно, в консоли один раз
«Цифровой двойник офлайн…», подключение восстанавливается само.

Адрес сервера для сцены (по убыванию приоритета): переменная окружения `VILLAGE_TWIN_URL`; файл `twin.json`
рядом с папкой Assets (в редакторе) или рядом с `*_Data` (в сборке): `{"url": "http://127.0.0.1:8780", "token": ""}`;
поле `serverUrl` компонента `TwinClient` (по умолчанию `http://127.0.0.1:8765`).

Проверка без Unity: `python3 tools/simulate_scene.py --url http://127.0.0.1:8765` — имитатор шлёт телеметрию
той же схемы и исполняет команды «понарошку».

## Приёмка PRD

1. **Команда доходит до сцены < 2 с.** Панель ставит в команду `clientSentAt` (момент нажатия), сцена при
   применении считает `latencyMs = now − clientSentAt` и отправляет `POST /api/ack`; значение видно в шапке панели
   («латентность … ✓ < 2 с»), в индикаторе сцены, в телеметрии `link.lastCommandLatencyMs` и в консоли Unity:
   `[Village] Двойник: команда #N … латентность M мс (< 2 с)`. В демо-режиме — long-poll, обычно 5–50 мс.
   В облаке — опрос каждые 0,4 с + сеть, ожидаемо 0,3–1 с.
2. **Маршрут из облака исполняется трактором.** Панель → «Змейка по полю» → поле и ширина захвата →
   «Рассчитать» (`POST /api/route/plan`, расчёт на сервере/в функции) → «Отправить трактору» → команда
   `route` → сцена вызывает `TwinBridge.RequestRoute(vehicleId, points, task)`, машина едет по точкам; маршрут
   подсвечен оранжевой линией в сцене и пунктиром на карте панели. Можно и нарисовать маршрут кликами по карте.

## API (одинаковое у демо-сервера и облачной функции)

Все ответы — JSON `{"ok": true, …}` или `{"ok": false, "error": "…"}`. В облаке при заданном `TWIN_TOKEN`
нужен заголовок `X-Twin-Token` (панель: параметр `?token=…`; сцена: `token` в twin.json).

| Метод | Путь | Тело / параметры | Ответ |
|---|---|---|---|
| GET | `/api/health` | — | `schema`, `mode` (demo/cloud), `serverTime`, `longPoll` |
| POST | `/api/telemetry` | снимок схемы `village-twin/1` | `needMap` (сцене прислать карту), `pending` |
| GET | `/api/state` | — | `online`, `ageMs`, `snapshot`, `alerts[]`, `commands[]` (20 последних), `lastAck` |
| GET | `/api/history` | `since` (мс), `limit` | `points[]`: `t, day, hour, grain, milk, eggs, fuel, meadow, pen, agents, trainKmh, fps` |
| GET / POST | `/api/map` | карта фермы | схема полей/зон/дорог (до подключения сцены — встроенная) |
| POST | `/api/commands` | `{type, …, clientSentAt?}` | `command` с `id`, `createdAt`, `status: pending` |
| GET | `/api/commands` | `after` (id), `wait` (с, long-poll ≤ 25; в облаке 0) | `commands[]` (pending, id > after), `lastId` |
| POST | `/api/ack` | `{id, ok, message, appliedAt, latencyMs}` | статус команды → `applied`/`failed` |
| POST | `/api/route/plan` | `{field \| rect{x0,z0,x1,z1}, width, turnRadius, axis, headlandPasses, send?, vehicle?, task?}` | `route{points, lanes, turns, turnKind, lengthM, areaHa}`, при `send` — `command` |
| GET | `/api/report` | — | `days[]`: удой, отгружено зерна, расход топлива, яйца за игровые сутки |

Команды: `setSpeed {value 0..3}` (пауза/×1/×3/×10), `train`, `an2`,
`route {vehicle, task: drive|plough|sow|harvest, points: [[x, z], …]}` (мировые координаты Unity).
Любой другой `type` (`[A-Za-z][\w.-]*`, `value` — число, `arg` — строка) исполняет обработчик, который система
сцены зарегистрировала через `TwinCommands.Register("type", handler)` — так добавляются ворота, свет, погода.
Команда живёт 30 с: старые не исполняются при переподключении сцены.

## Схема телеметрии `village-twin/1`

Координаты — мировые Unity, метры (карта 0…1536 по x и z; панель рисует z вверх). Курс `heading` — градусы
от +z по часовой стрелке к +x. Любое поле может отсутствовать (нет системы в сцене).

```jsonc
{
  "schema": "village-twin/1", "seq": 42, "sentAt": 1734600000000, "scene": "01_Village",
  "clock":  { "day": 1, "hour": 10.25, "text": "10:15", "speedIndex": 1, "speed": 1, "night": false, "sunElevation": 38.2 },
  "env":    { "windX": -1.0, "windZ": 0.0, "windSpeed": 4.0 },                    // farm/env
  "stock":  { "grainTons": 520.0, "milkLiters": 310.5, "eggs": 48, "fuelLiters": 1760.2 },   // farm/storage
  "vehicles": [ { "id": "mtz-1", "name": "Трактор МТЗ-82", "x": 808.2, "z": 1080.4, "heading": 90.0,
                  "speed": 2.4, "engine": true, "status": "Пашет", "routable": true, "blockedS": 0.0 } ],  // farm/vehicle/{id}
  "routable": ["mtz-1", "k700-1"],                                                // TwinBridge.Vehicles
  "train":  { "present": true, "active": true, "speedKmh": 18.0, "status": "прибывает…", "x": 1100.0, "z": 1030.0, "heading": 270.0 },
  "an2":    { "present": true, "available": true, "phase": "Parked", "status": "…", "x": 798.0, "z": 360.0,
              "alt": 0.0, "speed": 0.0, "heading": 90.0, "spraying": false },
  "herd":   { "onMeadow": 20, "inPen": 0, "atMilking": 0, "onRoute": 4, "notMilked": 0,
              "animals": [[612.3, 570.1, 0]] },                                   // farm/herd: [x, z, 0 корова | 1 телёнок | 2 бык]
  "pens":   [ { "title": "Загон КРС", "count": 12, "capacity": 40, "label": "Загон КРС: 12 / 40" } ],   // farm/pens/{id}
  "people": { "points": [[700.1, 770.2]], "total": 60, "family": 4, "active": 31,
              "byState": { "Idle": 10, "Walking": 30, "Acting": 18, "Inside": 2, "Controlled": 0 } },
  "life":   { "stuck": 0, "gaveUp": 0, "slides": 0, "actions": 120, "trainStopErrorCm": 0.1 },
  "events": [ { "time": "10:00", "text": "Поезд прибывает", "x": 1014.0, "z": 1030.0 } ],     // ≤ 40, новые в конце
  "link":   { "lastCommandId": 7, "commandsApplied": 7, "lastCommand": "#7 маршрут для mtz-1 …", "lastCommandLatencyMs": 23 },
  "perf":   { "fps": 58.4, "timeScale": 1.0 },
  "extra":  { }                                                                    // TwinTelemetry.Register(key, () => value)
}
```

Точки расширения Unity для других систем:
`TwinTelemetry.Register("field.north", () => new { … })` → `extra["field.north"]`;
`TwinTelemetry.RegisterVehicle("dump-1", transform)` — метка машины, которая не является `Vehicle`;
`TwinCommands.Register("gate", handler)` — новая команда.

## Облачные вычисления

* **Маршрут обработки поля** (`plan_snake`): прямоугольник поля, ширина захвата *w*, радиус разворота *r*.
  Проходов `n = ⌈B / w⌉` (B — ширина поля поперёк проходов), оси `cᵢ = b₀ + w/2 + i·w`. Разворот между соседними
  проходами: при `w ≥ 2r` — «плоский» (четверть окружности, прямая, четверть), иначе — «петля Ω» из трёх дуг
  радиуса *r* с центрами `C₁ = (−r, 0)`, `C₂ = (w/2, h)`, `C₃ = (w + r, 0)`, где `h = √((2r)² − ((w + 2r)/2)²)`.
  Концы проходов отступают от края на вылет разворота, а эти поворотные полосы обрабатываются в конце кругами по
  периметру (`headlandPasses`). Направление проходов — вдоль длинной стороны (меньше разворотов).
* **Алерты**: топливо < 10 % ёмкости (1800 л), элеватор ≥ 90 % (600 т), не подоенные коровы, машина в помехе > 30 с,
  ошибка остановки поезда > 30 см, нет телеметрии > 5 с.
* **Суточный отчёт**: по истории — сумма приростов молока и яиц, сумма убыли зерна (отгрузка) и топлива.

## Развёртывание в Yandex Cloud

Стек: Cloud Functions (python312) + API Gateway + Object Storage (данные `twin/*.json` и статическая панель) +
Lockbox (ключ к хранилищу) + триггер-таймер (отчёт и алерты раз в 10 минут). Опционально — Yandex IoT Core:
сцена/шлюз публикует ту же телеметрию по MQTT в `$devices/<id>/events/farm/telemetry`, триггер IoT Core вызывает
`index.iot_handler` (вариант PRD с MQTT; HTTP выбран основным, чтобы не тянуть в Unity библиотеку MQTTnet).

```bash
yc init                              # один раз: аккаунт, облако, каталог
bash DigitalTwin/cloud/deploy.sh     # создаёт SA, бакет, секрет, функции, триггер, загружает панель, API Gateway
```

В конце скрипт печатает адрес панели `https://<id>.apigw.yandexcloud.net/?token=…` и содержимое `twin.json` для
сцены. Ключи в сборку не вшиваются: только `twin.json` рядом с исполняемым файлом или переменные окружения.
Отличия облака от демо: нет long-poll (сцена опрашивает команды каждые 0,4 с), хранилище без блокировок
(одновременные записи панели и сцены теоретически могут потерять статус команды — для учебного стенда допустимо).
