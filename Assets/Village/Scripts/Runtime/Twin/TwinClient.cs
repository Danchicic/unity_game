using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Core;
using Village.Life;

namespace Village.Twin
{
    /// <summary>
    /// Клиент цифрового двойника: раз в telemetryInterval секунд (реальных, не игровых) отправляет снимок фермы
    /// POST /api/telemetry и держит long-poll GET /api/commands — команда из панели приходит в сцену за
    /// миллисекунды (в облаке, где long-poll нет, — частый опрос shortPollInterval ≤ 0,5 с).
    ///
    /// Сеть — System.Net.Http.HttpClient в фоновых задачах: главный поток не ждёт ответов, и не нужен
    /// флаг «Allow downloads over HTTP» (UnityWebRequest без него не ходит на http://). В главный поток
    /// возвращаются только разобранные команды (очередь) — их исполняет Update, затем POST /api/ack.
    ///
    /// Латентность команды = время применения в сцене − clientSentAt (момент нажатия в панели; если нет —
    /// createdAt на сервере), мс по часам Unix. Демо-сервер, панель и Unity на одной машине — часы общие.
    ///
    /// Адрес: поле serverUrl, переменная окружения VILLAGE_TWIN_URL или файл twin.json рядом с проектом/сборкой
    /// ({"url": "...", "token": "..."}). Ключ для облака в сборку не вшивается — только из конфига (PRD).
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class TwinClient : MonoBehaviour
    {
        public static TwinClient Instance { get; private set; }

        [Tooltip("Адрес демо-сервера или API Gateway облака (без /api)")]
        public string serverUrl = "http://127.0.0.1:8765";
        [Tooltip("Период телеметрии, реальные секунды")]
        [Range(0.2f, 10f)] public float telemetryInterval = 1f;
        [Tooltip("Сколько сервер держит запрос команд (long-poll), с")]
        [Range(0f, 25f)] public float longPollSeconds = 10f;
        [Tooltip("Пауза между опросами команд, если сервер отвечает сразу (облако), с")]
        [Range(0.1f, 0.5f)] public float shortPollInterval = 0.4f;
        public bool showIndicator = true;
        [Tooltip("Рисовать принятый маршрут линией над землёй")]
        public bool drawRoutes = true;
        public Material routeMaterial;
        public TwinMap map = new();

        // ---- состояние для HUD и телеметрии ----
        public bool Online => online;
        public long LastLatencyMs { get; private set; } = -1;
        public int LastCommandId { get; private set; }
        public int CommandsApplied { get; private set; }
        public string LastCommandText { get; private set; } = "";
        public string ServerUrl => baseUrl;

        static readonly ProfilerMarker CaptureMarker = new("Twin.Capture");
        static readonly ProfilerMarker CommandsMarker = new("Twin.Commands");
        static readonly ProfilerMarker IndicatorMarker = new("Twin.Indicator");

        [Serializable]
        sealed class Config { public string url = ""; public string token = ""; }

        // Всё ниже — рантайм: не сериализуется (иначе после перезагрузки домена придёт пустым, а не null).
        [NonSerialized] HttpClient http;
        [NonSerialized] CancellationTokenSource cts;
        [NonSerialized] readonly ConcurrentQueue<TwinCommand> inbox = new();
        [NonSerialized] TwinJsonWriter json;
        [NonSerialized] string baseUrl, token;
        [NonSerialized] volatile bool online, telemetryBusy, needMap, everConnected;
        [NonSerialized] volatile int lastSeenCommandId, lastHttpStatus;
        [NonSerialized] bool loggedOffline, prevRunInBackground;
        [NonSerialized] float nextTelemetry, enabledAt, fps = 60f;
        [NonSerialized] long seq;
        [NonSerialized] GUIStyle indicatorStyle;
        [NonSerialized] Dictionary<string, LineRenderer> routeLines;

        void OnEnable()
        {
            Instance = this;
            ResolveAddress();
            // Сцена должна жить и отвечать двойнику, даже когда окно Unity не в фокусе (панель в браузере).
            prevRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            json = new TwinJsonWriter();
            routeLines = new Dictionary<string, LineRenderer>();
            http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            cts = new CancellationTokenSource();
            online = false;
            needMap = true;
            loggedOffline = false;
            nextTelemetry = Time.unscaledTime + 0.5f;
            enabledAt = Time.unscaledTime;
            TwinCommands.RouteAccepted += ShowRoute;
            // Опрос команд целиком в пуле потоков: не зависит от того, занят ли главный поток.
            var token = cts.Token;
            _ = Task.Run(() => PollLoop(token));
        }

        void OnDisable()
        {
            TwinCommands.RouteAccepted -= ShowRoute;
            cts?.Cancel();
            cts?.Dispose();
            cts = null;
            http?.Dispose();
            http = null;
            Application.runInBackground = prevRunInBackground;
            if (Instance == this) Instance = null;
        }

        void ResolveAddress()
        {
            string url = serverUrl, key = null;
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "twin.json");
                if (File.Exists(path))
                {
                    var cfg = JsonUtility.FromJson<Config>(File.ReadAllText(path));
                    if (!string.IsNullOrEmpty(cfg?.url)) url = cfg.url;
                    if (!string.IsNullOrEmpty(cfg?.token)) key = cfg.token;
                }
            }
            catch (Exception e)
            {
                Debug.Log($"[Village] Двойник: twin.json не прочитан ({e.Message}), адрес {url}");
            }
            string env = Environment.GetEnvironmentVariable("VILLAGE_TWIN_URL");
            if (!string.IsNullOrEmpty(env)) url = env;
            string envToken = Environment.GetEnvironmentVariable("VILLAGE_TWIN_TOKEN");
            if (!string.IsNullOrEmpty(envToken)) key = envToken;
            baseUrl = url.TrimEnd('/');
            token = key;
        }

        // ---------------- главный поток ----------------

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt > 0f) fps = Mathf.Lerp(fps, 1f / dt, 0.05f);

            using (CommandsMarker.Auto())
            {
                while (inbox.TryDequeue(out var cmd)) Execute(cmd);
            }

            ReportLinkChanges();

            if (Time.unscaledTime >= nextTelemetry)
            {
                nextTelemetry = Time.unscaledTime + telemetryInterval;
                if (!telemetryBusy) SendTelemetry();
            }
        }

        void SendTelemetry()
        {
            string body;
            using (CaptureMarker.Auto())
            {
                json.Clear();
                TwinTelemetry.Write(json, ++seq, this, fps);
                body = json.ToString();
            }
            string mapBody = null;
            if (needMap)
            {
                json.Clear();
                map.Write(json);
                mapBody = json.ToString();
            }
            telemetryBusy = true;
            var ct = cts.Token;
            _ = Task.Run(() => PostTelemetry(body, mapBody, ct));
        }

        void Execute(TwinCommand c)
        {
            bool ok;
            string message;
            try { ok = TwinCommands.Apply(c, out message); }
            catch (Exception e) { ok = false; message = "ошибка: " + e.Message; Debug.LogException(e); }

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long origin = c.clientSentAt > 0 ? c.clientSentAt : c.createdAt;
            long latency = origin > 0 ? Math.Max(0, now - origin) : -1;
            LastCommandId = c.id;
            LastLatencyMs = latency;
            CommandsApplied++;
            LastCommandText = $"#{c.id} {c.Describe()}: {message}";
            Debug.Log($"[Village] Двойник: команда #{c.id} {c.Describe()} — {(ok ? "исполнена" : "отклонена")}: {message}; " +
                      $"латентность {latency} мс{(latency >= 0 && latency < 2000 ? " (< 2 с)" : "")}");

            var ack = new TwinJsonWriter();
            ack.BeginObject().Prop("id", c.id).Prop("ok", ok).Prop("message", message).Prop("appliedAt", now)
                .Prop("latencyMs", latency).EndObject();
            string ackBody = ack.ToString();
            var ackToken = cts.Token;
            _ = Task.Run(() => Post("/api/ack", ackBody, ackToken, 3));
        }

        void ReportLinkChanges()
        {
            // Один раз на переход: «офлайн» без спама, пока сервер не вернётся.
            if (!online && !loggedOffline && Time.unscaledTime - enabledAt > 3f)
            {
                loggedOffline = true;
                string why = lastHttpStatus > 0 ? $"сервер {baseUrl} ответил HTTP {lastHttpStatus} (не тот адрес/порт или ключ?)" : $"нет сервера {baseUrl}";
                Debug.Log($"[Village] Цифровой двойник офлайн: {why}. Сцена работает, переподключение в фоне " +
                          "(демо-сервер: python3 DigitalTwin/demo_server.py).");
            }
            else if (online && loggedOffline)
            {
                loggedOffline = false;
                Debug.Log($"[Village] Цифровой двойник на связи: {baseUrl}");
            }
        }

        void ShowRoute(string vehicleId, Vector3[] pts)
        {
            if (!drawRoutes || routeMaterial == null) return;
            if (!routeLines.TryGetValue(vehicleId, out var line) || line == null)
            {
                var go = new GameObject($"Маршрут двойника: {vehicleId}");
                go.transform.SetParent(transform, false);
                line = go.AddComponent<LineRenderer>();
                line.sharedMaterial = routeMaterial;
                line.widthMultiplier = 0.6f;
                line.numCornerVertices = 2;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                line.useWorldSpace = true;
                routeLines[vehicleId] = line;
            }
            var lifted = new Vector3[pts.Length];
            for (int i = 0; i < pts.Length; i++) lifted[i] = pts[i] + Vector3.up * 0.5f;
            line.positionCount = lifted.Length;
            line.SetPositions(lifted);
        }

        void OnGUI()
        {
            if (!showIndicator) return;
            using (IndicatorMarker.Auto())
            {
                indicatorStyle ??= UiStyle.Panel(12, TextAnchor.MiddleLeft);
                const float w = 290f, h = 40f;
                var rect = new Rect(Screen.width - w - 10f, 10f, w, h);
                UiInput.Block(rect);
                // 404 — по адресу отвечает чужой сервер (не двойник): адрес задаётся twin.json в корне проекта.
                string status = online ? "на связи"
                    : lastHttpStatus == 401 ? "нужен ключ (twin.json)"
                    : lastHttpStatus == 404 ? "по адресу не двойник (404)"
                    : lastHttpStatus > 0 ? $"сервер ответил {lastHttpStatus}"
                    : everConnected ? "связь потеряна, переподключение" : "демо без сервера";
                string lat = online
                    ? (LastLatencyMs >= 0 ? $"команда: {LastLatencyMs} мс" : "команд ещё не было")
                    : HostText();
                GUI.Label(rect, $"      Двойник: {status}\n      {lat}", indicatorStyle);
                var prev = GUI.color;
                GUI.color = online ? new Color(0.35f, 0.9f, 0.4f) : new Color(0.95f, 0.35f, 0.3f);
                GUI.DrawTexture(new Rect(rect.x + 10f, rect.y + h * 0.5f - 5f, 10f, 10f), Texture2D.whiteTexture);
                GUI.color = prev;
            }
        }

        /// <summary>Адрес без схемы для индикатора: «127.0.0.1:8780».</summary>
        string HostText()
        {
            string u = baseUrl ?? "";
            int k = u.IndexOf("://", StringComparison.Ordinal);
            return "адрес " + (k >= 0 ? u.Substring(k + 3) : u) + " (twin.json)";
        }

        // ---------------- фоновые задачи (без Unity API) ----------------

        async Task PostTelemetry(string body, string mapBody, CancellationToken ct)
        {
            try
            {
                string reply = await Post("/api/telemetry", body, ct, 3).ConfigureAwait(false);
                if (reply == null) return;
                if (reply.Contains("\"needMap\":true") && mapBody != null)
                {
                    string r = await Post("/api/map", mapBody, ct, 3).ConfigureAwait(false);
                    if (r != null) needMap = false;
                }
                else if (!reply.Contains("\"needMap\":true")) needMap = false;
            }
            finally { telemetryBusy = false; }
        }

        /// <summary>POST JSON; null — нет связи (ошибка уже учтена в online).</summary>
        async Task<string> Post(string path, string body, CancellationToken ct, float timeoutS)
        {
            var client = http;
            if (client == null || ct.IsCancellationRequested) return null;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(timeoutS));
                using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + path)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                if (!string.IsNullOrEmpty(token)) req.Headers.Add("X-Twin-Token", token);
                using var resp = await client.SendAsync(req, timeout.Token).ConfigureAwait(false);
                string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                MarkOnline(resp.IsSuccessStatusCode, (int)resp.StatusCode);
                return resp.IsSuccessStatusCode ? text : null;
            }
            catch (Exception)   // нет сервера, таймаут, отмена при выходе из Play Mode — молча, состояние в индикаторе
            {
                if (!ct.IsCancellationRequested) MarkOnline(false);
                return null;
            }
        }

        async Task PollLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var client = http;
                if (client == null) return;
                var started = DateTime.UtcNow;
                bool gotAny = false, failed = false;
                try
                {
                    float wait = Mathf.Clamp(longPollSeconds, 0f, 25f);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(wait + 5f));
                    string url = $"{baseUrl}/api/commands?after={lastSeenCommandId}&wait={wait:0}";
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    if (!string.IsNullOrEmpty(token)) req.Headers.Add("X-Twin-Token", token);
                    using var resp = await client.SendAsync(req, timeout.Token).ConfigureAwait(false);
                    string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode)
                    {
                        MarkOnline(true);
                        var batch = JsonUtility.FromJson<TwinCommandBatch>(text);   // JsonUtility можно звать из фоновых потоков
                        // Номера на сервере меньше наших — сервер перезапущен, счёт команд начался заново.
                        if (batch != null && batch.lastId < lastSeenCommandId) lastSeenCommandId = 0;
                        if (batch?.commands != null)
                            foreach (var c in batch.commands)
                            {
                                if (c == null || c.id <= lastSeenCommandId) continue;
                                lastSeenCommandId = c.id;
                                inbox.Enqueue(c);
                                gotAny = true;
                            }
                    }
                    else
                    {
                        failed = true;
                        MarkOnline(false, (int)resp.StatusCode);
                    }
                }
                catch (Exception)
                {
                    if (ct.IsCancellationRequested) return;
                    failed = true;
                    MarkOnline(false);
                }

                try
                {
                    if (failed) await Task.Delay(2000, ct).ConfigureAwait(false);
                    else if (!gotAny && (DateTime.UtcNow - started).TotalSeconds < 0.3)
                        await Task.Delay(TimeSpan.FromSeconds(shortPollInterval), ct).ConfigureAwait(false);   // сервер без long-poll
                }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>status — HTTP-код ответа (0 — сервер не ответил): 404 на /api — по адресу не сервер двойника.</summary>
        void MarkOnline(bool value, int status = 0)
        {
            online = value;
            lastHttpStatus = value ? 200 : status;
            if (value) everConnected = true;
        }
    }
}
