using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Life;

namespace Village.Twin
{
    /// <summary>
    /// Команда из облака/панели (JSON от GET /api/commands, разбирается JsonUtility). Поля, которых нет у типа
    /// команды, остаются по умолчанию. points — плоский массив мировых координат [x0, z0, x1, z1, …].
    /// </summary>
    [Serializable]
    public sealed class TwinCommand
    {
        public int id;
        public string type;
        public string status;
        public string source;
        /// <summary>Когда сервер принял команду, мс Unix (UTC).</summary>
        public long createdAt;
        /// <summary>Когда пользователь нажал кнопку в панели, мс Unix (часы браузера); 0 — неизвестно.</summary>
        public long clientSentAt;
        public double value;
        public string arg;
        public string vehicle;
        public string task;
        public float[] points;

        public string Describe() => type == "route" ? $"маршрут для {vehicle} ({task}, {(points?.Length ?? 0) / 2} точек)" : type;
    }

    [Serializable]
    public sealed class TwinCommandBatch
    {
        public bool ok;
        public long serverTime;
        /// <summary>Последний выданный сервером номер команды (меньше нашего — сервер перезапускался).</summary>
        public int lastId;
        public TwinCommand[] commands;
    }

    /// <summary>
    /// Исполнение команд двойника в сцене (главный поток). Встроенные: setSpeed, train, an2, route.
    /// Другие системы добавляют свои (ворота, свет в доме, погода — PRD) через <see cref="Register"/>:
    /// <code>TwinCommands.Register("light", (TwinCommand c, out string msg) => { … msg = "свет включён"; return true; });</code>
    /// Панель шлёт такую команду как {"type":"light","value":1,"arg":"горница"}.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class TwinCommands
    {
        public delegate bool Handler(TwinCommand command, out string message);

        static readonly Dictionary<string, Handler> handlers = new();

        public static void Register(string type, Handler handler) => handlers[type] = handler;
        public static void Unregister(string type) => handlers.Remove(type);

        /// <summary>Последний маршрут, принятый машиной (для отрисовки в сцене).</summary>
        public static event Action<string, Vector3[]> RouteAccepted;

        public static bool Apply(TwinCommand c, out string message)
        {
            if (c == null || string.IsNullOrEmpty(c.type)) { message = "пустая команда"; return false; }
            if (handlers.TryGetValue(c.type, out var custom)) return custom(c, out message);
            switch (c.type)
            {
                case "setSpeed":
                {
                    int i = Mathf.Clamp((int)Math.Round(c.value), 0, GameClock.Speeds.Length - 1);
                    GameClock.SetSpeed(i);
                    float k = GameClock.Speeds[i];
                    message = k <= 0f ? "время на паузе" : $"скорость времени ×{k:0}";
                    return true;
                }
                case "train":
                {
                    var train = TrainService.Instance;
                    if (train == null) { message = "в сцене нет железной дороги"; return false; }
                    if (train.Active) { message = "поезд уже на станции: " + train.Status; return false; }
                    train.ArriveNow();
                    message = "поезд вызван";
                    EventLog.Add("Двойник: вызван поезд", train.transform.position);
                    return true;
                }
                case "an2":
                {
                    if (!LifeOrders.An2Available) { message = "Ан-2 сейчас не может вылететь (в полёте или его нет)"; return false; }
                    LifeOrders.RequestAn2();
                    message = "Ан-2: приказ на вылет";
                    return true;
                }
                case "route":
                    return ApplyRoute(c, out message);
            }
            message = $"неизвестная команда «{c.type}»";
            return false;
        }

        static bool ApplyRoute(TwinCommand c, out string message)
        {
            if (string.IsNullOrEmpty(c.vehicle) || c.points == null || c.points.Length < 4)
            {
                message = "маршрут: нужна машина и хотя бы две точки";
                return false;
            }
            // Высоту точек берём с террейна: панель знает только план (x, z).
            var terrain = Terrain.activeTerrain;
            var pts = new Vector3[c.points.Length / 2];
            for (int i = 0; i < pts.Length; i++)
            {
                var p = new Vector3(c.points[2 * i], 0f, c.points[2 * i + 1]);
                if (terrain != null) p.y = terrain.SampleHeight(p) + terrain.transform.position.y;
                pts[i] = p;
            }
            string task = string.IsNullOrEmpty(c.task) ? "drive" : c.task;
            if (!TwinBridge.RequestRoute(c.vehicle, pts, task))
            {
                message = TwinBridge.Vehicles.Contains(c.vehicle)
                    ? $"{c.vehicle} сейчас не может принять маршрут"
                    : $"машины {c.vehicle} нет среди принимающих маршруты ({string.Join(", ", TwinBridge.Vehicles)})";
                return false;
            }
            RouteAccepted?.Invoke(c.vehicle, pts);
            message = $"{c.vehicle}: маршрут принят, {pts.Length} точек";
            EventLog.Add($"Двойник: маршрут из облака для {c.vehicle} ({pts.Length} точек)", pts[0]);
            return true;
        }
    }
}
