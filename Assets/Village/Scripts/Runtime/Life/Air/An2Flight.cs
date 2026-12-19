using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Ан-2 — авиахимобработка южного поля (большой объект практики 6–7). Kinematic Rigidbody, вся кинематика
    /// в FixedUpdate. Цикл: запуск мотора → руление из-под навеса → разворот против ветра (по Wind, как по
    /// «колдуну»: взлёт навстречу ветру) → разбег с ускорением до 80 км/ч (s = v²/2a), на ~40 км/ч поднимается
    /// хвост → отрыв, набор 3 м/с → круг над деревней по сплайну Катмулла — Рома с креном φ = atg(v²κ/g)
    /// → проходы над полем на 5–10 м с распылом, который сносит ветер → заход по глиссаде 4° (h = d·tg 4°),
    /// выравнивание, касание с пылью, пробег → руление обратно и разворот под навесом.
    /// Вылет — раз в 2 игровых дня в 11:00 (первый — в день 1) или по приказу игрока (LifeOrders.An2Requested).
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(Rigidbody))]
    public sealed partial class An2Flight : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.An2Flight");

        public enum Phase { Parked, EngineStart, TaxiOut, LineUp, RunUp, TakeoffRoll, Airborne, Rollout, TaxiIn, ParkTurn, Shutdown }

        [Header("Аэродром (мир)")]
        public Vector3 parkPoint;
        [Tooltip("Рыскание на стоянке (нос из-под навеса), град.")]
        public float parkYaw;
        [Tooltip("Руление от стоянки до западного торца полосы.")]
        public Vector3[] taxiPath;
        public Vector3 runwayWest, runwayEast;
        [Tooltip("Отступ точки старта и точки касания от торца, м.")]
        public float thresholdMargin = 15f, touchdownMargin = 70f;
        [Tooltip("Посадка на запад (ветер с запада): касание дальше от восточного торца — для захода с востока мало места до края карты.")]
        public float touchdownMarginReverse = 260f;
        [Tooltip("Длина посадочной прямой при заходе «коробочкой», м.")]
        public float finalLength = 230f;

        [Header("Поле и круг (мир)")]
        public Vector2 fieldMin, fieldMax;
        public int sprayPasses = 4;
        public float sprayAgl = 7f;
        [Tooltip("Круг над деревней: XZ мира, y — высота над землёй.")]
        public Vector3[] circuit;

        [Header("Лётные данные")]
        public float takeoffAcceleration = 1.6f;
        public float liftoffSpeed = 22.2f;          // 80 км/ч
        public float tailUpSpeed = 11f;             // ~40 км/ч
        public float climbRate = 3f;
        public float sinkRate = 4f;
        public float cruiseSpeed = 42f;
        public float sprayingSpeed = 36f;
        public float turnSpeed = 31f;
        public float approachSpeed = 28f;
        public float touchdownSpeed = 23f;
        public float glideDegrees = 4f;
        public float flareHeight = 6f;
        public float rolloutDeceleration = 2.2f;
        public float taxiSpeed = 5f;
        public float maxBankDegrees = 55f;
        [Tooltip("Радиус разворотов над полем, м.")]
        public float turnRadius = 110f;
        public float rollRateDegrees = 30f;

        [Header("Модель")]
        public Transform propeller;
        public Transform wheelLeft, wheelRight, wheelTail;
        public float wheelRadius = 0.4f, tailWheelRadius = 0.18f;
        [Tooltip("Стояночный угол: нос вверх, пока хвостовое колесо на земле, град.")]
        public float tailDownPitch = 11f;
        public ParticleSystem sprayFx, dustFx, exhaustFx;
        public EngineSound engine;

        [Header("Расписание")]
        public int firstFlightDay = 1;
        public float flightHour = 11f;
        public int everyDays = 2;

        public Phase Current { get; private set; } = Phase.Parked;
        public float Speed { get; private set; }
        public float Altitude => transform.position.y - Ground(transform.position);
        public float BankDegrees => bank * Mathf.Rad2Deg;
        public bool Spraying { get; private set; }
        public FlightRoute Route => route;
        public string Status { get; private set; } = "На стоянке под навесом";

        Rigidbody body;
        Terrain terrain;
        Threats.Source threat;
        FlightRoute route;
        RoadPath ground;
        int groundHint, nextFlightDay;
        float theta, pitch, bank, s, vy, rpm, rpmTarget, timer, propAngle, wheelAngle, fxTimer;
        float targetTheta, approachS, touchdownS;
        Vector3 pos;          // точка между основными колёсами (мир)
        int dir = 1;          // +1 — взлёт на восток, −1 — на запад
        bool sprayLogged;
        readonly List<Vector3> buffer = new();

        Vector3 RunwayAxis => (runwayEast - runwayWest).normalized;

        void Awake()
        {
            body = GetComponent<Rigidbody>();
            body.isKinematic = true;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            terrain = Terrain.activeTerrain;
            nextFlightDay = firstFlightDay;
            pos = parkPoint;
            theta = VehicleMath.ThetaFromYaw(parkYaw);
            pitch = tailDownPitch;
            pos.y = Ground(pos);
            transform.SetPositionAndRotation(pos, Pose());
        }

        void OnEnable()
        {
            threat = Threats.Register(transform, 0f);
            if (Current == Phase.Parked) LifeOrders.An2Requested += OnOrder;
        }

        void OnDisable()
        {
            LifeOrders.An2Requested -= OnOrder;
            Threats.Unregister(threat);
            threat = null;
        }

        void OnOrder() => FlyNow();

        /// <summary>Немедленный вылет (для теста и по приказу игрока). false — самолёт уже в работе.</summary>
        public bool FlyNow()
        {
            if (Current != Phase.Parked) return false;
            LifeOrders.An2Requested -= OnOrder;   // пока летаем — приказ принять некому
            nextFlightDay = GameClock.Day + everyDays;
            // Взлёт навстречу ветру: если ветер дует на запад (Wind.Direction.x < 0) — взлетаем на восток.
            dir = Vector3.Dot(Wind.Direction, RunwayAxis) <= 0f ? 1 : -1;
            sprayLogged = false;
            Spraying = false;
            SetPhase(Phase.EngineStart, "Запуск мотора");
            timer = 5f;
            rpmTarget = 0.3f;
            return true;
        }

        void SetPhase(Phase p, string status)
        {
            Current = p;
            Status = status;
        }

        // ---------- Маршруты ----------

        Vector3 Threshold(int d) => d > 0 ? runwayWest + RunwayAxis * thresholdMargin : runwayEast - RunwayAxis * thresholdMargin;
        Vector3 Touchdown(int d) => d > 0 ? runwayWest + RunwayAxis * touchdownMargin : runwayEast - RunwayAxis * touchdownMarginReverse;

        void StartGroundPath(List<Vector3> pts)
        {
            ground ??= new RoadPath();
            ground.Clear();
            ground.Add(pos);
            ground.AddRange(pts);
            groundHint = 0;
        }

        /// <summary>
        /// Точки полёта: отрыв → набор по оси полосы → круг над деревней → проходы над полем челноком
        /// с разворотами «омега» радиуса R (крен φ = atg(v²/(gR)) ≈ 42° при 31 м/с и R = 110 м) → разворот на
        /// посадочную прямую → глиссада → касание → пробег. Развороты задаются густыми точками дуг, а не тремя
        /// вершинами: у сплайна Катмулла — Рома на остром «клюве» кривизна в вершине взлетает в разы.
        /// </summary>
        List<FlightRoute.Waypoint> PlanFlight(Vector3 liftoff)
        {
            var w = new List<FlightRoute.Waypoint>();
            Vector3 u = RunwayAxis * dir, north = new Vector3(-RunwayAxis.z, 0f, RunwayAxis.x);   // влево от оси «на восток»
            w.Add(new FlightRoute.Waypoint(liftoff, 0f, liftoffSpeed));
            w.Add(new FlightRoute.Waypoint(liftoff + u * 250f, 20f, cruiseSpeed * 0.8f));

            // Круг над деревней: обходим точки в том порядке, который не требует разворота после набора.
            if (circuit != null && circuit.Length > 0)
            {
                Vector3 from = liftoff + u * 250f;
                int start = 0, step = 1;
                float best = float.MaxValue;
                for (int o = -1; o <= 1; o += 2)
                for (int j = 0; j < circuit.Length; j++)
                {
                    Vector3 a = Flat(circuit[j]), b = Flat(circuit[(j + o + circuit.Length) % circuit.Length]);
                    // Цена: дальность + штраф за поворот относительно курса набора и за излом на входе в круг.
                    float turn1 = Vector3.Angle(u, a - from), turn2 = Vector3.Angle(a - from, b - a);
                    float cost = Vector3.Distance(from, a) + 4f * (turn1 + turn2);
                    if (cost < best) { best = cost; start = j; step = o; }
                }
                for (int k = 0; k < circuit.Length; k++)
                {
                    var c = circuit[(start + k * step + circuit.Length * 4) % circuit.Length];
                    w.Add(new FlightRoute.Waypoint(Flat(c), c.y, cruiseSpeed));
                }
            }

            // Проходы над полем вдоль оси X: h_i = d·(−1)^(N−i), тогда последний проход идёт против посадочного
            // курса и разворот после него выводит на посадочную прямую (если полоса впереди).
            float z0 = fieldMin.y, z1 = fieldMax.y;
            int passes = Mathf.Max(1, sprayPasses);
            float lane = (z1 - z0) / passes;
            float runwayZ = runwayWest.z;
            for (int i = 0; i < passes; i++)
            {
                int h = (passes - i) % 2 == 0 ? dir : -dir;
                float z = z0 + lane * (i + 0.5f);
                float xs = h > 0 ? fieldMin.x - 30f : fieldMax.x + 30f, xe = h > 0 ? fieldMax.x + 30f : fieldMin.x - 30f;
                var startP = new Vector3(xs, 0f, z);
                if (i == 0)
                {
                    // Вход в первый проход — четверть окружности радиуса R со стороны, откуда пришли с круга:
                    // P(a) = C + R(−h·sin a·x̂ − side·cos a·ẑ), C = вход + side·R·ẑ, a = 90° → 30°.
                    Vector3 entry = startP - Vector3.right * (h * 180f);
                    float side = Mathf.Sign(w[^1].point.z - entry.z);
                    if (side == 0f) side = 1f;
                    Vector3 c = entry + Vector3.forward * (side * turnRadius);
                    for (int a = 90; a >= 30; a -= 30)
                    {
                        float r = a * Mathf.Deg2Rad;
                        w.Add(new FlightRoute.Waypoint(c + turnRadius * (-h * Mathf.Sin(r) * Vector3.right - side * Mathf.Cos(r) * Vector3.forward), 40f, turnSpeed));
                    }
                    w.Add(new FlightRoute.Waypoint(entry, 25f, sprayingSpeed));
                }
                else AddTurn(w, w[^1].point, -h, z);
                w.Add(new FlightRoute.Waypoint(startP, sprayAgl, sprayingSpeed));
                w.Add(new FlightRoute.Waypoint(new Vector3(xe, 0f, z), sprayAgl, sprayingSpeed));
            }

            Vector3 td = Touchdown(dir);
            Vector3 last = w[^1].point;
            if (Vector3.Dot(td - last, u) > 250f)
            {
                // Полоса впереди по посадочному курсу: «омега» с последнего прохода сразу на посадочную прямую.
                AddTurn(w, last, -dir, runwayZ);
                approachIndex = w.Count;
                var f = new Vector3(last.x, 0f, runwayZ);
                w.Add(new FlightRoute.Waypoint(f, FlightMath.GlideHeight(Vector3.Dot(td - f, u), glideDegrees), approachSpeed));
            }
            else
            {
                // Полоса позади: «коробочка» — уходим на линию, параллельную полосе в 2R к северу, идём против
                // посадочного курса и полукругом радиуса R выходим на прямую в точке F (finalLength до касания).
                Vector3 f = td - u * finalLength;
                Vector3 downwind = f + north * (2f * turnRadius);
                w.Add(new FlightRoute.Waypoint(last - u * 200f + north * ((downwind.z - last.z) * 0.6f), 50f, turnSpeed));
                w.Add(new FlightRoute.Waypoint(downwind + u * 150f, 60f, turnSpeed));
                var arc = new List<Vector3>();
                VehicleMath.OmegaTurn(downwind, -u, -north, 2f * turnRadius, turnRadius, arc, 25f);
                float glideTop = FlightMath.GlideHeight(finalLength, glideDegrees);
                for (int i = 0; i < arc.Count - 1; i++)
                    if (Vector3.Distance(arc[i], f) >= 18f)
                        w.Add(new FlightRoute.Waypoint(arc[i], Mathf.Lerp(60f, glideTop, (i + 1f) / arc.Count), turnSpeed));
                approachIndex = w.Count;
                w.Add(new FlightRoute.Waypoint(f, glideTop, approachSpeed));
            }
            // Глиссада: F → F2 → TD на одной прямой, высоты на ней — h = d·tg θ (линейно по длине дуги).
            Vector3 fPoint = w[^1].point;
            float total = Vector3.Dot(td - fPoint, u);
            w.Add(new FlightRoute.Waypoint(fPoint + u * (total * 0.5f), FlightMath.GlideHeight(total * 0.5f, glideDegrees), Mathf.Lerp(approachSpeed, touchdownSpeed, 0.5f)));
            touchdownIndex = w.Count;
            w.Add(new FlightRoute.Waypoint(td, 0f, touchdownSpeed));
            w.Add(new FlightRoute.Waypoint(td + u * 250f, 0f, touchdownSpeed));
            w.Add(new FlightRoute.Waypoint(td + u * 500f, 0f, touchdownSpeed));
            return w;
        }

        int touchdownIndex, approachIndex;

        /// <summary>
        /// Разворот на 180° «омегой» радиуса turnRadius с конца прохода last (курс h по X) на линию zNext:
        /// дуги сэмплируются через 25 м; высота поднимается к середине разворота (до 45 м) и снова снижается.
        /// </summary>
        void AddTurn(List<FlightRoute.Waypoint> w, Vector3 last, int h, float zNext)
        {
            float dz = zNext - last.z;
            var arc = new List<Vector3>();
            VehicleMath.OmegaTurn(Flat(last), Vector3.right * h, dz >= 0f ? Vector3.forward : Vector3.back, Mathf.Abs(dz), turnRadius, arc, 25f);
            // Последняя точка дуги совпадает с началом следующего прохода — её добавит вызывающий. Точки ближе
            // 18 м к концам дуги пропускаем: короткий участок рядом с длинным даёт у сплайна петлю-«клюв».
            Vector3 end = arc[^1];
            for (int i = 0; i < arc.Count - 1; i++)
            {
                if (Vector3.Distance(arc[i], end) < 18f || Vector3.Distance(arc[i], Flat(last)) < 18f) continue;
                float k = Mathf.Sin(Mathf.PI * (i + 1f) / arc.Count);
                w.Add(new FlightRoute.Waypoint(arc[i], Mathf.Lerp(sprayAgl + 8f, 45f, k), turnSpeed));
            }
        }

        static Vector3 Flat(Vector3 p) => new(p.x, 0f, p.z);

        /// <summary>Готовый план полёта для проверки без запуска (точки маршрута от заданного отрыва).</summary>
        public FlightRoute BuildRoute(Vector3 liftoff, int direction)
        {
            dir = direction;
            return FlightRoute.Build(PlanFlight(liftoff), Ground, climbRate, sinkRate, 1.2f, 25f);
        }

        // ---------- Кинематика ----------

        float Ground(Vector3 p)
        {
            if (terrain == null) terrain = Terrain.activeTerrain;
            return terrain != null ? terrain.SampleHeight(p) + terrain.GetPosition().y : p.y;
        }

        /// <summary>Ориентация: курс θ, тангаж (нос вверх +), крен (влево +). Euler: z (крен) → x (тангаж) → y (курс).</summary>
        Quaternion Pose() => Quaternion.Euler(-pitch, VehicleMath.YawDegrees(theta), bank * Mathf.Rad2Deg);

        void FixedUpdate()
        {
            using (Marker.Auto())
            {
                float dt = Time.fixedDeltaTime;
                switch (Current)
                {
                    case Phase.Parked: break;
                    case Phase.EngineStart: EngineStart(dt); break;
                    case Phase.TaxiOut:
                    case Phase.TaxiIn: Taxi(dt); break;
                    case Phase.LineUp:
                    case Phase.ParkTurn: PivotTurn(dt); break;
                    case Phase.RunUp: RunUp(dt); break;
                    case Phase.TakeoffRoll: TakeoffRoll(dt); break;
                    case Phase.Airborne: Fly(dt); break;
                    case Phase.Rollout: Rollout(dt); break;
                    case Phase.Shutdown: Shutdown(dt); break;
                }
                rpm = Mathf.MoveTowards(rpm, rpmTarget, dt * 0.35f);
                if (Current != Phase.Parked)
                {
                    body.MovePosition(pos);
                    body.MoveRotation(Pose());
                }
                UpdateThreat();
            }
        }

        void EngineStart(float dt)
        {
            timer -= dt;
            if (timer > 0f) return;
            StartGroundPath(new List<Vector3>(taxiPath ?? new Vector3[0]));
            if (dir < 0) ground.Add(Threshold(-1));   // взлёт на запад — рулим по полосе к восточному торцу
            SetPhase(Phase.TaxiOut, "Выруливает на полосу");
            rpmTarget = 0.4f;
            EventLog.Add("Ан-2 выруливает на полосу", pos, transform);
        }

        /// <summary>Руление: pure pursuit главной стойкой (база 4 м), скорость ограничена кривизной пути.</summary>
        void Taxi(float dt)
        {
            float sNow = ground.Project(pos, ref groundHint);
            float remaining = ground.Length - sNow;
            float ld = 6f;
            Vector3 target = remaining > ld ? ground.PointAt(sNow + ld) : ground.End + ground.DirectionAt(ground.Length) * (ld - remaining);
            float delta = Mathf.Clamp(VehicleMath.PurePursuit(pos, theta, target, 4f, out _), -0.7f, 0.7f);
            float kappa = ground.CurvatureAt(sNow + 4f, 5f);
            float vTarget = Mathf.Min(taxiSpeed, VehicleMath.CornerSpeed(kappa, 1.2f), VehicleMath.BrakingSpeed(0f, remaining - 0.3f, 1f));
            if (remaining < 0.5f) vTarget = 0f;
            Speed = Mathf.MoveTowards(Speed, vTarget, 1.5f * dt);
            VehicleMath.Step(ref pos, ref theta, Speed, delta, 4f, dt);
            pos.y = Ground(pos);
            pitch = tailDownPitch;
            bank = 0f;
            SpinWheels(dt);
            if (remaining < 0.6f && Speed < 0.3f)
            {
                Speed = 0f;
                if (Current == Phase.TaxiOut)
                {
                    targetTheta = VehicleMath.Heading(RunwayAxis * dir);
                    SetPhase(Phase.LineUp, "Разворот против ветра");
                }
                else
                {
                    targetTheta = VehicleMath.ThetaFromYaw(parkYaw);
                    SetPhase(Phase.ParkTurn, "Разворот под навесом");
                }
            }
        }

        /// <summary>Разворот на месте (подтормаживание одного колеса) к курсу targetTheta, 25°/с.</summary>
        void PivotTurn(float dt)
        {
            float diff = Mathf.DeltaAngle(theta * Mathf.Rad2Deg, targetTheta * Mathf.Rad2Deg);
            float stepDeg = Mathf.Clamp(diff, -25f * dt, 25f * dt);
            theta += stepDeg * Mathf.Deg2Rad;
            pos.y = Ground(pos);
            if (Mathf.Abs(diff) > 0.2f) return;
            theta = targetTheta;
            if (Current == Phase.LineUp)
            {
                SetPhase(Phase.RunUp, "Прогрев перед взлётом");
                timer = 3f;
                rpmTarget = 1f;
            }
            else
            {
                SetPhase(Phase.Shutdown, "Выключение мотора");
                rpmTarget = 0f;
                timer = 4f;
            }
        }

        void RunUp(float dt)
        {
            timer -= dt;
            if (timer > 0f || rpm < 0.95f) return;
            SetPhase(Phase.TakeoffRoll, "Разбег");
            EventLog.Add("Ан-2 взлетает", pos, transform);
            // Точка отрыва — через s = v²/2a по оси полосы; план полёта строим от неё.
            Vector3 liftoff = pos + RunwayAxis * dir * FlightMath.TakeoffDistance(liftoffSpeed, takeoffAcceleration);
            route = FlightRoute.Build(PlanFlight(Flat(liftoff)), Ground, climbRate, sinkRate, 1.2f, 25f);
            touchdownS = route.WaypointDistance(touchdownIndex);
            approachS = route.WaypointDistance(approachIndex);
        }

        void TakeoffRoll(float dt)
        {
            Speed += takeoffAcceleration * dt;
            pos += VehicleMath.Forward(theta) * (Speed * dt);
            pos.y = Ground(pos);
            // Хвост поднимается с ~40 км/ч: тангаж от стояночного к горизонтальному.
            float tail = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(tailUpSpeed, tailUpSpeed + 5f, Speed));
            pitch = Mathf.Lerp(tailDownPitch, 1f, tail);
            SpinWheels(dt);
            if (Speed < liftoffSpeed) return;
            SetPhase(Phase.Airborne, "Набор высоты");
            s = 0f;
            vy = 0f;
        }

        void Fly(float dt)
        {
            route.Sample(s, out var p, out var tangent, out float kappa, out float altitude, out float vTarget, out float groundY);
            Speed = Mathf.MoveTowards(Speed, vTarget, 1.2f * dt);
            s += Speed * dt;
            float agl = pos.y - groundY;
            bool final = s >= approachS;

            // Вертикаль: держим профиль (П-регулятор + наклон профиля), не быстрее набора 3 м/с и снижения 4 м/с.
            float slope = route.Slope(s);
            float vyTarget = Mathf.Clamp((altitude - pos.y) * 0.8f + slope * Speed, -sinkRate, climbRate);
            if (final && agl < flareHeight)
            {
                // Выравнивание: вертикальная скорость гасится пропорционально высоте, нос — к посадочному углу.
                vyTarget = -Mathf.Max(0.25f, agl * 0.3f);
                Speed = Mathf.MoveTowards(Speed, touchdownSpeed, 0.8f * dt);
            }
            vy = Mathf.MoveTowards(vy, vyTarget, 2.5f * dt);
            pos = new Vector3(p.x, pos.y + vy * dt, p.z);
            theta = VehicleMath.Heading(tangent);

            // Крен из кривизны: tg φ = v²κ/g, с ограничением и конечной угловой скоростью крена.
            float phi = Mathf.Clamp(FlightMath.BankRadians(Speed, kappa), -maxBankDegrees * Mathf.Deg2Rad, maxBankDegrees * Mathf.Deg2Rad);
            bank = Mathf.MoveTowards(bank, phi, rollRateDegrees * Mathf.Deg2Rad * dt);
            float gamma = Mathf.Atan2(vy, Speed) * Mathf.Rad2Deg;
            float aoa = Mathf.Lerp(7f, 1.5f, Mathf.InverseLerp(touchdownSpeed, cruiseSpeed, Speed));
            float airPitch = gamma + aoa;
            pitch = final && agl < flareHeight ? Mathf.Lerp(tailDownPitch, airPitch, agl / flareHeight) : airPitch;
            rpmTarget = final ? 0.45f : vy > 1f ? 0.95f : Mathf.Lerp(0.7f, 0.85f, Mathf.InverseLerp(turnSpeed, cruiseSpeed, Speed));

            // Опрыскивание — над полем ниже 12 м, до посадочной прямой.
            bool over = pos.x >= fieldMin.x && pos.x <= fieldMax.x && pos.z >= fieldMin.y && pos.z <= fieldMax.y;
            Spraying = !final && over && agl < 12f;
            if (Spraying && !sprayLogged)
            {
                sprayLogged = true;
                EventLog.Add("Ан-2 опрыскивает южное поле", pos, transform);
            }
            Status = final ? "Заход на посадку"
                : Spraying ? "Опрыскивает южное поле"
                : sprayLogged ? "Разворот над полем"
                : vy > 1f ? "Набор высоты" : "Круг над деревней";

            if (pos.y <= groundY + 0.02f && s > approachS)
            {
                pos.y = groundY;
                vy = 0f;
                bank = 0f;
                pitch = tailDownPitch;
                theta = VehicleMath.Heading(RunwayAxis * dir);
                SetPhase(Phase.Rollout, "Пробег");
                if (dustFx != null) dustFx.Emit(60);
                EventLog.Add("Ан-2 сел", pos, transform);
                Spraying = false;
            }
            else if (s >= route.Length - 1f)
            {
                // Страховка: маршрут кончился, а касания нет — опускаем на полосу.
                pos.y = Mathf.Max(groundY, pos.y - 1f * dt);
            }
        }

        void Rollout(float dt)
        {
            Speed = Mathf.MoveTowards(Speed, taxiSpeed, rolloutDeceleration * dt);
            pos += VehicleMath.Forward(theta) * (Speed * dt);
            pos.y = Ground(pos);
            pitch = tailDownPitch;
            rpmTarget = 0.25f;
            SpinWheels(dt);
            if (Speed > taxiSpeed + 0.05f) return;
            // Рулим обратно. После посадки на восток — разворот петлёй влево (на север, в пределах полосы),
            // затем по оси полосы к западному торцу и по рулёжке в обратном порядке до навеса.
            buffer.Clear();
            Vector3 f = VehicleMath.Forward(theta);
            Vector3 left = new(-f.z, 0f, f.x);
            if (dir > 0)
            {
                buffer.Add(pos + f * 14f + left * 6f);
                buffer.Add(pos + f * 8f + left * 13f);
                buffer.Add(pos + left * 14f);
            }
            buffer.Add(Flat(Threshold(1)));
            for (int i = (taxiPath?.Length ?? 0) - 1; i >= 0; i--) buffer.Add(taxiPath[i]);
            StartGroundPath(buffer);
            SetPhase(Phase.TaxiIn, "Рулит на стоянку");
            rpmTarget = 0.35f;
        }

        void Shutdown(float dt)
        {
            timer -= dt;
            pos.y = Ground(pos);
            if (timer > 0f) return;
            Speed = 0f;
            SetPhase(Phase.Parked, "На стоянке под навесом");
            EventLog.Add("Ан-2 на стоянке", pos, transform);
            LifeOrders.An2Requested -= OnOrder;
            LifeOrders.An2Requested += OnOrder;
        }

        void SpinWheels(float dt)
        {
            wheelAngle = (wheelAngle + Speed * dt / Mathf.Max(0.05f, wheelRadius) * Mathf.Rad2Deg) % 360f;
        }

        void UpdateThreat()
        {
            if (threat == null) return;
            bool engineOn = Current != Phase.Parked;
            float agl = Altitude;
            // На земле с работающим мотором — 25 м; низко над землёй — до 90 м (тень и рёв над головой).
            threat.radius = !engineOn ? 0f
                : Current == Phase.Airborne ? (agl < 40f ? Mathf.Lerp(90f, 35f, agl / 40f) : 0f)
                : 25f;
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (Current == Phase.Parked && GameClock.Day >= nextFlightDay && GameClock.Hour >= flightHour && GameClock.Hour < flightHour + 4f)
                FlyNow();

            // Винт: обороты двигателя 0..2100 об/мин через редуктор 0,637 → градусы в секунду.
            float propRpm = rpm * 2100f * 0.637f;
            propAngle = (propAngle + propRpm / 60f * 360f * dt) % 360f;
            if (propeller != null) propeller.localRotation = Quaternion.Euler(0f, 0f, propAngle);
            var spin = Quaternion.Euler(wheelAngle, 0f, 0f);
            if (wheelLeft != null) wheelLeft.localRotation = spin;
            if (wheelRight != null) wheelRight.localRotation = spin;
            if (wheelTail != null) wheelTail.localRotation = Quaternion.Euler(wheelAngle * wheelRadius / Mathf.Max(0.05f, tailWheelRadius), 0f, 0f);

            fxTimer -= dt;
            if (fxTimer > 0f) return;
            fxTimer = 0.25f;
            if (engine != null)
            {
                engine.Running = Current != Phase.Parked && rpm > 0.02f;
                engine.Rpm01 = rpm;
            }
            if (exhaustFx != null)
            {
                var e = exhaustFx.emission;
                e.rateOverTime = Current != Phase.Parked ? 4f + 8f * rpm : 0f;
            }
            if (dustFx != null)
            {
                var e = dustFx.emission;
                bool onGround = Current is Phase.TaxiOut or Phase.TaxiIn or Phase.RunUp or Phase.TakeoffRoll or Phase.Rollout or Phase.LineUp;
                // Пыль от колёс и от струи винта на грунте.
                e.rateOverTime = onGround ? Speed * 2f + rpm * 12f : 0f;
            }
            if (sprayFx != null)
            {
                var e = sprayFx.emission;
                e.rateOverTime = Spraying ? 160f : 0f;
                // Распыл сносит ветер: скорость частиц в мировых осях = скорость ветра.
                var vel = sprayFx.velocityOverLifetime;
                vel.enabled = true;
                vel.space = ParticleSystemSimulationSpace.World;
                Vector3 wv = Wind.Velocity;
                vel.x = new ParticleSystem.MinMaxCurve(wv.x);
                vel.y = new ParticleSystem.MinMaxCurve(-0.6f);
                vel.z = new ParticleSystem.MinMaxCurve(wv.z);
            }
        }

#if UNITY_EDITOR
        void OnDrawGizmosSelected()
        {
            if (route == null || route.Count < 2) return;
            for (int k = 0; k < route.Count - 1; k += 2)
            {
                Gizmos.color = Color.Lerp(Color.green, Color.red, Mathf.Abs(route.CurvatureAt(k)) * 60f);
                Vector3 a = route.PositionAt(k), b = route.PositionAt(Mathf.Min(k + 2, route.Count - 1));
                a.y = route.AltitudeAt(k);
                b.y = route.AltitudeAt(Mathf.Min(k + 2, route.Count - 1));
                Gizmos.DrawLine(a, b);
            }
        }
#endif
    }
}
