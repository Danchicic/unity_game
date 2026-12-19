using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Village.Construction
{
    /// <summary>
    /// Автокран (типа КС-3577): выносные опоры, поворот платформы, подъём и телескоп стрелы, канат с крюком.
    /// Канат — ConfigurableJoint с ограничением расстояния (xyz = Limited, limit = длина каната) между кинематическим
    /// оголовком стрелы и крюком (или поддоном): канат держит, но не толкает, — настоящий маятник с периодом
    /// T = 2π√(l/g). Груз цепляется к оголовку напрямую (точка строп над центром поддона), поэтому соотношение масс
    /// в сочленении не важно: оголовок кинематический («бесконечная» масса).
    /// Куда ставить стрелу: вылет R и высота H над шарниром → длина L = √(R² + H²), угол α = atan2(H, R)
    /// (ConstructionMath.BoomForReach). При переносе оголовок ведётся в x_цели − c·ẋ_груза, c = 2ζ√(l/g) — раскачивание
    /// гасится как у затухающего осциллятора (ConstructionMath.SwayDampingGain).
    /// Клавиши: Z — опоры, Q/E — поворот, I/K — подъём стрелы, U/O — телескоп, PgUp/PgDn — крюк, T — зацепить/отцепить,
    /// W/S/A/D — ехать (только с убранными опорами).
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class TruckCrane : ConstructionMachine
    {
        static readonly ProfilerMarker Marker = new("Construction.TruckCrane");

        [Header("Стрела")]
        public Transform turret;
        public Transform boom, section2, section3, boomHead;
        public float sectionMin = 0.6f;
        [Tooltip("Ход телескопа (сумма двух секций), м.")]
        public float maxExtension = 12f;
        public Vector2 luffLimits = new(10f, 75f);
        public float slewSpeed = 10f, luffSpeed = 5f, extendSpeed = 0.8f, winchSpeed = 1.1f;

        [Header("Опоры и шасси")]
        public Transform[] outriggers;
        public Transform[] jacks;
        public float outriggerReach = 1.4f, jackDrop = 0.62f;
        public Transform[] wheelVisuals;
        public float wheelRadius = 0.55f, wheelBase = 3.95f;
        public float driveSpeed = 3f;

        [Header("Канат")]
        public Rigidbody tipAnchor;
        public Rigidbody hook;
        public Transform rope;
        public Transform[] slings;
        public Vector2 ropeLimits = new(1.2f, 26f);
        [Tooltip("Затухание раскачивания ζ при переносе.")]
        public float swayZeta = 0.6f;

        enum Phase { Idle, Deploy, ToPick, LowerPick, Hoist, ToPlace, LowerPlace, HoistEmpty, Stow }

        [System.NonSerialized] float slew, luff = 10f, extension, ropeLength = 3f, outrig;
        [System.NonSerialized] float slewT, luffT = 10f, extT, ropeT = 3f;
        [System.NonSerialized] Phase phase;
        [System.NonSerialized] BrickPallet carried, job;
        [System.NonSerialized] Vector3 placeAt;
        [System.NonSerialized] float placeYaw, phaseTime, clearY;
        [System.NonSerialized] ConfigurableJoint ropeJoint;
        [System.NonSerialized] Vector3[] outriggerRest, jackRest;
        [System.NonSerialized] float headRestZ;
        [System.NonSerialized] bool deployWanted;
        // Ввод.
        [System.NonSerialized] float slewIn, luffIn, extIn, ropeIn;
        [System.NonSerialized] Vector2 driveInput;
        [System.NonSerialized] float steer, wheelSpin;

        public override string Kind => "crane";
        public override string DriverHelp =>
            "Автокран: Z — выносные опоры, Q/E — поворот, I/K — подъём стрелы, U/O — телескоп, PgUp/PgDn — крюк вверх/вниз, " +
            "T — зацепить/отцепить поддон, W/S/A/D — ехать (опоры убраны). Space — тормоз, C — камера, F или Esc — выйти";
        public override float LoadFraction => carried != null ? 1f : 0f;
        public override bool IsWorking => phase != Phase.Idle;
        public BrickPallet Carried => carried;
        public float RopeLength => ropeLength;
        public float Outriggers01 => outrig;
        /// <summary>Отклонение груза от вертикали под оголовком, м (раскачивание).</summary>
        public float Sway => Flat(LoadPoint - TipPosition).magnitude;
        public Vector3 TipPosition => boomHead != null ? boomHead.position : transform.position;
        Vector3 LoadPoint => carried != null ? carried.HookPoint : hook != null ? hook.position : TipPosition;
        Vector3 LoadVelocity => carried != null ? carried.Body.linearVelocity : hook != null ? hook.linearVelocity : Vector3.zero;
        /// <summary>Минимальная длина стрелы (от шарнира до оголовка), м.</summary>
        public float BoomLengthMin => headRestZ;
        public int Delivered { get; private set; }
        public event System.Action<TruckCrane, BrickPallet> PalletPlaced;

        protected override void Awake()
        {
            base.Awake();
            CacheRest();
        }

        void CacheRest()
        {
            if (outriggerRest != null) return;
            outriggerRest = new Vector3[outriggers?.Length ?? 0];
            for (int i = 0; i < outriggerRest.Length; i++) outriggerRest[i] = outriggers[i].localPosition;
            jackRest = new Vector3[jacks?.Length ?? 0];
            for (int i = 0; i < jackRest.Length; i++) jackRest[i] = jacks[i].localPosition;
            // Длина стрелы при втянутых секциях: шарнир → оголовок вдоль оси стрелы.
            headRestZ = sectionMin * 2f + (boomHead != null ? boomHead.localPosition.z : 8.55f);
        }

        void Start() => Init();

        /// <summary>Канат и начальная поза (Start; публично — для проверок в PreviewScene).</summary>
        public void Init()
        {
            CacheRest();
            ApplyPose();
            if (hook != null && ropeJoint == null)
            {
                hook.transform.position = TipPosition + Vector3.down * ropeLength;
                hook.solverIterations = 12;
                if (tipAnchor != null) tipAnchor.position = TipPosition;
                ropeJoint = MakeRope(hook, Vector3.zero);
            }
        }

        // ---------- Команды ----------

        /// <summary>Перенести поддон на место target (мировая точка низа поддона), с курсом yaw.</summary>
        public bool Lift(BrickPallet pallet, Vector3 target, float yaw = 0f)
        {
            if (IsDriven || pallet == null || carried != null) return false;
            job = pallet;
            placeAt = target;
            placeYaw = yaw;
            clearY = Mathf.Max(pallet.transform.position.y, target.y) + 2.5f;
            phase = outrig < 0.999f ? Phase.Deploy : Phase.ToPick;
            deployWanted = true;
            phaseTime = 0f;
            State = phase == Phase.Deploy ? "выставляет опоры" : "наводит стрелу на поддон";
            return true;
        }

        public void Stow()
        {
            if (IsDriven || carried != null) return;
            phase = Phase.Stow;
            State = "складывает стрелу";
        }

        // ---------- Физика ----------

        void FixedUpdate()
        {
            using (Marker.Auto())
            {
                float dt = Time.fixedDeltaTime;
                if (IsDriven) Manual(dt);
                else Auto(dt);
                Motors(dt);
                ApplyPose();
                if (tipAnchor != null) tipAnchor.MovePosition(TipPosition);
                if (ropeJoint != null) ropeJoint.linearLimit = new SoftJointLimit { limit = ropeLength, contactDistance = 0.02f };
                if (carried != null && hook != null)
                {
                    hook.MovePosition(carried.HookPoint);
                    hook.MoveRotation(carried.transform.rotation);
                }
            }
        }

        void Motors(float dt)
        {
            float before = slew + luff + extension + ropeLength;
            outrig = Mathf.MoveTowards(outrig, deployWanted ? 1f : 0f, dt / 3f);
            slew = Mathf.MoveTowardsAngle(slew, slewT, slewSpeed * dt);
            luff = Mathf.MoveTowards(luff, Mathf.Clamp(luffT, luffLimits.x, luffLimits.y), luffSpeed * dt);
            extension = Mathf.MoveTowards(extension, Mathf.Clamp(extT, 0f, maxExtension), extendSpeed * dt);
            ropeLength = Mathf.MoveTowards(ropeLength, Mathf.Clamp(ropeT, ropeLimits.x, ropeLimits.y), winchSpeed * dt);
            bool moving = Mathf.Abs(slew + luff + extension + ropeLength - before) > 1e-4f || SpeedMps > 0.1f;
            rpm = Mathf.MoveTowards(rpm, moving ? 0.75f : 0.2f, dt * 2f);
        }

        void ApplyPose()
        {
            if (turret == null) return;
            turret.localRotation = Quaternion.Euler(0f, slew, 0f);
            boom.localRotation = Quaternion.Euler(-luff, 0f, 0f);
            float s = sectionMin + extension * 0.5f;
            if (section2 != null) section2.localPosition = new Vector3(0f, 0f, s);
            if (section3 != null) section3.localPosition = new Vector3(0f, 0f, s);
            float jack = Mathf.Clamp01(outrig * 2f - 1f), beam = Mathf.Clamp01(outrig * 2f);
            for (int i = 0; i < outriggerRest.Length; i++)
                outriggers[i].localPosition = outriggerRest[i] + Vector3.right * (Mathf.Sign(outriggerRest[i].x) * outriggerReach * beam);
            for (int i = 0; i < jackRest.Length; i++)
                jacks[i].localPosition = jackRest[i] + Vector3.down * (jackDrop * jack);
        }

        /// <summary>
        /// Цели поворота/подъёма/телескопа, чтобы оголовок оказался над мировой точкой xz на высоте tipY:
        /// ψ = atan2(x, z) в осях шасси, вылет от шарнира стрелы R = ρ − z_шарнира, высота H = tipY − y_шарнира.
        /// </summary>
        void AimTip(Vector3 world, float tipY)
        {
            Vector3 d = transform.InverseTransformPoint(world) - turret.localPosition;
            slewT = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
            float rho = Mathf.Sqrt(d.x * d.x + d.z * d.z);
            float reach = Mathf.Max(0.5f, rho - boom.localPosition.z);
            float pivotY = transform.TransformPoint(turret.localPosition + boom.localPosition).y;
            ConstructionMath.BoomForReach(reach, tipY - pivotY, headRestZ, headRestZ + maxExtension, out float length, out float angle);
            luffT = angle;
            extT = length - headRestZ;
        }

        bool MotorsArrived() =>
            Mathf.Abs(Mathf.DeltaAngle(slew, slewT)) < 0.3f && Mathf.Abs(luff - Mathf.Clamp(luffT, luffLimits.x, luffLimits.y)) < 0.2f
            && Mathf.Abs(extension - Mathf.Clamp(extT, 0f, maxExtension)) < 0.03f;

        bool RopeArrived() => Mathf.Abs(ropeLength - Mathf.Clamp(ropeT, ropeLimits.x, ropeLimits.y)) < 0.02f;

        /// <summary>Вести оголовок к цели с гашением: x_п = x_цели − c·ẋ_груза (только по горизонтали).</summary>
        void AimDamped(Vector3 goal, float tipY)
        {
            float c = ConstructionMath.SwayDampingGain(ropeLength, swayZeta);
            Vector3 v = Flat(LoadVelocity);
            AimTip(goal - v * c, tipY);
        }

        void Auto(float dt)
        {
            phaseTime += dt;
            switch (phase)
            {
                case Phase.Idle:
                    break;
                case Phase.Deploy:
                    deployWanted = true;
                    if (outrig >= 0.999f) Next(Phase.ToPick, "наводит стрелу на поддон");
                    break;
                case Phase.ToPick:
                {
                    ropeT = 3f;
                    Vector3 hp = job.HookPoint;
                    AimDamped(hp, Mathf.Max(hp.y, clearY + job.topY + job.slingHeight) + 4f);
                    if (MotorsArrived() && RopeArrived() && Sway < 0.3f && Flat(LoadVelocity).magnitude < 0.25f)
                        Next(Phase.LowerPick, "опускает крюк");
                    break;
                }
                case Phase.LowerPick:
                {
                    Vector3 hp = job.HookPoint;
                    ropeT = TipPosition.y - hp.y;
                    AimDamped(hp, TipPosition.y);
                    float miss = Vector3.Distance(hook.position, hp);
                    if (RopeArrived() && miss < 0.6f)
                    {
                        Attach(job);
                        Next(Phase.Hoist, "поднимает поддон");
                    }
                    else if (phaseTime > 25f) Next(Phase.ToPick, "наводит стрелу на поддон");
                    break;
                }
                case Phase.Hoist:
                    ropeT = TipPosition.y - (clearY + carried.topY + carried.slingHeight);
                    AimDamped(Flat(carried.HookPoint) + Vector3.up * carried.HookPoint.y, TipPosition.y);
                    if (RopeArrived()) Next(Phase.ToPlace, "переносит поддон");
                    break;
                case Phase.ToPlace:
                {
                    Vector3 goal = placeAt + Vector3.up * (carried.topY + carried.slingHeight);
                    AimDamped(goal, TipPosition.y);
                    if (MotorsArrived() && Flat(carried.HookPoint - goal).magnitude < 0.25f && Flat(LoadVelocity).magnitude < 0.15f)
                        Next(Phase.LowerPlace, "опускает поддон на фундамент");
                    break;
                }
                case Phase.LowerPlace:
                {
                    Vector3 goal = placeAt + Vector3.up * (carried.topY + carried.slingHeight);
                    AimDamped(goal, TipPosition.y);
                    // Опускаем, пока канат не провиснет: груз встал на опору (расстояние до крюка меньше длины каната).
                    ropeT = ropeLength + 0.5f;
                    float slack = ropeLength - Vector3.Distance(TipPosition, carried.HookPoint);
                    if (slack > 0.15f && carried.Body.linearVelocity.magnitude < 0.1f)
                    {
                        var placed = carried;
                        Release();
                        ropeT = ropeLength;
                        Delivered++;
                        PalletPlaced?.Invoke(this, placed);
                        Next(Phase.HoistEmpty, "поднимает крюк");
                    }
                    break;
                }
                case Phase.HoistEmpty:
                    ropeT = 3f;
                    if (RopeArrived())
                    {
                        phase = Phase.Idle;
                        State = "стоит";
                        job = null;
                    }
                    break;
                case Phase.Stow:
                    ropeT = 2.5f;
                    slewT = 180f;
                    luffT = luffLimits.x;                                   // транспортное положение — на ложементе (≈10°)
                    extT = 0f;
                    if (MotorsArrived() && RopeArrived())
                    {
                        deployWanted = false;
                        if (outrig <= 0.001f) { phase = Phase.Idle; State = "стоит (по-походному)"; }
                    }
                    break;
            }
        }

        void Next(Phase p, string state)
        {
            phase = p;
            phaseTime = 0f;
            State = state;
        }

        static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);

        // ---------- Крюк и канат ----------

        ConfigurableJoint MakeRope(Rigidbody rb, Vector3 localAnchor)
        {
            var j = rb.gameObject.AddComponent<ConfigurableJoint>();
            j.autoConfigureConnectedAnchor = false;
            j.connectedBody = tipAnchor;
            j.anchor = localAnchor;
            j.connectedAnchor = Vector3.zero;
            j.xMotion = j.yMotion = j.zMotion = ConfigurableJointMotion.Limited;
            j.angularXMotion = j.angularYMotion = j.angularZMotion = ConfigurableJointMotion.Free;
            j.linearLimit = new SoftJointLimit { limit = ropeLength, contactDistance = 0.02f };
            j.enableCollision = false;
            return j;
        }

        static void Kill(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o);
            else DestroyImmediate(o);
        }

        /// <summary>Зацепить поддон: канат переходит с крюка на точку строп поддона, крюк едет вместе с ним.</summary>
        public void Attach(BrickPallet pallet)
        {
            if (pallet == null || carried != null) return;
            ropeLength = ropeT = Vector3.Distance(TipPosition, pallet.HookPoint);
            Kill(ropeJoint);
            hook.isKinematic = true;
            carried = pallet;
            carried.Hooked = true;
            carried.Body.solverIterations = 12;
            carried.Body.WakeUp();
            ropeJoint = MakeRope(carried.Body, carried.LocalHookPoint);
        }

        /// <summary>Отцепить: поддон остаётся где стоит, канат возвращается на крюк.</summary>
        public void Release()
        {
            if (carried == null) return;
            Kill(ropeJoint);
            hook.position = carried.HookPoint;
            hook.isKinematic = false;
            hook.linearVelocity = Vector3.zero;
            carried.Hooked = false;
            carried = null;
            ropeJoint = MakeRope(hook, Vector3.zero);
        }

        void LateUpdate()
        {
            // Канат и стропы: цилиндр длины 1 вдоль −Y, растягиваем на расстояние между точками.
            Vector3 tip = TipPosition, load = LoadPoint;
            Stretch(rope, tip, load);
            if (slings == null) return;
            for (int i = 0; i < slings.Length; i++)
            {
                if (slings[i] == null) continue;
                bool on = carried != null && carried.slingPoints != null && i < carried.slingPoints.Length;
                slings[i].gameObject.SetActive(on);
                if (on) Stretch(slings[i], load, carried.slingPoints[i].position);
            }
            if (wheelVisuals != null)
                for (int i = 0; i < wheelVisuals.Length; i++)
                    if (wheelVisuals[i] != null)
                        wheelVisuals[i].localRotation = Quaternion.Euler(0f, i < 2 ? steer : 0f, 0f) * Quaternion.Euler(wheelSpin, 0f, 0f);
        }

        static void Stretch(Transform t, Vector3 from, Vector3 to)
        {
            if (t == null) return;
            Vector3 d = to - from;
            float len = d.magnitude;
            t.position = from;
            t.rotation = len > 1e-4f ? Quaternion.FromToRotation(Vector3.down, d / len) : Quaternion.identity;
            t.localScale = new Vector3(1f, Mathf.Max(0.01f, len), 1f);
        }

        // ---------- Вождение ----------

        protected override void OnEnterDriving()
        {
            phase = Phase.Idle;
            job = null;
            slewT = slew; luffT = luff; extT = extension; ropeT = ropeLength;
            State = "под управлением игрока";
        }

        protected override void OnExitDriving()
        {
            slewIn = luffIn = extIn = ropeIn = 0f;
            driveInput = Vector2.zero;
            State = "стоит";
        }

        protected override void ReadDriverInput(Keyboard kb)
        {
            slewIn = (kb.eKey.isPressed ? 1f : 0f) - (kb.qKey.isPressed ? 1f : 0f);
            luffIn = (kb.iKey.isPressed ? 1f : 0f) - (kb.kKey.isPressed ? 1f : 0f);
            extIn = (kb.oKey.isPressed ? 1f : 0f) - (kb.uKey.isPressed ? 1f : 0f);
            ropeIn = (kb.pageDownKey.isPressed ? 1f : 0f) - (kb.pageUpKey.isPressed ? 1f : 0f);
            driveInput = new Vector2((kb.dKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed ? 1f : 0f),
                (kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f));
            if (brakeHeld) driveInput = Vector2.zero;   // Space — тормоз: гусеницы/колёса останавливаются
            if (kb.zKey.wasPressedThisFrame) deployWanted = !deployWanted;
            if (kb.tKey.wasPressedThisFrame) ToggleHook();
        }

        void ToggleHook()
        {
            if (carried != null) { Release(); return; }
            BrickPallet best = null;
            float bestD = 1.0f;
            foreach (var p in FindObjectsByType<BrickPallet>())
            {
                float d = Vector3.Distance(p.HookPoint, hook.position);
                if (d < bestD) { bestD = d; best = p; }
            }
            if (best != null) Attach(best);
            else Village.Core.PhotoMode.Toast("Опустите крюк к поддону (ближе 1 м к точке строп)");
        }

        void Manual(float dt)
        {
            slewT = slew + slewIn * slewSpeed * dt * 1.5f;
            luffT = Mathf.Clamp(luff + luffIn * luffSpeed * dt * 1.5f, luffLimits.x, luffLimits.y);
            extT = Mathf.Clamp(extension + extIn * extendSpeed * dt * 1.5f, 0f, maxExtension);
            ropeT = Mathf.Clamp(ropeLength + ropeIn * winchSpeed * dt * 1.5f, ropeLimits.x, ropeLimits.y);
            SpeedMps = 0f;
            if (outrig > 0.001f || driveInput.sqrMagnitude < 0.01f) { steer = Mathf.MoveTowards(steer, 0f, 40f * dt); return; }
            // Велосипедная модель: курс меняется со скоростью ω = v·tg δ / L.
            float v = driveInput.y * driveSpeed;
            steer = Mathf.MoveTowards(steer, driveInput.x * 30f, 40f * dt);
            float yaw = transform.eulerAngles.y + v * Mathf.Tan(steer * Mathf.Deg2Rad) / wheelBase * Mathf.Rad2Deg * dt;
            Vector3 fwd = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            Vector3 delta = fwd * (v * dt);
            if (Blocked(delta)) return;
            // Поза: высоты под задним и передним мостами (корень — задний мост).
            Vector3 rear = body.position + delta, right = Quaternion.Euler(0f, yaw, 0f) * Vector3.right;
            float rl = GroundY(rear - right), rr = GroundY(rear + right);
            float fl = GroundY(rear + fwd * wheelBase - right), fr = GroundY(rear + fwd * wheelBase + right);
            float pitch = Mathf.Atan2((fl + fr) - (rl + rr), 2f * wheelBase) * Mathf.Rad2Deg;
            float roll = Mathf.Atan2((fl + rl) - (fr + rr), 4f) * Mathf.Rad2Deg;
            rear.y = (rl + rr) * 0.5f;
            body.MovePosition(rear);
            body.MoveRotation(Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(-pitch, 0f, -roll));
            SpeedMps = Mathf.Abs(v);
            wheelSpin += v * dt / wheelRadius * Mathf.Rad2Deg;
        }

        // ---------- Сохранение ----------

        protected override float[] CaptureValues() => new[] { slew, luff, extension, ropeLength, outrig, Delivered };

        protected override void RestoreValues(float[] v)
        {
            if (v == null || v.Length < 6) return;
            if (carried != null) Release();
            slew = slewT = v[0]; luff = luffT = v[1]; extension = extT = v[2]; ropeLength = ropeT = v[3];
            outrig = v[4]; deployWanted = outrig > 0.5f;
            Delivered = (int)v[5];
            phase = Phase.Idle;
            ApplyPose();
            if (hook != null)
            {
                hook.position = TipPosition + Vector3.down * ropeLength;
                if (!hook.isKinematic) hook.linearVelocity = Vector3.zero;
            }
        }
    }
}
