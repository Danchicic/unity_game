using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Life;

namespace Village.Twin
{
    /// <summary>
    /// «Датчики» фермы: снимок состояния сцены в JSON схемы <see cref="Schema"/> (описание полей —
    /// DigitalTwin/README.md). Читает только публичные API систем этапов 1–3.
    ///
    /// Точки расширения для других систем (поле, стройка, дом):
    /// • <see cref="Register"/>(ключ, функция) — любое значение попадёт в snapshot.extra[ключ];
    /// • <see cref="RegisterVehicle"/>(id, transform) — машина с id из TwinBridge.Vehicles получит метку на карте.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class TwinTelemetry
    {
        public const string Schema = "village-twin/1";

        static readonly Dictionary<string, Func<object>> providers = new();
        static readonly Dictionary<string, Transform> twinVehicles = new();
        // Машины с id, найденные по имени (кэш, чтобы не искать каждую секунду).
        static readonly Dictionary<string, Transform> guessed = new();
        static readonly List<string> keyBuffer = new();
        static An2Flight an2;
        static float an2SearchTime = -10f, guessTime = -10f;

        /// <summary>Добавить в телеметрию snapshot.extra[key] = provider() (вызывается раз в секунду в главном потоке).</summary>
        public static void Register(string key, Func<object> provider) => providers[key] = provider;
        public static void Unregister(string key) => providers.Remove(key);

        /// <summary>Сообщить двойнику, какой Transform у машины id (для меток и маршрутов на карте панели).</summary>
        public static void RegisterVehicle(string id, Transform t) => twinVehicles[id] = t;
        public static void UnregisterVehicle(string id) => twinVehicles.Remove(id);

        /// <summary>
        /// Если владелец машины не вызвал RegisterVehicle, id из TwinBridge.Vehicles сопоставляется по имени:
        /// "mtz-1" → объект/Vehicle с «МТЗ» в имени и т. п.; затем — объект с именем, равным id.
        /// </summary>
        static string[] AliasNames(string id)
        {
            string k = id.ToLowerInvariant();
            if (k.StartsWith("mtz")) return new[] { "МТЗ", "MTZ", "Беларус" };
            if (k.StartsWith("k700")) return new[] { "К-700", "K-700", "K700", "Кировец" };
            if (k.StartsWith("combine")) return new[] { "Комбайн", "Нива", "Combine" };
            if (k.StartsWith("dump")) return new[] { "Самосвал", "КамАЗ", "Dump" };
            return System.Array.Empty<string>();
        }

        static Transform FindTwinVehicle(string id)
        {
            if (twinVehicles.TryGetValue(id, out var t) && t != null) return t;
            if (guessed.TryGetValue(id, out t) && t != null) return t;
            return null;
        }

        static void RefreshGuesses()
        {
            if (Time.unscaledTime - guessTime < 5f) return;
            guessTime = Time.unscaledTime;
            foreach (var id in TwinBridge.Vehicles)
            {
                if (FindTwinVehicle(id) != null) continue;
                Transform found = null;
                foreach (var n in AliasNames(id))
                    foreach (var v in Vehicle.All)
                        if (found == null && v != null && (v.displayName.Contains(n) || v.name.Contains(n))) found = v.transform;
                if (found == null)
                {
                    var go = GameObject.Find(id);
                    if (go != null) found = go.transform;
                }
                if (found != null) guessed[id] = found;
            }
        }

        static float Heading(Transform t)
        {
            // Курс в градусах от +z (север панели) по часовой к +x — как у компаса.
            Vector3 f = t.forward;
            float deg = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            return deg < 0f ? deg + 360f : deg;
        }

        static string IdOf(Transform t)
        {
            foreach (var id in TwinBridge.Vehicles)
                if (FindTwinVehicle(id) == t) return id;
            return null;
        }

        /// <summary>Снимок сцены. client — для блока link (латентность команд), fps — сглаженный FPS.</summary>
        public static void Write(TwinJsonWriter w, long seq, TwinClient client, float fps)
        {
            RefreshGuesses();
            w.BeginObject();
            w.Prop("schema", Schema).Prop("seq", seq).Prop("sentAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                .Prop("scene", UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);

            // ---- farm/env: время, солнце, ветер ----
            w.Key("clock").BeginObject()
                .Prop("day", GameClock.Day).Prop("hour", GameClock.Hour, 3).Prop("text", GameClock.ClockText)
                .Prop("speedIndex", GameClock.SpeedIndex).Prop("speed", GameClock.Speeds[GameClock.SpeedIndex], 0)
                .Prop("night", GameClock.IsNight).Prop("sunElevation", GameClock.SunElevation, 1)
                .EndObject();
            w.Key("env").BeginObject()
                .Prop("windX", Wind.Direction.x, 3).Prop("windZ", Wind.Direction.z, 3).Prop("windSpeed", Wind.Speed, 2)
                .EndObject();

            // ---- farm/storage ----
            w.Key("stock").BeginObject()
                .Prop("grainTons", FarmStock.GrainTons, 2).Prop("milkLiters", FarmStock.MilkLiters, 1)
                .Prop("eggs", FarmStock.Eggs).Prop("fuelLiters", FarmStock.FuelLiters, 1)
                .EndObject();

            // ---- farm/vehicle/{id} ----
            w.Key("vehicles").BeginArray();
            foreach (var v in Vehicle.All)
            {
                if (v == null) continue;
                var p = v.transform.position;
                w.BeginObject().Prop("id", IdOf(v.transform)).Prop("name", v.displayName)
                    .Prop("x", p.x, 2).Prop("z", p.z, 2).Prop("heading", Heading(v.transform), 1)
                    .Prop("speed", v.Speed, 2).Prop("engine", v.EngineOn).Prop("status", v.Activity)
                    .Prop("routable", IdOf(v.transform) != null).Prop("blockedS", v.BlockedSeconds, 1)
                    .EndObject();
            }
            // Машины двойника, которые не являются Vehicle (техника стройки и т. п.).
            foreach (var id in TwinBridge.Vehicles)
            {
                var t = FindTwinVehicle(id);
                if (t == null || t.GetComponent<Vehicle>() != null) continue;
                var p = t.position;
                w.BeginObject().Prop("id", id).Prop("name", t.name).Prop("x", p.x, 2).Prop("z", p.z, 2)
                    .Prop("heading", Heading(t), 1).Prop("routable", true).EndObject();
            }
            w.EndArray();
            w.Key("routable").BeginArray();
            foreach (var id in TwinBridge.Vehicles) w.Value(id);
            w.EndArray();

            // ---- поезд ----
            var train = TrainService.Instance;
            w.Key("train").BeginObject().Prop("present", train != null);
            if (train != null)
            {
                var loco = train.Locomotive;
                w.Prop("active", train.Active).Prop("speedKmh", train.SpeedKmh, 1).Prop("status", train.Status);
                if (loco != null) w.Prop("x", loco.position.x, 1).Prop("z", loco.position.z, 1).Prop("heading", Heading(loco), 1);
            }
            w.EndObject();

            // ---- Ан-2 ----
            if (an2 == null && Time.unscaledTime - an2SearchTime > 5f)
            {
                an2SearchTime = Time.unscaledTime;
                an2 = UnityEngine.Object.FindAnyObjectByType<An2Flight>();
            }
            w.Key("an2").BeginObject().Prop("present", an2 != null).Prop("available", LifeOrders.An2Available);
            if (an2 != null)
            {
                var p = an2.transform.position;
                w.Prop("phase", an2.Current.ToString()).Prop("status", an2.Status)
                    .Prop("x", p.x, 1).Prop("z", p.z, 1).Prop("alt", an2.Altitude, 1).Prop("speed", an2.Speed, 1)
                    .Prop("heading", Heading(an2.transform), 1).Prop("spraying", an2.Spraying);
            }
            w.EndObject();

            // ---- farm/herd ----
            var herd = CattleHerd.Instance;
            w.Key("herd").BeginObject();
            if (herd != null)
                w.Prop("onMeadow", herd.OnMeadow).Prop("inPen", herd.InPen).Prop("atMilking", herd.AtMilking).Prop("onRoute", herd.OnRoute);
            int notMilked = 0;
            w.Key("animals").BeginArray();
            foreach (var c in Cattle.All)
            {
                if (c == null) continue;
                var p = c.transform.position;
                w.BeginArray().Value(p.x, 1).Value(p.z, 1).Value((int)c.kind).EndArray();
                if (c.kind == CattleKind.Cow && c.needs[3] < 15f) notMilked++;
            }
            w.EndArray();
            w.Prop("notMilked", notMilked);
            w.EndObject();

            // ---- farm/pens/{id} ----
            w.Key("pens").BeginArray();
            foreach (var pen in PenCounter.All)
                if (pen != null)
                    w.BeginObject().Prop("title", pen.title).Prop("count", pen.Count).Prop("capacity", pen.capacity)
                        .Prop("label", pen.Label).EndObject();
            w.EndArray();

            // ---- жители: агрегаты + точки для карты ----
            int total = 0, family = 0;
            int idle = 0, walking = 0, acting = 0, inside = 0, controlled = 0;
            w.Key("people").BeginObject();
            w.Key("points").BeginArray();
            foreach (var v in Villager.All)
            {
                if (v == null) continue;
                total++;
                if (v.family) family++;
                switch (v.CurrentState)
                {
                    case Villager.State.Idle: idle++; break;
                    case Villager.State.Walking: walking++; break;
                    case Villager.State.Acting: acting++; break;
                    case Villager.State.Inside: inside++; break;
                    case Villager.State.Controlled: controlled++; break;
                }
                if (v.Hidden) continue;
                var p = v.transform.position;
                w.Point(p.x, p.z);
            }
            w.EndArray();
            w.Prop("total", total).Prop("family", family).Prop("active", LifeStats.ActiveAgents);
            w.Key("byState").BeginObject().Prop("Idle", idle).Prop("Walking", walking).Prop("Acting", acting)
                .Prop("Inside", inside).Prop("Controlled", controlled).EndObject();
            w.EndObject();

            // ---- счётчики приёмки ----
            w.Key("life").BeginObject()
                .Prop("stuck", LifeStats.StuckEvents).Prop("gaveUp", LifeStats.GaveUp).Prop("slides", LifeStats.SlideEvents)
                .Prop("actions", LifeStats.ActionsDone).Prop("trainStopErrorCm", LifeStats.TrainStopError * 100f, 1)
                .EndObject();

            // ---- журнал событий (≤ 40, новые в конце) ----
            w.Key("events").BeginArray();
            foreach (var e in EventLog.Entries)
                w.BeginObject().Prop("time", e.time).Prop("text", e.text).Prop("x", e.point.x, 1).Prop("z", e.point.z, 1).EndObject();
            w.EndArray();

            // ---- связь: латентность команд (критерий приёмки < 2 с) ----
            w.Key("link").BeginObject();
            if (client != null)
            {
                w.Prop("lastCommandId", client.LastCommandId).Prop("commandsApplied", client.CommandsApplied)
                    .Prop("lastCommand", client.LastCommandText);
                w.Key("lastCommandLatencyMs");
                if (client.LastLatencyMs >= 0) w.Value(client.LastLatencyMs); else w.Null();
            }
            w.EndObject();

            w.Key("perf").BeginObject().Prop("fps", fps, 1).Prop("timeScale", Time.timeScale, 2).EndObject();

            // ---- расширения других систем ----
            w.Key("extra").BeginObject();
            keyBuffer.Clear();
            keyBuffer.AddRange(providers.Keys);
            foreach (var key in keyBuffer)
            {
                object value;
                try { value = providers[key](); }
                catch (Exception ex) { value = "ошибка: " + ex.Message; }
                w.Key(key);
                try { w.Any(value); }
                catch (Exception) { w.Value(value?.ToString()); }
            }
            w.EndObject();

            w.EndObject();
        }
    }
}
