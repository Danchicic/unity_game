using System;
using System.Collections.Generic;
using UnityEngine;
using Village.Core;
using Village.Life;

namespace Village.Field
{
    /// <summary>
    /// Общее у полевой техники (трактор, отвозчик с прицепом, комбайн): id для цифрового двойника, телеметрия
    /// (позиция, скорость, топливо, задача, поле, стадия, % обработки), приём маршрутов из TwinBridge, расписание,
    /// сохранение и «очередь участков пути» (Leg): каждый участок — маршрут вперёд или задом, скорость, статус и
    /// действие по прибытии. Решения (что делать дальше) принимает наследник в Dispatch().
    /// </summary>
    [RequireComponent(typeof(Vehicle))]
    public abstract class FieldMachine : MonoBehaviour, ISaveable
    {
        [Header("Цифровой двойник")]
        [Tooltip("Id машины для TwinBridge/панели: mtz-1, k700-1, mtz-2, combine-1.")]
        public string machineId = "mtz-1";

        [Header("Поля и двор (мир)")]
        public FieldCycle[] fields;
        public Vector3 parkPoint;
        public float parkYaw;
        [Tooltip("Со стоянки до выезда со двора (последняя точка — yardJoin).")]
        public Vector3[] parkExit;
        [Tooltip("С дороги на стоянку (первая точка — у дороги, последняя — стоянка).")]
        public Vector3[] entryPath;
        [Tooltip("Выезд со двора на дорогу.")]
        public Vector3 yardJoin;

        [Header("Расписание и скорости")]
        public float workFrom = 8f;
        public float workTo = 17f;
        public float roadSpeed = 7f;
        public float fieldSpeed = 3.5f;
        public float turnRadius = 6f;

        public Vehicle Vehicle { get; private set; }
        public string Id => machineId;
        public string DisplayName => Vehicle != null ? Vehicle.displayName : name;
        public Vector3 Position => transform.position;
        /// <summary>Курс, град (Unity: от севера по часовой).</summary>
        public float HeadingDeg => transform.eulerAngles.y;
        public float SpeedKmh => Vehicle != null ? Vehicle.Speed * 3.6f : 0f;
        public float FuelLiters => Vehicle != null ? Vehicle.TankLiters : 0f;
        public float Fuel01 => Vehicle != null ? Vehicle.Fuel01 : 0f;
        /// <summary>Текущая задача (код для двойника — TaskCode).</summary>
        public FieldOp Task { get; protected set; }
        public string TaskCode => FieldNames.Code(Task);
        public string TaskText => Vehicle != null ? Vehicle.Activity : "";
        public FieldCycle CurrentField { get; protected set; }
        public string FieldStageText => CurrentField != null ? FieldNames.Stage(CurrentField.Stage) : "";
        public float FieldProgress01 => CurrentField != null ? CurrentField.Progress01 : 0f;
        /// <summary>Сейчас исполняется маршрут из цифрового двойника.</summary>
        public bool TwinActive { get; protected set; }
        public virtual string ImplementName => "";
        /// <summary>Груз зерна: бункер комбайна или прицеп отвозчика, т.</summary>
        public virtual float LoadTons => 0f;
        public bool Parked { get; protected set; } = true;
        public string SaveKey => "machine:" + machineId;

        protected sealed class Leg
        {
            public List<Vector3> path;
            public bool reverse;
            public float speed;
            public string status;
            public FieldOp task;
            public Action done;
        }

        readonly Queue<Leg> legs = new();
        Leg current;
        TwinBridge.RouteHandler handler;
        protected bool forcedShift;
        protected float logicTimer;

        protected bool Busy => current != null || legs.Count > 0;

        protected virtual void Awake() => Vehicle = GetComponent<Vehicle>();

        protected virtual void OnEnable()
        {
            FieldTelemetry.Register(this);
            SaveRegistry.Register(this);
            handler ??= OnTwinRoute;
            TwinBridge.Subscribe(handler);
            if (!TwinBridge.Vehicles.Contains(machineId)) TwinBridge.Vehicles.Add(machineId);
            Twin.TwinTelemetry.RegisterVehicle(machineId, transform);
            FieldTelemetry.EnsureTwinProviders();
        }

        protected virtual void OnDisable()
        {
            FieldTelemetry.Unregister(this);
            SaveRegistry.Unregister(this);
            if (handler != null) TwinBridge.Unsubscribe(handler);
            TwinBridge.Vehicles.Remove(machineId);
            Twin.TwinTelemetry.UnregisterVehicle(machineId);
        }

        // ---------- Расписание ----------

        /// <summary>Рабочее время: по часам, по приказу (StartShiftNow) или в демо поля.</summary>
        protected bool WorkTime
        {
            get
            {
                if (forcedShift) return true;
                if (fields != null) foreach (var f in fields) if (f != null && f.DemoActive) return true;
                return GameClock.InWindow(workFrom, workTo);
            }
        }

        /// <summary>Идёт демо хотя бы на одном из полей машины.</summary>
        protected bool DemoRunning
        {
            get
            {
                if (fields != null) foreach (var f in fields) if (f != null && f.DemoActive) return true;
                return false;
            }
        }

        /// <summary>
        /// Можно ли работать на поле f сейчас. В демо — только на демо-поле (иначе МТЗ пахал бы соседнее поле
        /// круглые сутки и не ехал сеять демо-поле); без демо — по расписанию / приказу.
        /// </summary>
        protected bool MayWorkOn(FieldCycle f) => f != null && (DemoRunning && !forcedShift ? f.DemoActive : WorkTime);

        /// <summary>
        /// Дозаправка в поле на развороте (топливозаправщик с машинного двора; литры списываются со склада),
        /// если в баке меньше 15 %: на круглосуточной работе (демо, приказ) бак иначе пустел посреди загона.
        /// </summary>
        protected void RefuelIfLow()
        {
            if (Vehicle == null || Vehicle.Fuel01 >= 0.15f) return;
            float liters = Vehicle.Refuel();
            if (liters > 1f) EventLog.Add($"{DisplayName}: дозаправка в поле, {liters:0} л", transform.position, transform);
        }

        /// <summary>Выйти на работу сейчас, вне расписания (тест, приказ).</summary>
        public void StartShiftNow() => forcedShift = true;

        /// <summary>Закончить работу и вернуться на стоянку.</summary>
        public void GoHomeNow()
        {
            forcedShift = false;
            TwinActive = false;
            ClearLegs();
            Vehicle.Stop();
            OnGoHome();
        }

        protected abstract void OnGoHome();

        // ---------- Участки пути ----------

        protected void ClearLegs()
        {
            legs.Clear();
            current = null;
        }

        protected void Enqueue(List<Vector3> path, float speed, string status, FieldOp task, Action done = null, bool reverse = false) =>
            legs.Enqueue(new Leg { path = path, speed = speed, status = status, task = task, done = done, reverse = reverse });

        /// <summary>Действие без езды (ждать сцепки, выгрузки) — участок с пустым путём.</summary>
        protected void EnqueueAction(Action done) => legs.Enqueue(new Leg { path = null, done = done });

        void StartLeg(Leg leg)
        {
            current = leg;
            if (leg.path == null || leg.path.Count == 0) return;
            Parked = false;
            Task = leg.task;
            Vehicle.EngineOn = true;
            if (leg.reverse) Vehicle.DriveReverse(leg.path, leg.speed);
            else Vehicle.Drive(leg.path, leg.speed);
            if (!string.IsNullOrEmpty(leg.status)) Vehicle.Status = leg.status;
        }

        /// <summary>Крутить очередь: участок закончен (приехали) → его действие → следующий участок.</summary>
        protected void RunLegs()
        {
            for (int guard = 0; guard < 8; guard++)
            {
                if (current != null)
                {
                    bool moving = current.path != null && current.path.Count > 0;
                    if (moving && !Vehicle.Arrived) return;
                    if (!CanFinishLeg()) return;
                    var done = current.done;
                    current = null;
                    done?.Invoke();
                    if (current != null) continue;   // действие само начало участок
                }
                if (legs.Count == 0) return;
                StartLeg(legs.Dequeue());
                if (current.path != null && current.path.Count > 0) return;
            }
        }

        /// <summary>Можно ли закрыть участок (например, сцепка ещё дотягивается).</summary>
        protected virtual bool CanFinishLeg() => true;

        // ---------- Маршруты ----------

        /// <summary>
        /// Начало любого маршрута: со стоянки — выезд со двора, с участка поля — вдоль ряда на южную поворотную
        /// полосу и к въезду (не поперёк посевов). from — откуда дальше искать путь по дорогам.
        /// </summary>
        protected List<Vector3> Departure(out Vector3 from)
        {
            var pts = new List<Vector3>();
            from = Vehicle.RearAxle;
            if (Parked && parkExit != null && parkExit.Length > 0)
            {
                pts.AddRange(parkExit);
                from = parkExit[^1];
                return pts;
            }
            var f = FieldCycle.At(from, 14f);
            if (f != null)
            {
                pts.Add(new Vector3(from.x, 0f, f.plotMin.y - 8f));
                pts.Add(f.gate + Vector3.forward * 4f);
                pts.Add(f.gate);
                from = f.gate;
            }
            return pts;
        }

        /// <summary>По дорогам из текущей точки до target. Точка target — в конце.</summary>
        protected List<Vector3> RouteTo(Vector3 target)
        {
            var pts = Departure(out var from);
            if (RoadNetwork.Instance != null) pts.AddRange(RoadNetwork.Instance.FindPath(from, target));
            pts.Add(target);
            return pts;
        }

        /// <summary>Домой: по дорогам до въезда во двор, затем на стоянку.</summary>
        protected List<Vector3> RouteHome()
        {
            var pts = Departure(out var from);
            Vector3 join = entryPath != null && entryPath.Length > 0 ? entryPath[0] : parkPoint;
            if (RoadNetwork.Instance != null) pts.AddRange(RoadNetwork.Instance.FindPath(from, join));
            if (entryPath != null && entryPath.Length > 0) pts.AddRange(entryPath);
            else pts.Add(parkPoint);
            return pts;
        }

        /// <summary>С въезда на поле к началу ряда (ряды начинаем с юга): через точку на поворотной полосе.</summary>
        protected static List<Vector3> GateToRow(FieldCycle f, Vector3 rowStart) => new()
        {
            f.gate + Vector3.forward * 4f,
            new Vector3(rowStart.x, 0f, f.gate.z + 4f),
            rowStart,
        };

        /// <summary>Первый ряд челнока, ещё не сделанный операцией op (доля готовых клеток полосы &lt; 0,9); −1 — всё.</summary>
        protected static int NextRow(FieldCycle f, FieldOp op, float width)
        {
            int n = FieldMath.RowCount(f.Plot.width, width);
            for (int i = 0; i < n; i++)
            {
                FieldMath.RowLine(f.Plot, i, width, f.stepSign, 0f, out var a, out var b);
                if (f.Mask.DoneFraction(a, b, width * 0.45f, op) < 0.9f) return i;
            }
            return -1;
        }

        /// <summary>
        /// Опускать ли орудие: рабочая точка внутри участка по X и по Z — с упреждением lead на въезде
        /// (гидравлика успевает опустить орудие к кромке: lead = v·t_подъёма) и без него на выезде.
        /// </summary>
        protected static bool InWorkZone(FieldCycle f, Vector3 p, bool northbound, float lead)
        {
            if (p.x < f.plotMin.x - 0.3f || p.x > f.plotMax.x + 0.3f) return false;
            return northbound
                ? p.z >= f.plotMin.y - lead && p.z <= f.plotMax.y + 0.2f
                : p.z <= f.plotMax.y + lead && p.z >= f.plotMin.y - 0.2f;
        }

        protected static List<Vector3> Concat(params IEnumerable<Vector3>[] parts)
        {
            var list = new List<Vector3>();
            foreach (var p in parts) if (p != null) list.AddRange(p);
            return list;
        }

        /// <summary>Встать на стоянку: мотор заглушён, бак заправлен со склада.</summary>
        protected void ParkNow(string status)
        {
            Vehicle.Stop();
            Vehicle.EngineOn = false;
            Vehicle.ExtraLoad = 0f;
            Parked = true;
            Task = FieldOp.None;
            CurrentField = null;
            float liters = Vehicle.Refuel();
            Vehicle.Status = liters > 1f ? $"{status}, заправлен ({liters:0} л)" : status;
            forcedShift = false;
        }

        // ---------- Цифровой двойник ----------

        bool OnTwinRoute(string vehicleId, Vector3[] points, string task)
        {
            if (vehicleId != machineId || points == null || points.Length == 0) return false;
            var op = FieldNames.Parse(task);
            if (op == FieldOp.None) return false;
            if (!AcceptRoute(points, op)) return false;
            TwinActive = true;
            EventLog.Add($"Двойник: {DisplayName} — {FieldNames.Op(op)} по маршруту ({points.Length} т.)", points[0], transform);
            return true;
        }

        /// <summary>Принять маршрут двойника: points — мир, op — задача. false — машина так не умеет.</summary>
        protected abstract bool AcceptRoute(Vector3[] points, FieldOp op);

        // ---------- Сохранение ----------

        [Serializable]
        protected struct SaveData
        {
            public float fuel;
            public float tons;
            public bool forced;
        }

        public virtual string Capture() => JsonUtility.ToJson(new SaveData { fuel = Vehicle.TankLiters, tons = SavedTons, forced = forcedShift });

        /// <summary>Восстановление: техника встаёт на стоянку (орудия — на свои места), топливо и груз — из сохранения,
        /// дальше расписание само отправит её на нужную операцию по стадиям полей.</summary>
        public virtual void Restore(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            var d = JsonUtility.FromJson<SaveData>(json);
            ClearLegs();
            TwinActive = false;
            foreach (var f in FieldCycle.All) f.Release(this);
            Vehicle.Teleport(parkPoint, parkYaw);
            OnRestorePark();
            Vehicle.TankLiters = d.fuel;
            SavedTons = d.tons;
            ParkNow("Стоит на стоянке");
            forcedShift = d.forced;
        }

        protected virtual float SavedTons { get => 0f; set { } }
        protected virtual void OnRestorePark() { }
    }
}
