using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using Village.Life;

namespace Village.Construction
{
    /// <summary>
    /// Самосвал (типа КамАЗ-5511) на WheelCollider: передний мост рулевой, два задних — ведущие.
    /// Руление по маршруту — «чистое преследование» (pure pursuit): для точки впереди на расстоянии ℓ под углом α
    /// к курсу угол колёс δ = atan(2L·sin α / ℓ), L — база; задним ходом знак δ обратный (руль влево уводит зад вправо).
    /// Скорость к концу маршрута v ≤ √(2·a·s) — машина успевает затормозить к точке.
    /// Масса m = m_пуст + ρ·V груза, центр масс c = (m₁c₁ + m₂c₂)/(m₁ + m₂) смещается к кузову (ConstructionMath.CombinedCenter).
    /// Кузов опрокидывается вокруг заднего шарнира гидроцилиндром; выше ~18° грунт сползает и высыпается гранулами
    /// у заднего борта (расход растёт с углом), остальное — прямо в кучу, если тела кончились.
    /// Клавиши: W/S — газ/тормоз-назад, A/D — руль, R (удерживать) — поднять кузов, R ещё раз — опустить.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class DumpTruck : ConstructionMachine
    {
        static readonly ProfilerMarker Marker = new("Construction.DumpTruck");

        [Header("Колёса: FL, FR, затем ведущие")]
        public WheelCollider[] wheels;
        public Transform[] wheelVisuals;
        public int steeredWheels = 2;
        public float wheelBase = 3.5f;
        public float maxMotorTorque = 5500f;
        public float maxBrakeTorque = 14000f;
        public float maxSteerDeg = 32f;
        public float maxSpeed = 5f;
        public float reverseSpeed = 2.2f;
        public float decel = 1.4f;

        [Header("Кузов")]
        public Transform bed;
        public Transform tailgate;
        public Transform bedLip;
        public BulkReceiver load;
        public float emptyMass = 9000f;
        [Tooltip("Плотность рыхлого грунта, кг/м³.")]
        public float soilDensity = 1500f;
        public Vector3 emptyCenterOfMass = new(0f, 0.95f, 1.6f);
        public float tipSpeed = 9f;
        public float maxTip = 50f;
        public float spillStartDeg = 18f;
        public float granuleVolume = 0.05f;

        [Header("Маршрут стройки (мировые, корень = середина задней тележки)")]
        public Vector3 loadPosition;
        public Vector3 dumpPosition;

        public enum Mode { Idle, ToLoad, WaitLoad, ToDump, Tipping, Lowering, Route }

        [System.NonSerialized] Mode mode;
        [System.NonSerialized] readonly List<Vector3> path = new();
        [System.NonSerialized] bool reverse, tipAfterRoute;
        [System.NonSerialized] float tip, holdTimer, spillAccumulator, lastMassVolume = -1f;
        [System.NonSerialized] float throttleIn, steerIn;
        [System.NonSerialized] float tippedTimer;
        [System.NonSerialized] int flips;
        [System.NonSerialized] bool raiseHeld, lowering;

        public override string Kind => "dump_truck";
        public override string DriverHelp =>
            "Самосвал: W/S — газ / тормоз и задний ход, A/D — руль, R (удерживать) — поднять кузов, R ещё раз — опустить. " +
            "Space — тормоз, C — камера, F или Esc — выйти";
        public override float LoadM3 => load != null ? load.Volume : 0f;
        public override float LoadFraction => load != null ? load.Fill01 : 0f;
        public override bool IsWorking => mode != Mode.Idle && mode != Mode.WaitLoad;
        public float Capacity => load != null ? load.capacity : 0f;
        public Mode CurrentMode => mode;
        public float TipAngle => tip;
        /// <summary>Стоит под погрузкой (на месте, не под управлением, кузов опущен).</summary>
        public bool ReadyForLoad => mode == Mode.WaitLoad && !IsDriven && tip < 0.5f && SpeedMps < 0.3f;
        public Vector3 BedCenter => load != null ? load.transform.position : transform.position;
        /// <summary>Перевезено за всё время, м³.</summary>
        public float HauledM3 { get; private set; }
        public event System.Action<DumpTruck> Dumped;
        public event System.Action<DumpTruck> ArrivedAtLoad;

        protected override void Awake()
        {
            base.Awake();
            if (wheels != null && wheels.Length > 0 && wheels[0] != null) wheels[0].ConfigureVehicleSubsteps(5f, 12, 15);
            body.solverIterations = 12;
            UpdateMass();
        }

        // ---------- Команды ----------

        public void GoLoad()
        {
            if (IsDriven) return;
            SetPath(loadPosition, Mode.ToLoad);
            State = "едет под погрузку";
        }

        public void GoDump()
        {
            if (IsDriven) return;
            SetPath(dumpPosition, Mode.ToDump);
            State = "едет к отвалу (задним ходом)";
        }

        /// <summary>Маршрут от цифрового двойника: по точкам вперёд; tipAtEnd — высыпать в конце.</summary>
        public bool DriveRoute(IReadOnlyList<Vector3> points, bool tipAtEnd)
        {
            if (IsDriven || points == null || points.Count == 0) return false;
            path.Clear();
            path.Add(body.position);
            path.AddRange(points);
            reverse = false;
            flips = 0;
            tipAfterRoute = tipAtEnd;
            mode = Mode.Route;
            State = "едет по маршруту двойника";
            return true;
        }

        /// <summary>Пояснение для HUD, пока машина ждёт (например, занята зона отвала).</summary>
        public void SetWaiting(string reason) => State = reason;

        public void StartTipping()
        {
            if (IsDriven) return;
            path.Clear();
            mode = Mode.Tipping;
            holdTimer = 0f;
            State = "высыпает";
        }

        void SetPath(Vector3 goal, Mode m)
        {
            path.Clear();
            path.Add(body.position);
            path.Add(goal);
            flips = 0;
            // Задний ход, если цель позади (к отвалу кузовом вперёд).
            Vector3 to = goal - body.position;
            reverse = Vector3.Dot(to, transform.forward) < 0f;
            mode = m;
        }

        // ---------- Физика ----------

        void FixedUpdate()
        {
            using (Marker.Auto())
            {
                float dt = Time.fixedDeltaTime;
                float vSigned = Vector3.Dot(body.linearVelocity, transform.forward);
                SpeedMps = Mathf.Abs(vSigned);
                UpdateMass();

                if (!IsDriven) Upright(dt);
                float steer = 0f, motor = 0f, brake = 0f;
                if (IsDriven) Manual(vSigned, dt, out steer, out motor, out brake);
                else Auto(vSigned, dt, out steer, out motor, out brake);

                for (int i = 0; i < wheels.Length; i++)
                {
                    var w = wheels[i];
                    if (w == null) continue;
                    if (i < steeredWheels) w.steerAngle = steer;
                    else w.motorTorque = motor;
                    w.brakeTorque = brake;
                }

                UpdateBed(dt);
                rpm = Mathf.Clamp01(0.2f + Mathf.Abs(motor) / maxMotorTorque * 0.6f + SpeedMps / maxSpeed * 0.3f + (tip > 0.5f && tip < maxTip - 0.5f ? 0.3f : 0f));
            }
        }

        /// <summary>
        /// Страховка: самосвал на боку (up.y &lt; 0,4) дольше 3 с без водителя — «поставили на колёса» на том же
        /// месте (+0,6 м), курс сохраняется, рейс продолжается. Иначе стройка вставала до перезапуска.
        /// </summary>
        void Upright(float dt)
        {
            if (transform.up.y >= 0.4f) { tippedTimer = 0f; return; }
            tippedTimer += dt;
            if (tippedTimer < 3f) return;
            tippedTimer = 0f;
            Vector3 f = transform.forward; f.y = 0f;
            if (f.sqrMagnitude < 1e-4f) f = Vector3.ProjectOnPlane(transform.up, Vector3.up);
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.position += Vector3.up * 0.6f;
            body.rotation = Quaternion.LookRotation(f.normalized, Vector3.up);
            EventLog.Add($"{displayName}: опрокинулся — поставили на колёса", transform.position, transform);
        }

        void Auto(float vSigned, float dt, out float steer, out float motor, out float brake)
        {
            steer = 0f; motor = 0f; brake = maxBrakeTorque;
            switch (mode)
            {
                case Mode.ToLoad:
                case Mode.ToDump:
                case Mode.Route:
                    if (Follow(vSigned, out steer, out motor, out brake)) Arrive();
                    break;
                case Mode.Tipping:
                    if (tip >= maxTip - 0.1f && load.Volume <= 0.001f)
                    {
                        holdTimer += dt;
                        if (holdTimer > 1.5f) { mode = Mode.Lowering; State = "опускает кузов"; }
                    }
                    break;
                case Mode.Lowering:
                    if (tip <= 0.01f)
                    {
                        mode = Mode.Idle;
                        State = "стоит";
                        Dumped?.Invoke(this);
                    }
                    break;
            }
        }

        void Arrive()
        {
            path.Clear();
            switch (mode)
            {
                case Mode.ToLoad:
                    mode = Mode.WaitLoad;
                    State = "ждёт погрузки";
                    ArrivedAtLoad?.Invoke(this);
                    break;
                case Mode.ToDump:
                    StartTipping();
                    break;
                case Mode.Route:
                    if (tipAfterRoute) StartTipping();
                    else { mode = Mode.Idle; State = "стоит (маршрут пройден)"; }
                    break;
            }
        }

        /// <summary>Pure pursuit по ломаной path; true — доехали (остановились у последней точки).</summary>
        bool Follow(float vSigned, out float steer, out float motor, out float brake)
        {
            steer = 0f; motor = 0f; brake = 0f;
            if (path.Count < 2) return true;
            Vector3 pos = body.position;
            Vector3 end = path[^1];
            float remaining = Flat(end - pos).magnitude;
            if (remaining < 0.35f && Mathf.Abs(vSigned) < 0.25f) { brake = maxBrakeTorque; return true; }

            // Цель позади по ходу движения (перелёт или машину сдвинули). Близко и стоим — приехали: иначе
            // тормоз навсегда без Arrive (самосвал стоял в 0,4 м от места погрузки). Дальше — сначала
            // остановиться, потом сменить направление (вперёд ↔ задний ход) и доехать к точке: раньше чистое
            // преследование с целью позади уводило самосвал за ограждение стройки.
            // Сбоку-сзади (дальше ±60° от «прямо сзади») направление не меняем — доворачиваем полным углом.
            Vector3 heading = Flat(reverse ? -transform.forward : transform.forward).normalized;
            float along = Vector3.Dot(Flat(end - pos), heading);
            if (along < 0f && (remaining < 1f || along < -0.5f * remaining))
            {
                if (Mathf.Abs(vSigned) < 0.25f)
                {
                    // Ближе 1,5 м или уже трижды «качались» вперёд-назад (точка сбоку) — считаем, что приехали.
                    if (remaining < 1.5f || flips >= 3) { brake = maxBrakeTorque; return true; }
                    flips++;
                    reverse = !reverse;
                    heading = -heading;
                }
                else
                {
                    brake = maxBrakeTorque;
                    return false;
                }
            }

            float ld = Mathf.Clamp(3f + 0.6f * Mathf.Abs(vSigned), 3f, 7f);
            Vector3 goal = LookAhead(pos, ld);
            Vector3 to = Flat(goal - pos);
            float alpha = Vector3.SignedAngle(heading, to, Vector3.up) * Mathf.Deg2Rad;
            // |α| > 90° — точка взгляда сбоку-сзади: полный поворот к ней (sin α → ±1), как в VehicleMath.PurePursuit.
            float sinA = Mathf.Abs(alpha) > Mathf.PI * 0.5f ? Mathf.Sign(alpha) : Mathf.Sin(alpha);
            float delta = Mathf.Atan2(2f * wheelBase * sinA, Mathf.Max(1f, to.magnitude)) * Mathf.Rad2Deg;
            steer = Mathf.Clamp(reverse ? -delta : delta, -maxSteerDeg, maxSteerDeg);

            float vMax = reverse ? reverseSpeed : maxSpeed;
            float vTarget = Mathf.Min(vMax, Mathf.Sqrt(2f * decel * remaining));
            if (remaining > 0.35f) vTarget = Mathf.Max(vTarget, 0.5f);
            else vTarget = 0f;
            if (Mathf.Abs(alpha) > Mathf.PI * 0.5f) vTarget = Mathf.Min(vTarget, 1.5f);   // разворот — медленно
            SpeedControl(reverse ? -vTarget : vTarget, vSigned, out motor, out brake);
            return false;
        }

        Vector3 LookAhead(Vector3 pos, float ld)
        {
            // Проекция на ломаную и точка на ld дальше по ней.
            float best = float.MaxValue, along = 0f, acc = 0f, total = 0f;
            for (int i = 0; i < path.Count - 1; i++)
            {
                Vector3 a = Flat(path[i]), b = Flat(path[i + 1]), ab = b - a;
                float len = ab.magnitude;
                float t = len > 1e-4f ? Mathf.Clamp01(Vector3.Dot(Flat(pos) - a, ab) / (len * len)) : 0f;
                float d = (Flat(pos) - (a + ab * t)).sqrMagnitude;
                if (d < best) { best = d; along = acc + t * len; }
                acc += len;
            }
            total = acc;
            float s = Mathf.Min(total, along + ld);
            acc = 0f;
            for (int i = 0; i < path.Count - 1; i++)
            {
                float len = Flat(path[i + 1] - path[i]).magnitude;
                if (acc + len >= s) return Vector3.Lerp(path[i], path[i + 1], len > 1e-4f ? (s - acc) / len : 1f);
                acc += len;
            }
            return path[^1];
        }

        static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);

        /// <summary>П-регулятор скорости: разгон моментом на ведущих колёсах, замедление — тормозами.</summary>
        void SpeedControl(float desired, float vSigned, out float motor, out float brake)
        {
            motor = 0f; brake = 0f;
            if (Mathf.Abs(desired) < 0.01f) { brake = maxBrakeTorque; return; }
            float sign = Mathf.Sign(desired);
            if (vSigned * sign < -0.3f) { brake = maxBrakeTorque * 0.6f; return; }   // едем не туда — сначала стоп
            float err = (desired - vSigned) * sign;
            if (err > 0f) motor = sign * Mathf.Clamp01(err * 0.9f + 0.15f) * maxMotorTorque;
            else brake = Mathf.Clamp01(-err * 0.5f) * maxBrakeTorque;
        }

        void Manual(float vSigned, float dt, out float steer, out float motor, out float brake)
        {
            steer = steerIn * maxSteerDeg;
            motor = 0f; brake = 0f;
            if (brakeHeld) brake = maxBrakeTorque;                         // Space — тормоз
            else if (throttleIn > 0.01f)
            {
                if (vSigned < -0.3f) brake = maxBrakeTorque;
                else motor = throttleIn * maxMotorTorque * (SpeedMps < maxSpeed * 2f ? 1f : 0f);
            }
            else if (throttleIn < -0.01f)
            {
                if (vSigned > 0.3f) brake = maxBrakeTorque;
                else motor = throttleIn * maxMotorTorque * 0.6f * (SpeedMps < reverseSpeed * 1.5f ? 1f : 0f);
            }
            else brake = maxBrakeTorque * 0.15f;                           // накат с лёгким торможением двигателем
            if (raiseHeld) { lowering = false; mode = Mode.Tipping; }
            else if (lowering) mode = Mode.Lowering;
            else if (mode == Mode.Tipping) mode = Mode.Idle;              // удерживали и отпустили — кузов стоит
        }

        // ---------- Кузов ----------

        void UpdateBed(float dt)
        {
            float target = mode == Mode.Tipping ? maxTip : (mode == Mode.Lowering || lowering ? 0f : tip);
            if (IsDriven && !raiseHeld && !lowering) target = tip;
            tip = Mathf.MoveTowards(tip, target, (target > tip ? tipSpeed : tipSpeed * 1.3f) * dt);
            if (lowering && tip <= 0.01f) lowering = false;
            if (bed != null) bed.localRotation = Quaternion.Euler(-tip, 0f, 0f);
            if (tailgate != null) tailgate.localRotation = Quaternion.Euler(Mathf.Clamp((tip - 5f) * 2f, 0f, 75f), 0f, 0f);
            Spill(dt);
        }

        /// <summary>Выше угла начала сползания расход q = q_max·(θ − θ₀)/(θ_max − θ₀): грунт выходит гранулами у заднего борта.</summary>
        void Spill(float dt)
        {
            if (load == null || load.Volume <= 0f || tip < spillStartDeg || bedLip == null) return;
            float q = 0.3f + 1.6f * Mathf.Clamp01((tip - spillStartDeg) / (maxTip - spillStartDeg));
            spillAccumulator += q * dt;
            var granules = BulkGranules.Instance;
            Vector3 slide = -bed.forward;                                  // вдоль пола кузова к заднему борту
            while (spillAccumulator >= granuleVolume && load.Volume > 0f)
            {
                float v = load.Take(Mathf.Min(granuleVolume, spillAccumulator));
                spillAccumulator -= granuleVolume;
                HauledM3 += v;
                var jitter = bed.right * Random.Range(-1f, 1f) + Vector3.up * Random.Range(0f, 0.3f);
                Vector3 p = bedLip.position + jitter + slide * 0.2f;
                Vector3 vel = body.linearVelocity + slide * 1.8f + Random.insideUnitSphere * 0.3f;
                if (granules != null && granules.Spawn(p, vel, v)) continue;
                // Лимит тел: объём ложится прямо под задний борт.
                var ground = p + slide * 0.8f;
                BulkGranules.DepositNearest(ground, v, 20f);
            }
            if (load.Volume <= 0f) spillAccumulator = 0f;
        }

        /// <summary>m = m_пуст + ρV; центр масс — взвешенное среднее пустой машины и груза в кузове.</summary>
        void UpdateMass()
        {
            if (body == null || load == null) return;
            float v = load.Volume;
            if (Mathf.Abs(v - lastMassVolume) < 0.02f) return;
            lastMassVolume = v;
            float mLoad = v * soilDensity;
            Vector3 loadCenter = transform.InverseTransformPoint(load.transform.position + load.transform.up * load.MeanLevel * 0.5f);
            body.mass = emptyMass + mLoad;
            body.centerOfMass = ConstructionMath.CombinedCenter(emptyMass, emptyCenterOfMass, mLoad, loadCenter);
        }

        void LateUpdate()
        {
            // Колёса: поза WheelCollider на момент физики → в систему корпуса → под интерполированный корпус.
            if (wheelVisuals == null || body == null) return;
            var inv = Quaternion.Inverse(body.rotation);
            for (int i = 0; i < wheels.Length && i < wheelVisuals.Length; i++)
            {
                if (wheels[i] == null || wheelVisuals[i] == null) continue;
                wheels[i].GetWorldPose(out var p, out var q);
                wheelVisuals[i].SetLocalPositionAndRotation(inv * (p - body.position), inv * q);
            }
        }

        // ---------- Вождение ----------

        protected override void OnEnterDriving()
        {
            path.Clear();
            mode = Mode.Idle;
            State = "под управлением игрока";
        }

        protected override void OnExitDriving()
        {
            throttleIn = steerIn = 0f;
            raiseHeld = false;
            if (tip > 0.5f) { mode = Mode.Lowering; lowering = true; }
            else mode = Mode.Idle;
            State = "стоит";
        }

        protected override void ReadDriverInput(Keyboard kb)
        {
            throttleIn = (kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f);
            steerIn = (kb.dKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed ? 1f : 0f);
            if (kb.rKey.wasPressedThisFrame && tip > 1f && !raiseHeld) lowering = true;
            else raiseHeld = kb.rKey.isPressed && !lowering;
        }

        // ---------- Сохранение ----------

        protected override float[] CaptureValues() => new[] { LoadM3, HauledM3, tip };

        protected override void RestoreValues(float[] v)
        {
            if (v == null || v.Length < 3) return;
            load?.SetVolume(v[0]);
            HauledM3 = v[1];
            tip = 0f;
            path.Clear();
            mode = Mode.Idle;
            lastMassVolume = -1f;
            UpdateMass();
        }
    }
}
