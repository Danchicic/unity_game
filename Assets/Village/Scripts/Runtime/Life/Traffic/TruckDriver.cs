using System;
using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Village.Life
{
    /// <summary>
    /// ИИ-водитель зерновоза: днём ездит по замкнутой петле машинный двор (заправка) → ток (погрузка) →
    /// автовесы у элеватора (взвешивание 1–2 мин, выгрузка) → центр → машинный двор. Между остановками —
    /// маршрут по дорожной сети через промежуточные точки (они задают направление объезда, чтобы машине
    /// не нужно было разворачиваться на месте). Ночью стоит на машинном дворе с заглушённым мотором.
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(Vehicle))]
    public sealed partial class TruckDriver : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.TruckDriver");

        [Serializable]
        public sealed class Waypoint
        {
            public string name;
            public Vector3 point;
            [Tooltip("Стоянка, с (масштабированного времени); 0 — проезд без остановки. y — разброс до.")]
            public Vector2 waitSeconds;
            public Kind kind;
        }

        public enum Kind { Pass, Garage, Load, Weigh, Stop }

        public Waypoint[] loop;
        [Tooltip("С какой точки петли начинать при загрузке сцены.")]
        public int spawnIndex = 1;
        public float roadSpeed = 9f;
        public float workFrom = 7f, workTo = 19f;
        [Tooltip("Тара и груз зерна, т.")]
        public float tareTons = 4.3f, loadTons = 5.2f;

        Vehicle vehicle;
        int index;           // точка петли, к которой едем (или на которой стоим)
        float wait, logicTimer;
        bool waiting, loaded, parked;
        readonly List<Vector3> buffer = new();

        public string Target => loop != null && loop.Length > 0 ? loop[index].name : "";

        void Awake() => vehicle = GetComponent<Vehicle>();

        /// <summary>Прервать стоянку и ехать к следующей точке (для теста; ночью — тоже).</summary>
        public void LeaveNow()
        {
            wait = 0f;
            forceDay = true;
        }

        bool forceDay;

        void Start()
        {
            if (loop == null || loop.Length < 2) return;
            index = Mathf.Clamp(spawnIndex, 0, loop.Length - 1);
            var here = loop[index];
            var next = loop[(index + 1) % loop.Length];
            Vector3 dir = next.point - here.point;
            if (RoadNetwork.Instance != null)
            {
                var route = RoadNetwork.Instance.FindPath(here.point, next.point);
                if (route.Count >= 2) dir = route[1] - route[0];
            }
            vehicle.Teleport(here.point, VehicleMath.YawDegrees(VehicleMath.Heading(dir)));
            Arrive();
        }

        /// <summary>Маршрут от текущей позиции до следующей остановки через точки-проезды.</summary>
        void DriveToNextStop()
        {
            buffer.Clear();
            Vector3 from = vehicle.RearAxle;
            int i = index;
            do
            {
                i = (i + 1) % loop.Length;
                if (RoadNetwork.Instance != null)
                {
                    var leg = RoadNetwork.Instance.FindPath(from, loop[i].point);
                    // Стыкуем ноги без повторов: первая точка ноги совпадает с последней предыдущей.
                    for (int k = buffer.Count > 0 ? 1 : 0; k < leg.Count; k++) buffer.Add(leg[k]);
                }
                else buffer.Add(loop[i].point);
                from = loop[i].point;
            } while (loop[i].kind == Kind.Pass && i != index);
            index = i;
            vehicle.Drive(buffer, roadSpeed);
            vehicle.Status = loaded ? $"Везёт зерно ({loadTons:0.0} т) → {loop[index].name}" : $"Едет → {loop[index].name}";
        }

        void Arrive()
        {
            var wp = loop[index];
            wait = Random.Range(wp.waitSeconds.x, Mathf.Max(wp.waitSeconds.x, wp.waitSeconds.y));
            waiting = true;
            switch (wp.kind)
            {
                case Kind.Load:
                    loaded = true;
                    vehicle.Status = $"Погрузка на току: {wp.name}";
                    break;
                case Kind.Weigh:
                    vehicle.Status = "Взвешивание на автовесах";
                    EventLog.Add($"{vehicle.displayName} на весовой: брутто {tareTons + (loaded ? loadTons : 0f):0.0} т", transform.position, transform);
                    // После весов зерно уходит в элеватор: нетто = брутто − тара пополняет склад, из которого грузится поезд.
                    if (loaded) FarmStock.GrainTons += loadTons;
                    loaded = false;
                    break;
                case Kind.Garage:
                    vehicle.Status = "Заправка на машинном дворе";
                    break;
                default:
                    vehicle.Status = $"Остановка: {wp.name}";
                    break;
            }
        }

        void Update()
        {
            using (Marker.Auto())
            {
                if (loop == null || loop.Length < 2) return;
                if (waiting) wait -= Time.deltaTime;
                logicTimer -= Time.deltaTime;
                if (logicTimer > 0f) return;
                logicTimer = 0.25f;

                bool work = forceDay || GameClock.InWindow(workFrom, workTo);
                if (waiting)
                {
                    // Ночью — стоим на машинном дворе с заглушённым мотором.
                    if (!work && loop[index].kind == Kind.Garage)
                    {
                        if (!parked)
                        {
                            parked = true;
                            vehicle.EngineOn = false;
                            vehicle.Status = "Стоит на машинном дворе";
                        }
                        return;
                    }
                    if (wait > 0f) return;
                    waiting = false;
                    parked = false;
                    forceDay = false;
                    DriveToNextStop();
                    return;
                }
                if (vehicle.Arrived) Arrive();
            }
        }
    }
}
