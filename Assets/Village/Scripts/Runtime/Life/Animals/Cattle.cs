using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    public enum CattleKind { Cow, Calf, Bull }

    /// <summary>
    /// Корова, телёнок или бык — GameObject с LODGroup, kinematic Rigidbody и CapsuleCollider (для клика и
    /// триггеров загонов) и умным объектом SmartObject kind Cow («Погладить», «Подоить», «Осмотреть»).
    /// Ходит «за морковкой» по пути NavMesh (PathFollower) или по прямой к точке маршрута; решения принимает CattleHerd.
    /// Потребности 0…100 (100 — всё хорошо): сытость, вода, отдых, дойка («пора доиться» при низком значении).
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(Rigidbody))]
    public sealed partial class Cattle : MonoBehaviour
    {
        public static readonly List<Cattle> All = new();
        public static readonly string[] NeedNames = { "Сытость", "Вода", "Отдых", "Дойка" };

        public enum Place { Pen, Slots, Meadow, Area, Travel }

        public CattleKind kind;
        public string nickname = "Зорька";
        public QuadrupedRig rig;
        public SmartObject smart;
        [Header("Тело и шаг")]
        public float radius = 0.5f;
        [Tooltip("Расстояние от центра до центров передней и задней «окружностей» тела.")]
        public float halfLength = 0.6f;
        public float walkSpeed = 1.3f;
        public float runSpeed = 2.6f;
        public float turnRate = 100f;

        public readonly float[] needs = { 80f, 80f, 80f, 70f };

        public string StateText { get; internal set; } = "Стоит";
        public Place CurrentPlace { get; internal set; } = Place.Area;
        public Place Destination { get; internal set; } = Place.Area;
        public bool Walking => speed > 0.05f;
        public float Fear { get; internal set; }

        internal readonly List<Vector3> route = new();
        internal int routeIndex;
        internal readonly PathFollower follower = new();
        internal bool usingPath;
        internal Vector3 carrot;
        internal float heading, speed, wantSpeed, brake = 1f;
        internal QuadrupedRig.Pose pose;
        internal float timer, lag;
        internal int slot = -1, spot = -1, index;
        internal bool resting;
        internal float blocked, squeeze;

        void Awake()
        {
            if (rig == null) rig = GetComponent<QuadrupedRig>();
            if (smart == null) smart = GetComponent<SmartObject>();
            var body = GetComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            heading = transform.eulerAngles.y;
        }

        void OnEnable() => All.Add(this);
        void OnDisable() => All.Remove(this);

        public string Title => kind switch
        {
            CattleKind.Bull => $"Бык {nickname}",
            CattleKind.Calf => $"Телёнок {nickname}",
            _ => $"Корова {nickname}",
        };

        /// <summary>Строка для интерфейса: кто, что делает, потребности.</summary>
        public string Describe()
        {
            var sb = new System.Text.StringBuilder(Title).Append(" — ").Append(StateText);
            int n = kind == CattleKind.Cow ? 4 : 3;
            for (int i = 0; i < n; i++) sb.Append(i == 0 ? "\n" : ", ").Append(NeedNames[i]).Append(' ').Append(Mathf.RoundToInt(needs[i]));
            return sb.ToString();
        }

        /// <summary>Центры передней и задней окружностей тела — для разведения животных друг от друга.</summary>
        public void BodyCircles(out Vector3 front, out Vector3 back)
        {
            float rad = heading * Mathf.Deg2Rad;
            var f = new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad)) * halfLength * transform.localScale.x;
            Vector3 p = transform.position;
            front = p + f;
            back = p - f;
        }

        public float Radius => radius * transform.localScale.x;
        public float Speed => speed;

        // ---------- Маршрут ----------

        /// <summary>Пойти по точкам маршрута; каждый отрезок — путём NavMesh, если он есть, иначе по прямой.</summary>
        internal void Go(List<Vector3> points, Place destination, float pace)
        {
            route.Clear();
            route.AddRange(points);
            routeIndex = 0;
            Destination = destination;
            CurrentPlace = Place.Travel;
            wantSpeed = pace;
            resting = false;
            BeginLeg();
        }

        /// <summary>Пойти к одной точке внутри своей области (без смены места).</summary>
        internal void Walk(Vector3 point, float pace)
        {
            route.Clear();
            route.Add(point);
            routeIndex = 0;
            Destination = CurrentPlace;
            wantSpeed = pace;
            BeginLeg();
        }

        public bool HasRoute => routeIndex < route.Count;

        void BeginLeg()
        {
            usingPath = false;
            carrot = transform.position;
            if (routeIndex >= route.Count) return;
            Vector3 target = route[routeIndex];
            target.y = AnimalWorld.GroundHeight(target);
            route[routeIndex] = target;
            // Короткие отрезки и отрезки без NavMesh — по прямой; иначе путь NavMesh, по нему бежит «морковка».
            if ((target - transform.position).sqrMagnitude > 9f && follower.Plan(transform.position, target, 4f) && !follower.Partial)
                usingPath = true;
            else carrot = target;
        }

        /// <summary>
        /// Кадр движения: «морковка» уходит вперёд по пути на lookahead метров, животное поворачивает к ней и идёт
        /// вдоль курса. Возвращает пройденное расстояние (для фазы шага).
        /// </summary>
        internal float Move(float dt, float paceScale)
        {
            const float lookahead = 2.2f;
            Vector3 pos = transform.position;
            if (HasRoute)
            {
                if (usingPath)
                {
                    float gap = Flat(carrot - pos);
                    if (gap < lookahead && follower.HasPath) carrot = follower.Advance(carrot, lookahead - gap, out _);
                    if (!follower.HasPath && Flat(carrot - pos) < 0.6f) NextLeg();
                }
                else if (Flat(carrot - pos) < (routeIndex < route.Count - 1 ? 1.2f : 0.35f)) NextLeg();
            }

            float want = HasRoute ? wantSpeed * walkSpeed * paceScale * brake : 0f;     // wantSpeed — темп в долях шага
            var target = HasRoute ? carrot : pos;
            Vector3 next = AnimalSteer.Step(pos, ref heading, ref speed, target, want, turnRate, 1.5f, dt, halfLength * 0.5f, out float travelled);
            next.y = AnimalWorld.GroundHeight(next);
            transform.SetPositionAndRotation(next, Quaternion.Euler(0f, heading, 0f));
            return travelled;
        }

        void NextLeg()
        {
            routeIndex++;
            if (routeIndex >= route.Count)
            {
                route.Clear();
                routeIndex = 0;
                CurrentPlace = Destination;
                return;
            }
            BeginLeg();
        }

        /// <summary>Повернуться на месте к направлению yaw (в стойле — мордой к стене коровника).</summary>
        internal float TurnTo(float yaw, float dt)
        {
            float delta = Mathf.DeltaAngle(heading, yaw);
            float step = Mathf.Clamp(delta, -turnRate * 0.5f * dt, turnRate * 0.5f * dt);
            heading += step;
            transform.rotation = Quaternion.Euler(0f, heading, 0f);
            return Mathf.Abs(step) * Mathf.Deg2Rad * halfLength * 0.5f;
        }

        internal void StopRoute()
        {
            route.Clear();
            routeIndex = 0;
            follower.Clear();
        }

        static float Flat(Vector3 v) => Mathf.Sqrt(v.x * v.x + v.z * v.z);
    }
}
