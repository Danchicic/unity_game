using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// ИИ-тракторист: в 8:00 выезжает из-под навеса машинного двора по дорогам к своему полю, пашет его
    /// челноком (ряды шириной захвата плуга, на краю — петлевой разворот «омега», VehicleMath.OmegaTurn), в 17:00 едет обратно.
    /// За опущенным плугом остаются борозды: узлы heightmap в полосе ряда опускаются на 0,04–0,12 м через
    /// узел (гребни с периодом 2 узла = 3 м). Высоты пишутся от сохранённого оригинала (повторный проход
    /// не углубляет) и возвращаются при выходе из игры (TerrainPatch).
    /// При запуске сцены посреди дня трактор ставится туда, где он был бы по расписанию.
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(Vehicle))]
    public sealed partial class TractorDriver : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.TractorDriver");

        public enum State { Parked, ToField, ToRow, Ploughing, Turning, ToYard }

        [Header("Двор (мир)")]
        public Vector3 parkPoint;
        public float parkYaw;
        [Tooltip("От стоянки под навесом до дороги.")]
        public Vector3[] exitPath;
        [Tooltip("От дороги до стоянки под навесом (последняя точка — стоянка).")]
        public Vector3[] entryPath;

        [Header("Поле (мир)")]
        public string fieldName = "северное поле";
        [Tooltip("Конец дороги у поля.")]
        public Vector3 fieldGate;
        [Tooltip("Участок пахоты: ряды идут вдоль Z, следующий ряд — на ширину захвата по +X.")]
        public Vector2 workMin, workMax;
        public float ploughWidth = 1.4f;
        public float turnRadius = 6f;
        [Tooltip("Расстояние от задней оси до лемехов, м.")]
        public float ploughBehind = 2.6f;
        public float furrowDepth = 0.12f;

        [Header("Скорости, м/с")]
        public float roadSpeed = 7f;
        public float fieldSpeed = 3.5f;
        public float ploughSpeed = 2.2f;

        [Header("Расписание, ч")]
        public float workFrom = 8f;
        public float workTo = 17f;

        [Header("Навеска")]
        public Transform plough;
        public float ploughRaiseDegrees = 14f;
        public float ploughRaiseHeight = 0.3f;
        public ParticleSystem clodsFx;

        public State Current { get; private set; } = State.Parked;
        public int Row { get; private set; }
        public int RowCount => Mathf.Max(1, Mathf.FloorToInt((workMax.x - workMin.x) / ploughWidth));

        Vehicle vehicle;
        TerrainPatch furrows;
        Vector3 ploughRest;
        Quaternion ploughRestRotation;
        float ploughDown, logicTimer, flushTimer;
        Vector3 lastStamp;
        int lastWorkDay = -1;
        readonly List<Vector3> buffer = new();

        void Awake()
        {
            vehicle = GetComponent<Vehicle>();
            if (plough != null)
            {
                ploughRest = plough.localPosition;
                ploughRestRotation = plough.localRotation;
            }
        }

        void Start() => SpawnBySchedule();

        void OnDestroy()
        {
            furrows?.Restore();
            furrows = null;
        }

        void OnApplicationQuit() => furrows?.Restore();

        // ---------- Геометрия пахоты ----------

        /// <summary>Начало и направление ряда i: чётные идут на север (+Z), нечётные — на юг.</summary>
        void RowLine(int i, out Vector3 start, out Vector3 end)
        {
            float x = workMin.x + ploughWidth * (i + 0.5f);
            var south = new Vector3(x, 0f, workMin.y);
            var north = new Vector3(x, 0f, workMax.y);
            bool up = i % 2 == 0;
            start = up ? south : north;
            end = up ? north : south;
        }

        // ---------- Маршруты ----------

        List<Vector3> RouteToField()
        {
            var pts = new List<Vector3>();
            if (exitPath != null) pts.AddRange(exitPath);
            Vector3 from = pts.Count > 0 ? pts[^1] : vehicle.RearAxle;
            if (RoadNetwork.Instance != null) pts.AddRange(RoadNetwork.Instance.FindPath(from, fieldGate));
            AppendApproach(pts);
            return pts;
        }

        void AppendApproach(List<Vector3> pts)
        {
            RowLine(Row, out var start, out var end);
            Vector3 f = (end - start).normalized;
            pts.Add(start - f * 12f);
            pts.Add(start);
        }

        List<Vector3> RouteHome()
        {
            var pts = new List<Vector3>();
            Vector3 join = entryPath != null && entryPath.Length > 0 ? entryPath[0] : parkPoint;
            if (RoadNetwork.Instance != null) pts.AddRange(RoadNetwork.Instance.FindPath(vehicle.RearAxle, join));
            if (entryPath != null) pts.AddRange(entryPath);
            else pts.Add(parkPoint);
            return pts;
        }

        // ---------- Расписание ----------

        bool WorkTime => forcedShift || GameClock.InWindow(workFrom, workTo);
        bool forcedShift;

        /// <summary>Отправить в поле прямо сейчас (для теста/приказа), даже вне расписания; вернётся по GoHomeNow().</summary>
        public void StartShiftNow()
        {
            forcedShift = true;
            if (Current == State.Parked) lastWorkDay = -1;
        }

        /// <summary>Закончить работу и вернуться под навес.</summary>
        public void GoHomeNow()
        {
            forcedShift = false;
            if (Current != State.Parked && Current != State.ToYard) GoHome();
        }

        /// <summary>Расстановка при загрузке сцены: где был бы трактор, выехав в workFrom.</summary>
        void SpawnBySchedule()
        {
            vehicle.Teleport(parkPoint, parkYaw);
            if (!WorkTime || RoadNetwork.Instance == null)
            {
                Park();
                return;
            }
            float hoursPerSecond = GameClock.Instance != null ? GameClock.Instance.HoursPerSecond : 1f / 60f;
            float elapsed = Mathf.Max(0f, GameClock.Hour - workFrom) / hoursPerSecond;   // секунды с начала смены
            Row = 0;
            lastWorkDay = GameClock.Day;
            var route = new RoadPath(RouteToField());
            float travelled = elapsed * roadSpeed * 0.7f;
            if (travelled < route.Length - 20f)
            {
                // Ещё в пути: ставим на маршрут, курс — по касательной.
                Vector3 p = route.PointAt(travelled);
                Vector3 dir = route.DirectionAt(travelled);
                vehicle.Teleport(p, VehicleMath.YawDegrees(VehicleMath.Heading(dir)));
                buffer.Clear();
                int seg = route.SegmentAt(travelled);
                for (int i = seg + 1; i < route.Count; i++) buffer.Add(route[i]);
                vehicle.Drive(buffer, roadSpeed);
                SetState(State.ToField, "Едет на " + fieldName);
                return;
            }
            // Уже пашет: сколько рядов успел (ряд ~ длина / скорость + разворот ~15 с).
            float ploughTime = (travelled - route.Length) / (roadSpeed * 0.7f);
            float rowLength = workMax.y - workMin.y;
            float rowSeconds = rowLength / ploughSpeed + 15f;
            Row = Mathf.Min(RowCount - 1, Mathf.FloorToInt(ploughTime / rowSeconds));
            RowLine(Row, out var start, out var end);
            float into = Mathf.Min(rowLength - 6f, (ploughTime - Row * rowSeconds) * ploughSpeed);
            Vector3 f = (end - start).normalized;
            vehicle.Teleport(start + f * into, VehicleMath.YawDegrees(VehicleMath.Heading(f)));
            // Уже вспаханные ряды — сразу с бороздами.
            for (int i = 0; i < Row; i++)
            {
                RowLine(i, out var a, out var b);
                StampLine(a, b);
            }
            StampLine(start, start + f * into);
            BeginRow(true);
        }

        void SetState(State s, string status)
        {
            Current = s;
            vehicle.Status = status;
        }

        void Park()
        {
            vehicle.Stop();
            vehicle.EngineOn = false;
            vehicle.ExtraLoad = 0f;
            ploughDown = 0f;
            SetState(State.Parked, "Стоит под навесом");
        }

        void BeginRow(bool resume)
        {
            RowLine(Row, out var start, out var end);
            buffer.Clear();
            if (!resume) buffer.Add(start);
            buffer.Add(end);
            vehicle.Drive(buffer, ploughSpeed);
            vehicle.ExtraLoad = 0.7f;
            lastStamp = vehicle.RearAxle;
            SetState(State.Ploughing, $"Пашет {fieldName}: ряд {Row + 1}/{RowCount}");
        }

        void BeginTurn()
        {
            RowLine(Row, out var e0, out var e1);
            Vector3 f = (e1 - e0).normalized;
            buffer.Clear();
            if (Row + 1 >= RowCount)
            {
                // Участок вспахан целиком — заезд на первый ряд заново (борозды остаются).
                Row = 0;
                AppendApproach(buffer);
                vehicle.Drive(buffer, fieldSpeed);
                vehicle.ExtraLoad = 0.15f;
                SetState(State.Turning, "Переезжает к первому ряду");
                EventLog.Add($"{vehicle.displayName}: участок на поле «{fieldName}» вспахан", transform.position, transform);
                return;
            }
            VehicleMath.OmegaTurn(e1, f, Vector3.right, ploughWidth, turnRadius, buffer);
            Row++;
            vehicle.Drive(buffer, fieldSpeed);
            vehicle.ExtraLoad = 0.15f;
            SetState(State.Turning, "Разворачивается на краю поля");
        }

        void GoHome()
        {
            vehicle.Drive(RouteHome(), roadSpeed);
            vehicle.ExtraLoad = 0f;
            SetState(State.ToYard, "Возвращается на машинный двор");
            EventLog.Add($"{vehicle.displayName} закончил пахоту, едет на машинный двор", transform.position, transform);
        }

        void Update()
        {
            using (Marker.Auto())
            {
                UpdatePlough();
                logicTimer -= Time.deltaTime;
                if (logicTimer > 0f) return;
                logicTimer = 0.25f;
                Think();
            }
        }

        void Think()
        {
            switch (Current)
            {
                case State.Parked:
                    if (WorkTime && (lastWorkDay != GameClock.Day || forcedShift) && RoadNetwork.Instance != null)
                    {
                        lastWorkDay = GameClock.Day;
                        if (Row % 2 == 1) Row = (Row + 1) % RowCount;   // день начинаем с ряда, идущего от дороги
                        vehicle.Drive(RouteToField(), roadSpeed);
                        SetState(State.ToField, "Едет на " + fieldName);
                        EventLog.Add($"{vehicle.displayName} выехал на {fieldName}", transform.position, transform);
                    }
                    break;
                case State.ToField:
                    if (!WorkTime) GoHome();
                    else if (vehicle.Arrived) BeginRow(false);
                    break;
                case State.Ploughing:
                    if (vehicle.Arrived)
                    {
                        if (!WorkTime) GoHome();
                        else BeginTurn();
                    }
                    break;
                case State.Turning:
                    if (vehicle.Arrived)
                    {
                        if (!WorkTime) GoHome();
                        else BeginRow(false);
                    }
                    break;
                case State.ToYard:
                    if (vehicle.Arrived)
                    {
                        Park();
                        forcedShift = false;
                        EventLog.Add($"{vehicle.displayName} поставлен под навес", transform.position, transform);
                    }
                    break;
            }
        }

        /// <summary>Плуг опускается только на ряду; за ним — борозды, комья и пыль.</summary>
        void UpdatePlough()
        {
            bool down = Current == State.Ploughing && vehicle.Speed > 0.3f;
            ploughDown = Mathf.MoveTowards(ploughDown, down ? 1f : 0f, Time.deltaTime * 0.8f);
            if (plough != null)
            {
                float raise = 1f - ploughDown;
                plough.localPosition = ploughRest + Vector3.up * (ploughRaiseHeight * raise);
                plough.localRotation = ploughRestRotation * Quaternion.Euler(ploughRaiseDegrees * raise, 0f, 0f);
            }
            if (clodsFx != null)
            {
                var e = clodsFx.emission;
                e.rateOverTime = ploughDown > 0.9f ? 10f + vehicle.Speed * 8f : 0f;
            }
            if (ploughDown > 0.9f)
            {
                Vector3 p = vehicle.RearAxle;
                if ((p - lastStamp).sqrMagnitude > 0.75f * 0.75f)
                {
                    Vector3 back = -vehicle.Forward * ploughBehind;
                    StampLine(lastStamp + back, p + back);
                    lastStamp = p;
                }
            }
            flushTimer -= Time.deltaTime;
            if (flushTimer <= 0f)
            {
                flushTimer = 2f;
                furrows?.Flush();
            }
        }

        // ---------- Борозды (Terrain.SetHeights) ----------

        void EnsureFurrows()
        {
            if (furrows != null) return;
            var terrain = Terrain.activeTerrain;
            if (terrain == null) return;
            furrows = TerrainPatch.Capture(terrain, new Vector3(workMin.x, 0f, workMin.y), new Vector3(workMax.x, 0f, workMax.y));
        }

        /// <summary>
        /// Борозды вдоль отрезка a→b полосой шириной захвата: узел опускается на furrowDepth (чётный столбец)
        /// или на треть (нечётный) — гребни через узел. Только внутри участка пахоты.
        /// </summary>
        void StampLine(Vector3 a, Vector3 b)
        {
            EnsureFurrows();
            if (furrows == null) return;
            float half = Mathf.Max(ploughWidth * 0.5f, furrows.CellX * 0.5f + 0.05f);
            Vector3 lo = Vector3.Min(a, b) - new Vector3(half, 0f, half), hi = Vector3.Max(a, b) + new Vector3(half, 0f, half);
            lo.x = Mathf.Max(lo.x, workMin.x); lo.z = Mathf.Max(lo.z, workMin.y);
            hi.x = Mathf.Min(hi.x, workMax.x); hi.z = Mathf.Min(hi.z, workMax.y);
            if (hi.x < lo.x || hi.z < lo.z) return;
            Vector2Int i0 = furrows.NodeIndex(lo), i1 = furrows.NodeIndex(hi);
            Vector3 ab = b - a;
            ab.y = 0f;
            float len2 = Mathf.Max(1e-4f, ab.sqrMagnitude);
            float scale = furrows.HeightScale;
            bool changed = false;
            for (int j = i0.y; j <= i1.y; j++)
            for (int i = i0.x; i <= i1.x; i++)
            {
                if (!furrows.Contains(i, j)) continue;
                Vector3 p = furrows.NodeWorld(i, j);
                if (p.x < workMin.x || p.x > workMax.x || p.z < workMin.y || p.z > workMax.y) continue;
                float t = Mathf.Clamp01(Vector3.Dot(p - new Vector3(a.x, 0f, a.z), ab) / len2);
                Vector3 q = new Vector3(a.x, 0f, a.z) + ab * t;
                if ((p - q).sqrMagnitude > half * half) continue;
                float depth = ((furrows.x0 + i) % 2 == 0 ? 1f : 0.33f) * furrowDepth;
                furrows.current[j, i] = furrows.original[j, i] - depth / scale;
                changed = true;
            }
            if (changed) furrows.Push(i0.x, i0.y, i1.x, i1.y, true);
        }
    }
}
