using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.AI;

namespace Village.Life
{
    /// <summary>
    /// Часть машины со своим Rigidbody (прицепленное орудие, прицеп): датчики других машин считают её частью
    /// владельца (приоритет проезда), а собственный датчик владельца её не видит.
    /// </summary>
    public interface IVehiclePart
    {
        Vehicle Owner { get; }
    }

    /// <summary>
    /// Колёсная машина под управлением ИИ (трактор, грузовик). Kinematic Rigidbody, движение только в FixedUpdate
    /// (MovePosition/MoveRotation): модель велосипеда для задней оси + pure pursuit по маршруту (см. VehicleMath).
    /// Скорость — минимум из: крейсерской; √(a_бок/κ) на кривизне пути впереди (с запасом на торможение
    /// v = √(v₁² + 2ad)); остановки в конце маршрута; препятствия впереди (BoxCast по жителям, животным,
    /// технике) и закрытого переезда. Задний ход (DriveReverse) — тот же pure pursuit для «виртуальной» машины,
    /// развёрнутой на π: при v &lt; 0 θ̇ = v/L·tg δ, поэтому δ = −δ_pp. Комбайн — с управляемым ЗАДНИМ мостом
    /// (rearSteer): опорная точка — передний ведущий мост, θ̇ = −v/L·tg δ, и снова δ = −δ_pp.
    /// Высота и наклон — по четырём точкам касания колёс с террейном. Колёса крутятся на угол Δφ = Δs / r, передние поворачиваются на δ. NavMeshObstacle режет NavMesh под машиной
    /// (только рядом с камерой — перерезка стоит CPU), Threats пугает животных радиусом ∝ скорости.
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(Rigidbody))]
    public sealed partial class Vehicle : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.Vehicle");
        static readonly List<Vehicle> all = new();
        public static IReadOnlyList<Vehicle> All => all;
        static readonly RaycastHit[] hits = new RaycastHit[16];
        static int nextPriority;

        [Header("Геометрия (корень — земля под серединой задней оси)")]
        public string displayName = "Трактор";
        public float wheelbase = 2.45f;
        public float track = 1.6f;
        [Tooltip("От задней оси до переднего бампера, м.")]
        public float frontOverhang = 3.2f;
        public float halfWidth = 1.0f;
        public float height = 2.6f;
        public Transform wheelFL, wheelFR, wheelRL, wheelRR;
        public float frontRadius = 0.5f, rearRadius = 0.77f;

        [Header("Динамика")]
        public float maxSpeed = 8f;
        public float acceleration = 1.2f;
        public float brakeDeceleration = 3f;
        [Tooltip("Допустимое боковое ускорение в повороте, м/с².")]
        public float lateralAcceleration = 1.8f;
        public float maxSteerDegrees = 35f;
        public float steerRateDegrees = 70f;
        [Tooltip("Дальность упреждения pure pursuit: ld = clamp(min + k·v, min, max).")]
        public float lookAheadMin = 4f, lookAheadGain = 0.7f, lookAheadMax = 14f;
        [Tooltip("Зазор до препятствия при остановке, м.")]
        public float stopGap = 3f;

        [Tooltip("Управляемый задний мост (комбайн): корень — передний ведущий мост, управляемые колёса — wheelRL/RR на базу позади.")]
        public bool rearSteer;
        [Tooltip("Скорость заднего хода, м/с.")]
        public float reverseSpeed = 1.3f;

        [Header("Топливо, л/ч (моточасы игрового времени)")]
        public float idleLitersPerHour = 2f;
        public float fullLitersPerHour = 14f;
        [Tooltip("Свой бак, л (0 — машина расходует прямо со склада FarmStock, как на этапе 3).")]
        public float tankCapacity;

        [Header("Эффекты")]
        public ParticleSystem dustFx;
        public ParticleSystem exhaustFx;
        public EngineSound engine;
        public NavMeshObstacle navObstacle;
        [Tooltip("Резать NavMesh, только если камера ближе, м.")]
        public float carveCameraDistance = 140f;

        public float Speed { get; private set; }
        public float SteerAngle { get; private set; }
        public bool Arrived { get; private set; } = true;
        public bool EngineOn { get; set; }
        /// <summary>Ограничение скорости от водителя (пахота, двор), м/с.</summary>
        public float CruiseSpeed { get; set; } = 8f;
        /// <summary>Дополнительная нагрузка мотора 0..1 (плуг в земле) — для расхода и дыма.</summary>
        public float ExtraLoad { get; set; }
        /// <summary>Что делает (пишет водитель).</summary>
        public string Status { get; set; } = "Стоит";
        /// <summary>Для интерфейса: причина ожидания (переезд, препятствие, топливо) или Status.</summary>
        public string Activity => waitReason ?? Status;
        public RoadPath Path => path;
        public float PathProgress { get; private set; }
        public float RemainingDistance => path != null ? Mathf.Max(0f, path.Length - PathProgress) : 0f;
        /// <summary>Задняя ось на земле (мир).</summary>
        public Vector3 RearAxle => rear;
        public float Heading => theta;
        public Vector3 Forward => VehicleMath.Forward(theta);
        public Vector3 FrontPoint => rear + Forward * frontOverhang;
        public float BlockedSeconds => blockedTime;
        /// <summary>Едет задним ходом по маршруту DriveReverse.</summary>
        public bool Reversing { get; private set; }
        /// <summary>Скорость со знаком: &lt; 0 — задний ход, м/с.</summary>
        public float SignedSpeed => Reversing ? -Speed : Speed;
        /// <summary>Топливо в баке, л (при tankCapacity = 0 — остаток на складе).</summary>
        public float TankLiters
        {
            get => tankCapacity > 0f ? tank : FarmStock.FuelLiters;
            set => tank = Mathf.Clamp(value, 0f, tankCapacity);
        }
        /// <summary>Заполнение бака 0..1 (без своего бака — 1).</summary>
        public float Fuel01 => tankCapacity > 0f ? tank / tankCapacity : 1f;

        Rigidbody body;
        Terrain terrain;
        RoadPath path;
        int hint;
        Vector3 rear;        // задняя ось в плоскости XZ
        float theta;         // курс, рад (от +X против часовой)
        float spinFront, spinRear, sensorTimer, carveTimer, effectsTimer, obstacleDistance = float.MaxValue;
        float blockedTime, clearTime;
        bool creeping;
        string waitReason;
        int priority;
        Vehicle blockedBy;
        Threats.Source threat;
        Camera cam;
        float tank;

        void Awake()
        {
            priority = ++nextPriority;
            body = GetComponent<Rigidbody>();
            body.isKinematic = true;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            terrain = Terrain.activeTerrain;
            rear = transform.position;
            rear.y = 0f;
            theta = VehicleMath.ThetaFromYaw(transform.eulerAngles.y);
            tank = tankCapacity;
            if (navObstacle != null)
            {
                navObstacle.carving = false;
                navObstacle.carveOnlyStationary = false;
                navObstacle.carvingMoveThreshold = 0.5f;
                navObstacle.carvingTimeToStationary = 0.5f;
            }
        }

        void OnEnable()
        {
            all.Add(this);
            threat = Threats.Register(transform, 0f);
        }

        void OnDisable()
        {
            all.Remove(this);
            Threats.Unregister(threat);
            threat = null;
        }

        /// <summary>Переставить машину: задняя ось в точку, рыскание yawDeg (Unity, от +Z по часовой).</summary>
        public void Teleport(Vector3 rearAxle, float yawDeg)
        {
            rear = new Vector3(rearAxle.x, 0f, rearAxle.z);
            theta = VehicleMath.ThetaFromYaw(yawDeg);
            Speed = 0f;
            SteerAngle = 0f;
            ApplyPose(true);
        }

        /// <summary>Поехать по маршруту (точки XZ мира). Скорость не выше cruise.</summary>
        public void Drive(List<Vector3> points, float cruise)
        {
            // Смена направления — только с места (остаток скорости заднего хода не «переворачивается» вперёд).
            if (Reversing) Speed = 0f;
            Reversing = false;
            path ??= new RoadPath();
            path.Clear();
            path.Add(rear);
            path.AddRange(points);
            hint = 0;
            PathProgress = 0f;
            CruiseSpeed = cruise;
            Arrived = path.Length < 0.3f;
            EngineOn = true;
            blockedTime = 0f;
        }

        /// <summary>
        /// Задним ходом по точкам (опорная точка — задняя ось; машина смотрит против движения). Для подъезда
        /// к орудию: путь — зеркало «отъезда» от точки сцепки (прямая + дуга), см. FieldMath.ReverseApproach.
        /// </summary>
        public void DriveReverse(List<Vector3> points, float speed)
        {
            if (!Reversing) Speed = 0f;
            Drive(points, Mathf.Min(speed, reverseSpeed));
            Reversing = true;
        }

        public void Stop()
        {
            path?.Clear();
            Arrived = true;
        }

        /// <summary>Заправить бак со склада FarmStock; возвращает залитые литры.</summary>
        public float Refuel()
        {
            if (tankCapacity <= 0f) return 0f;
            float liters = Mathf.Min(tankCapacity - tank, FarmStock.FuelLiters);
            tank += liters;
            FarmStock.FuelLiters -= liters;
            return liters;
        }

        void FixedUpdate()
        {
            using (Marker.Auto())
            {
                float dt = Time.fixedDeltaTime;
                float vTarget = 0f, delta = 0f;
                waitReason = null;
                if (path != null && !Arrived && path.Count >= 2)
                {
                    PathProgress = path.Project(rear, ref hint);
                    float remaining = path.Length - PathProgress;

                    // Pure pursuit: точка на ld впереди; за концом пути — продолжение последнего отрезка.
                    float ld = Mathf.Clamp(lookAheadMin + lookAheadGain * Speed, lookAheadMin, lookAheadMax);
                    if (Reversing) ld = Mathf.Max(2.5f, ld * 0.6f);
                    Vector3 target = remaining > ld
                        ? path.PointAt(PathProgress + ld)
                        : path.End + path.DirectionAt(path.Length) * (ld - remaining);
                    // Задний ход — pure pursuit для машины, развёрнутой на π; задний управляемый мост — та же
                    // смена знака (см. summary). Оба случая вместе знак не меняют.
                    float heading = Reversing ? theta + Mathf.PI : theta;
                    delta = VehicleMath.PurePursuit(rear, heading, target, Mathf.Abs(wheelbase), out _, out float alpha);
                    if (Reversing != rearSteer) delta = -delta;

                    vTarget = Mathf.Min(CruiseSpeed, Reversing ? reverseSpeed : maxSpeed);
                    // Цель сбоку или позади — разворот на полном руле: не быстрее 2,5 м/с (9 км/ч).
                    if (Mathf.Abs(alpha) > Mathf.PI * 0.4f) vTarget = Mathf.Min(vTarget, 2.5f);
                    vTarget = Mathf.Min(vTarget, PreviewLimit(PathProgress, ld));
                    // Остановка в конце маршрута: v = √(2ad), у самой точки — медленный подкат.
                    float vEnd = VehicleMath.BrakingSpeed(0f, remaining - 0.2f, brakeDeceleration * 0.6f);
                    vTarget = Mathf.Min(vTarget, Mathf.Max(vEnd, remaining > 0.4f ? 0.6f : 0f));
                    if (remaining < 0.35f && Speed < 1f)
                    {
                        Arrived = true;
                        vTarget = 0f;
                    }
                }

                if (!Reversing) vTarget = Mathf.Min(vTarget, ObstacleLimit(dt));
                if (TankLiters <= 0f)
                {
                    if (tankCapacity <= 0f) FarmStock.FuelLiters = 0f;
                    vTarget = 0f;
                    waitReason = tankCapacity > 0f ? "Пустой бак" : "Нет топлива";
                }

                float accel = vTarget > Speed ? acceleration : brakeDeceleration;
                Speed = Mathf.MoveTowards(Speed, vTarget, accel * dt);
                float maxSteer = maxSteerDegrees * Mathf.Deg2Rad;
                delta = Mathf.Clamp(delta, -maxSteer, maxSteer);
                SteerAngle = Mathf.MoveTowards(SteerAngle, Arrived ? SteerAngle : delta, steerRateDegrees * Mathf.Deg2Rad * dt);

                // Задний управляемый мост: θ̇ = −v/L·tg δ — тот же шаг велосипеда с −δ.
                VehicleMath.Step(ref rear, ref theta, SignedSpeed, rearSteer ? -SteerAngle : SteerAngle, wheelbase, dt);
                if (Arrived && Speed < 0.01f) Reversing = false;
                ApplyPose(false);
                Consume(dt);
                UpdateThreat();
            }
        }

        /// <summary>Предпросмотр пути: повороты (v ≤ √(a/κ)) и закрытый переезд впереди.</summary>
        float PreviewLimit(float s, float ld)
        {
            float limit = float.MaxValue;
            float horizon = Speed * Speed / (2f * brakeDeceleration * 0.5f) + ld + 12f;
            float window = Mathf.Max(4f, Mathf.Min(ld, 8f));
            float aBrake = brakeDeceleration * 0.5f;
            bool crossingKnown = RailCrossing.Closed && RailCrossing.Position != Vector3.zero;
            bool frontInside = crossingKnown && FlatDistance(FrontPoint, RailCrossing.Position) < RailCrossing.HoldDistance;
            for (float d = 0f; d <= horizon; d += 2f)
            {
                if (s + d > path.Length) break;
                float kappa = path.CurvatureAt(s + d, window);
                float vc = VehicleMath.CornerSpeed(kappa, lateralAcceleration);
                if (vc < limit) limit = Mathf.Min(limit, VehicleMath.BrakingSpeed(vc, d - ld * 0.5f, aBrake));
                if (crossingKnown && !frontInside &&
                    FlatDistance(path.PointAt(s + d + frontOverhang), RailCrossing.Position) < RailCrossing.HoldDistance)
                {
                    // Стоп-линия: передний бампер за 1 м до зоны переезда.
                    float stopDistance = Mathf.Max(0f, d - 1f);
                    limit = Mathf.Min(limit, stopDistance < 0.3f ? 0f : VehicleMath.BrakingSpeed(0f, stopDistance, brakeDeceleration * 0.7f));
                    if (Speed < 0.5f) waitReason = "Ждёт у закрытого переезда";
                    break;
                }
            }
            return limit;
        }

        static float FlatDistance(Vector3 a, Vector3 b)
        {
            a.y = b.y = 0f;
            return Vector3.Distance(a, b);
        }

        /// <summary>
        /// Датчик впереди: BoxCast шириной машины от переднего бампера на тормозной путь + зазор. Препятствие —
        /// всё «живое» с Rigidbody (техника, поезд, скот) и жители; статика (дома, заборы) игнорируется — её
        /// объезжает сам маршрут. Взаимная блокировка двух машин разрешается по порядковому приоритету.
        /// Если житель/животное стоит перед машиной дольше 12 с — машина медленно протискивается.
        /// </summary>
        float ObstacleLimit(float dt)
        {
            sensorTimer -= dt;
            if (sensorTimer <= 0f)
            {
                sensorTimer = 0.1f;
                obstacleDistance = Sense(out var other, out creeping);
                blockedBy = other;
            }
            if (obstacleDistance == float.MaxValue)
            {
                if (creeping) return 1f;
                clearTime += dt;
                if (clearTime > 2f) blockedTime = 0f;
                return float.MaxValue;
            }
            clearTime = 0f;
            float free = obstacleDistance - stopGap;
            float v = free <= 0f ? 0f : VehicleMath.BrakingSpeed(0f, free, brakeDeceleration);
            if (v < 0.3f && !Arrived)
            {
                blockedTime += dt;
                waitReason = blockedBy != null ? "Пропускает технику" : "Ждёт, пока освободят дорогу";
            }
            return v;
        }

        float Sense(out Vehicle blocker, out bool creep)
        {
            blocker = null;
            creep = false;
            if (Speed < 0.05f && (path == null || Arrived)) return float.MaxValue;
            Vector3 fwd = Forward;
            float range = Speed * Speed / (2f * brakeDeceleration) + stopGap + 6f;
            Vector3 origin = transform.position + transform.up * (height * 0.5f) + fwd * (frontOverhang - 0.6f);
            var half = new Vector3(halfWidth, height * 0.35f, 0.5f);
            int n = Physics.BoxCastNonAlloc(origin, half, fwd, hits, Quaternion.LookRotation(fwd), range,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                var col = hits[i].collider;
                var rb = col.attachedRigidbody;
                if (rb == body || hits[i].distance <= 0f) continue;
                bool villager = rb == null && col.GetComponentInParent<Villager>() != null;
                if (rb == null && !villager) continue;   // статика: дома, заборы, террейн
                var vehicle = rb != null ? rb.GetComponent<Vehicle>() : null;
                // Прицепленное орудие/прицеп — часть своей машины: своё не видим, чужое — как машину-владельца.
                if (vehicle == null && rb != null && rb.TryGetComponent<IVehiclePart>(out var part) && part.Owner != null)
                {
                    if (part.Owner == this) continue;
                    vehicle = part.Owner;
                }
                if (vehicle != null && vehicle.blockedBy == this && priority < vehicle.priority) continue;   // у меня приоритет
                // «Мелкие» препятствия (люди, скот, реквизит) после 12 с ожидания объезжаем ползком.
                bool small = vehicle == null && col.bounds.size.sqrMagnitude < 25f;
                // Брошенный на дороге реквизит (тюк, бочка — Dynamic Rigidbody) сам не уйдёт: машина не толкает
                // его перед собой, а сталкивает на обочину — импульс вбок, в сторону центра предмета от оси машины.
                // Sense вызывается из FixedUpdate, поэтому сила приложена в физическом шаге.
                if (small && rb != null && !rb.isKinematic && hits[i].distance < 1.5f)
                {
                    Vector3 side = new(fwd.z, 0f, -fwd.x);
                    if (Vector3.Dot(rb.worldCenterOfMass - transform.position, side) < 0f) side = -side;
                    rb.AddForce(side * 2.5f + Vector3.up * 0.5f, ForceMode.VelocityChange);
                    continue;
                }
                if (small && blockedTime > 12f)
                {
                    creep = true;
                    continue;
                }
                if (hits[i].distance < best)
                {
                    best = hits[i].distance;
                    blocker = vehicle;
                }
            }
            return best;
        }

        /// <summary>
        /// Поза по террейну: высоты под четырьмя колёсами → продольный наклон из разности высот передней и задней
        /// оси, поперечный — из разности левых и правых колёс; up = forward × right.
        /// </summary>
        void ApplyPose(bool teleport)
        {
            Vector3 f = VehicleMath.Forward(theta), r = new(f.z, 0f, -f.x);
            float hw = track * 0.5f;
            float hRL = Ground(rear - r * hw), hRR = Ground(rear + r * hw);
            // Вторая ось: у обычной машины — на базу впереди, у комбайна (rearSteer) — на базу позади.
            float axleSign = rearSteer ? -1f : 1f;
            Vector3 front = rear + f * (wheelbase * axleSign);
            float hFL = Ground(front - r * hw), hFR = Ground(front + r * hw);
            float hRear = (hRL + hRR) * 0.5f, hFront = (hFL + hFR) * 0.5f;
            float hLeft = (hRL + hFL) * 0.5f, hRight = (hRR + hFR) * 0.5f;
            Vector3 fwd3 = (f * wheelbase + Vector3.up * ((hFront - hRear) * axleSign)).normalized;
            Vector3 right3 = (r * track + Vector3.up * (hRight - hLeft)).normalized;
            Vector3 up = Vector3.Cross(fwd3, right3).normalized;
            var rot = Quaternion.LookRotation(fwd3, up);
            var pos = new Vector3(rear.x, hRear, rear.z);
            if (teleport || body == null)
            {
                transform.SetPositionAndRotation(pos, rot);
                if (body != null)
                {
                    body.position = pos;
                    body.rotation = rot;
                }
            }
            else
            {
                body.MovePosition(pos);
                body.MoveRotation(rot);
            }
        }

        float Ground(Vector3 p)
        {
            if (terrain == null) return transform.position.y;
            return terrain.SampleHeight(p) + terrain.GetPosition().y;
        }

        void Consume(float dt)
        {
            if (!EngineOn) return;
            // Расход по реальному времени работы мотора (dt / 3600 ч), а не по игровым часам: машина едет с
            // настоящей скоростью (м/с), а игровой час — всего 60 с, поэтому литры на километр и на гектар были
            // бы в 60 раз больше настоящих (МТЗ сжигал бак 130 л за 3 км, комбайн вставал посреди загона).
            float load = Mathf.Clamp01(Speed / Mathf.Max(0.1f, maxSpeed) * 0.6f + ExtraLoad);
            float litersPerHour = Mathf.Lerp(idleLitersPerHour, fullLitersPerHour, load);
            float liters = litersPerHour * dt / 3600f;
            if (tankCapacity > 0f) tank = Mathf.Max(0f, tank - liters);
            else FarmStock.FuelLiters = Mathf.Max(0f, FarmStock.FuelLiters - liters);
        }

        void UpdateThreat()
        {
            if (threat == null) return;
            // Техника страшна в радиусе 3 м + 1,5 с пути; заглушённая — нет.
            threat.radius = EngineOn ? 3f + 1.5f * Speed : 0f;
        }

        void Update()
        {
            float dt = Time.deltaTime;
            // Колёса: угол поворота Δφ = Δs / r (в градусах), передние ещё и на угол δ (δ > 0 — влево, в Unity это −Y).
            spinRear = (spinRear + SignedSpeed * dt / Mathf.Max(0.1f, rearRadius) * Mathf.Rad2Deg) % 360f;
            spinFront = (spinFront + SignedSpeed * dt / Mathf.Max(0.1f, frontRadius) * Mathf.Rad2Deg) % 360f;
            var steer = Quaternion.Euler(0f, -SteerAngle * Mathf.Rad2Deg, 0f);
            var front = Quaternion.Euler(spinFront, 0f, 0f);
            var back = Quaternion.Euler(spinRear, 0f, 0f);
            // Поворачиваются передние колёса, у комбайна (rearSteer) — задние.
            var steerFront = rearSteer ? Quaternion.identity : steer;
            var steerRear = rearSteer ? steer : Quaternion.identity;
            if (wheelFL != null) wheelFL.localRotation = steerFront * front;
            if (wheelFR != null) wheelFR.localRotation = steerFront * front;
            if (wheelRL != null) wheelRL.localRotation = steerRear * back;
            if (wheelRR != null) wheelRR.localRotation = steerRear * back;

            effectsTimer -= dt;
            if (effectsTimer <= 0f)
            {
                effectsTimer = 0.25f;
                UpdateEffects();
            }
            carveTimer -= dt;
            if (carveTimer <= 0f)
            {
                carveTimer = 1f;
                UpdateCarving();
            }
        }

        void UpdateEffects()
        {
            if (engine != null)
            {
                engine.Running = EngineOn;
                engine.Rpm01 = Mathf.Clamp01(Speed / Mathf.Max(0.1f, maxSpeed) * 0.7f + ExtraLoad * 0.5f);
            }
            if (exhaustFx != null)
            {
                var e = exhaustFx.emission;
                e.rateOverTime = EngineOn ? 3f + 10f * Mathf.Clamp01(ExtraLoad + Speed / Mathf.Max(0.1f, maxSpeed) * 0.5f) : 0f;
            }
            if (dustFx != null)
            {
                var e = dustFx.emission;
                e.rateOverTime = Speed > 1.5f ? Speed * 2.5f : 0f;
            }
        }

        void UpdateCarving()
        {
            if (navObstacle == null) return;
            if (cam == null) cam = Camera.main;
            bool near = cam != null && (cam.transform.position - transform.position).sqrMagnitude < carveCameraDistance * carveCameraDistance;
            // На скорости перерезаем реже: порог сдвига растёт со скоростью (меньше перестроек тайлов NavMesh).
            navObstacle.carvingMoveThreshold = Mathf.Max(0.5f, Speed * 0.3f);
            if (navObstacle.carving != near) navObstacle.carving = near;
        }

#if UNITY_EDITOR
        void OnDrawGizmosSelected()
        {
            if (path == null || path.Count < 2) return;
            Gizmos.color = Color.green;
            float y = transform.position.y + 0.5f;
            for (int i = 0; i < path.Count - 1; i++)
                Gizmos.DrawLine(path[i] + Vector3.up * y, path[i + 1] + Vector3.up * y);
        }
#endif
    }
}
