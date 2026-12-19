using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using Village.Life;

namespace Village.Construction
{
    /// <summary>
    /// Гусеничный экскаватор (типа ЭО-4121): поворотная платформа, стрела, рукоять, ковш — цепь шарниров с
    /// «моторами»: угол каждого шарнира идёт к цели с ограниченной скоростью, а все шарниры одного движения
    /// приходят одновременно (синхронное позиционирование: T = max|Δθᵢ|/ωᵢ, скорость шарнира |Δθᵢ|/T).
    /// Куда ставить шарниры, решает обратная задача кинематики: поворот платформы ψ = atan2(x, z) − asin(b/ρ)
    /// (плоскость стрелы смещена вбок на b), затем в плоскости стрелы — двухзвенник «стрела–рукоять» по теореме
    /// косинусов (ConstructionMath.TwoLinkIK) для запястья W = P − ℓ₃(cos φ, sin φ), где P — кромка ковша,
    /// φ — нужный угол ковша к горизонту; угол ковша относительно рукояти θ₃ = φ − θ₁ − θ₂.
    /// Ковш черпает, когда кромка ниже поверхности (кучи или котлована) и ковш закрывается; высыпает гранулами,
    /// когда зев смотрит вниз. Цикл: копать → поднять → повернуть к самосвалу → высыпать → вернуться.
    /// Клавиши (в кабине): Q/E — поворот платформы, I/K — стрела, J/L — рукоять, U/O — ковш, W/S/A/D — гусеницы.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class Excavator : ConstructionMachine
    {
        static readonly ProfilerMarker Marker = new("Construction.Excavator");

        [Header("Звенья")]
        public Transform turret;
        public Transform boom, stick, bucket, bucketTip, bucketMouth;
        public BulkReceiver bucketFill;
        public float boomLength = 5.2f, stickLength = 2.6f, bucketLength = 1.25f;

        [Header("Ходовая")]
        public TrackBelt leftTrack = new();
        public TrackBelt rightTrack = new();
        public float gauge = 2.4f;
        public float halfLength = 2.0f, halfWidth = 1.5f;
        public float maxTrackSpeed = 1.2f;

        [Header("Приводы, °/с")]
        public float slewSpeed = 28f;
        public float boomSpeed = 24f, stickSpeed = 30f, bucketSpeed = 60f;
        public Vector2 boomLimits = new(-50f, 60f);
        public Vector2 stickLimits = new(-160f, -30f);
        public Vector2 bucketLimits = new(-165f, 60f);

        [Header("Грунт")]
        [Tooltip("Ёмкость ковша, м³ (рыхлый).")]
        public float bucketCapacity = 1f;
        [Tooltip("Порция объёма на одну гранулу при высыпании, м³.")]
        public float granuleVolume = 1f / 24f;
        [Tooltip("Коэффициент разрыхления: 1 м³ в массиве → 1,25 м³ в ковше.")]
        public float bulking = 1.25f;
        [Tooltip("Ручной грунт землекопов (черпать в первую очередь).")]
        public SoilHeap spoil;
        [Tooltip("Точки копания в котловане (мировые).")]
        public Vector3[] digSpots;
        [Tooltip("Досягаемость кромкой ковша от оси платформы, м.")]
        public float reach = 7.6f;

        public struct Joints
        {
            public float slew, boom, stick, bucket;
        }

        enum Phase { Idle, Park, ToDig, Penetrate, Drag, Curl, Lift, WaitTruck, Swing, Dump, Return }

        [System.NonSerialized] Joints joints, target;
        [System.NonSerialized] Phase phase;
        [System.NonSerialized] DumpTruck truck;
        [System.NonSerialized] bool loading, demo;
        [System.NonSerialized] float deliveredThisLoad, dumpAccumulator, phaseTime;
        [System.NonSerialized] Vector3 digFar, digNear;
        [System.NonSerialized] int spotIndex;
        [System.NonSerialized] Vector2 driveInput;
        [System.NonSerialized] float slewIn, boomIn, stickIn, bucketIn;

        public override string Kind => "excavator";
        public override string DriverHelp =>
            "Экскаватор: Q/E — поворот платформы, I/K — стрела, J/L — рукоять, U/O — ковш (закрыть/открыть), " +
            "W/S — вперёд/назад, A/D — разворот на гусеницах. Ковш черпает кромкой ниже поверхности кучи/котлована, " +
            "высыпает зевом вниз. Space — тормоз, C — камера, F или Esc — выйти";
        public override float LoadM3 => bucketFill != null ? bucketFill.Volume : 0f;
        public override float LoadFraction => bucketCapacity > 0f ? LoadM3 / bucketCapacity : 0f;
        public override bool IsWorking => loading || phase != Phase.Idle && phase != Phase.Park;
        /// <summary>Идёт погрузка самосвала (RequestLoad).</summary>
        public bool Loading => loading;
        /// <summary>Ковш далеко от кузова (копает или стоит) — самосвалу можно трогаться.</summary>
        public bool ArmClear => phase is Phase.Idle or Phase.Park or Phase.ToDig or Phase.Penetrate or Phase.Drag or Phase.Curl;
        public Joints CurrentJoints => joints;
        public event System.Action<Excavator> LoadFinished;

        protected override void Awake()
        {
            base.Awake();
            joints = new Joints { slew = 0f, boom = 10f, stick = -100f, bucket = -60f };
            target = joints;
        }

        void Start()
        {
            SnapToGround(halfLength, halfWidth);
            leftTrack.Place();
            rightTrack.Place();
            ApplyJoints();
            BeginPark();
        }

        // ---------- Команды ----------

        /// <summary>Грузить самосвал, пока он не заполнится (или пока не кончится грунт).</summary>
        public void RequestLoad(DumpTruck dumpTruck, bool asDemo = false)
        {
            if (IsDriven || dumpTruck == null) return;
            truck = dumpTruck;
            demo |= asDemo;
            if (loading) return;
            loading = true;
            deliveredThisLoad = 0f;
            if (phase == Phase.Idle || phase == Phase.Park) BeginDig();
        }

        public void StopWork()
        {
            loading = false;
            demo = false;
            if (!IsDriven && LoadM3 <= 0.01f) BeginPark();
        }

        // ---------- Кинематика ----------

        /// <summary>
        /// ОЗК: углы шарниров, при которых кромка ковша в мировой точке tip, а ковш наклонён к горизонту на bucketAbsDeg.
        /// false — точка вне досягаемости (углы — ближайшие возможные).
        /// </summary>
        public bool Solve(Vector3 tip, float bucketAbsDeg, out Joints result)
        {
            Vector3 d = transform.InverseTransformPoint(tip) - turret.localPosition;
            float rho = Mathf.Sqrt(d.x * d.x + d.z * d.z);
            float bx = boom.localPosition.x;
            float slew = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
            if (rho > Mathf.Abs(bx) + 1e-3f) slew -= Mathf.Asin(Mathf.Clamp(bx / rho, -1f, 1f)) * Mathf.Rad2Deg;
            Vector3 q = Quaternion.Euler(0f, -slew, 0f) * d;
            var p = new Vector2(q.z - boom.localPosition.z, q.y - boom.localPosition.y);
            float phi = bucketAbsDeg * Mathf.Deg2Rad;
            var wrist = p - bucketLength * new Vector2(Mathf.Cos(phi), Mathf.Sin(phi));
            bool ok = ConstructionMath.TwoLinkIK(wrist, boomLength, stickLength, out float t1, out float t2);
            result = new Joints { slew = slew, boom = t1 * Mathf.Rad2Deg, stick = t2 * Mathf.Rad2Deg };
            result.bucket = bucketAbsDeg - result.boom - result.stick;
            // Приводим θ₃ к окну ±180° вокруг середины хода ковша (иначе −190° «завернулось» бы в +170° и упёрлось не в тот край).
            float mid = (bucketLimits.x + bucketLimits.y) * 0.5f;
            result.bucket = mid + Mathf.Repeat(result.bucket - mid + 180f, 360f) - 180f;
            float b1 = Mathf.Clamp(result.boom, boomLimits.x, boomLimits.y);
            float b2 = Mathf.Clamp(result.stick, stickLimits.x, stickLimits.y);
            float b3 = Mathf.Clamp(result.bucket, bucketLimits.x, bucketLimits.y);
            ok &= Mathf.Approximately(b1, result.boom) && Mathf.Approximately(b2, result.stick) && Mathf.Approximately(b3, result.bucket);
            result.boom = b1; result.stick = b2; result.bucket = b3;
            return ok;
        }

        /// <summary>Прямая задача (проверка): мировая точка кромки при углах j.</summary>
        public Vector3 TipFor(Joints j)
        {
            var saved = joints;
            joints = j;
            ApplyJoints();
            var tip = bucketTip.position;
            joints = saved;
            ApplyJoints();
            return tip;
        }

        public void SetJoints(Joints j)
        {
            joints = target = j;
            ApplyJoints();
        }

        void ApplyJoints()
        {
            if (turret == null) return;
            turret.localRotation = Quaternion.Euler(0f, joints.slew, 0f);
            boom.localRotation = Quaternion.Euler(-joints.boom, 0f, 0f);
            stick.localRotation = Quaternion.Euler(-joints.stick, 0f, 0f);
            bucket.localRotation = Quaternion.Euler(-joints.bucket, 0f, 0f);
        }

        /// <summary>Синхронный шаг всех шарниров к цели; true — пришли.</summary>
        bool MoveJoints(float dt)
        {
            float ds = Mathf.DeltaAngle(joints.slew, target.slew);
            float d1 = target.boom - joints.boom, d2 = target.stick - joints.stick, d3 = target.bucket - joints.bucket;
            float time = Mathf.Max(Mathf.Max(Mathf.Abs(ds) / slewSpeed, Mathf.Abs(d1) / boomSpeed),
                Mathf.Max(Mathf.Abs(d2) / stickSpeed, Mathf.Abs(d3) / bucketSpeed));
            if (time <= dt)
            {
                joints = target;
                rpm = Mathf.MoveTowards(rpm, 0.2f, dt);
                return true;
            }
            float k = dt / time;
            joints.slew += ds * k; joints.boom += d1 * k; joints.stick += d2 * k; joints.bucket += d3 * k;
            rpm = Mathf.MoveTowards(rpm, 0.85f, dt * 2f);
            return false;
        }

        // ---------- Цикл ----------

        void FixedUpdate()
        {
            using (Marker.Auto())
            {
                float dt = Time.fixedDeltaTime;
                if (IsDriven) DriveStep(dt);
                else
                {
                    AutoStep(dt);
                    SpeedMps = 0f;
                }
                ApplyJoints();
                Scoop(dt);
                Dump(dt);
            }
        }

        void Go(Phase p, Vector3 tip, float bucketAbs)
        {
            phase = p;
            phaseTime = 0f;
            Solve(tip, bucketAbs, out target);
        }

        void BeginPark()
        {
            phase = Phase.Park;
            phaseTime = 0f;
            // Ковш опущен на землю в 5 м перед платформой, стрела — туда же, куда смотрела.
            var dir = Quaternion.Euler(0f, joints.slew, 0f) * Vector3.forward;
            var p = transform.TransformPoint(turret.localPosition + dir * 5.5f);
            p.y = GroundY(p) + 0.15f;
            Solve(p, -100f, out target);
        }

        bool PickDigPoint()
        {
            Vector3 axis = turret.position;
            if (spoil != null && spoil.HighestPoint(axis, reach, 0.3f, out var top, out _))
            {
                digFar = top;
                digFar.y = spoil.SurfaceY(top);
            }
            else if (ConstructionPit.Instance != null && !ConstructionPit.Instance.Finished && digSpots != null && digSpots.Length > 0)
            {
                digFar = digSpots[spotIndex++ % digSpots.Length];
                digFar.y = GroundY(digFar);
            }
            else return false;
            Vector3 back = axis - digFar;
            back.y = 0f;
            digNear = digFar + back.normalized * 1.6f;
            digNear.y = SurfaceAt(digNear);
            return true;
        }

        void BeginDig()
        {
            if (!PickDigPoint())
            {
                State = "нет грунта в досягаемости";
                FinishLoad();
                return;
            }
            State = "копает";
            Go(Phase.ToDig, digFar + Vector3.up * 1.2f, -95f);
        }

        void FinishLoad()
        {
            bool was = loading;
            loading = false;
            demo = false;
            BeginPark();
            if (was) LoadFinished?.Invoke(this);
        }

        void AutoStep(float dt)
        {
            phaseTime += dt;
            bool arrived = MoveJoints(dt);
            switch (phase)
            {
                case Phase.Idle:
                    break;
                case Phase.Park:
                    if (arrived) { phase = Phase.Idle; State = "стоит"; }
                    break;
                case Phase.ToDig:
                    if (arrived) Go(Phase.Penetrate, digFar + Vector3.down * 0.3f, -100f);
                    break;
                case Phase.Penetrate:
                    if (arrived) Go(Phase.Drag, digNear + Vector3.down * 0.25f, -140f);
                    break;
                case Phase.Drag:
                    if (arrived) Go(Phase.Curl, digNear + Vector3.up * 0.5f, -170f);
                    break;
                case Phase.Curl:
                    if (arrived)
                    {
                        TopUp();
                        Go(Phase.Lift, digNear + Vector3.up * 3.2f, -170f);
                    }
                    break;
                case Phase.Lift:
                    if (arrived)
                    {
                        phase = Phase.WaitTruck;
                        State = "ждёт самосвал";
                    }
                    break;
                case Phase.WaitTruck:
                    if (truck != null && truck.ReadyForLoad)
                    {
                        State = "поворот к самосвалу";
                        Go(Phase.Swing, truck.BedCenter + Vector3.up * 2.9f, -170f);
                    }
                    else if (!loading && LoadM3 <= 0.01f) BeginPark();
                    break;
                case Phase.Swing:
                    if (truck == null || !truck.ReadyForLoad) { phase = Phase.WaitTruck; break; }
                    if (arrived)
                    {
                        State = "высыпает в кузов";
                        Go(Phase.Dump, truck.BedCenter + Vector3.up * 3.1f, -15f);
                    }
                    break;
                case Phase.Dump:
                    if (arrived && LoadM3 <= 0.001f && phaseTime > 1.2f)
                    {
                        bool full = truck == null || deliveredThisLoad >= truck.Capacity - bucketCapacity * 0.6f;
                        if (!loading || full) FinishLoad();
                        else
                        {
                            phase = Phase.Return;
                            BeginDig();
                        }
                    }
                    break;
            }
        }

        /// <summary>Если геометрия не дала полный ковш (мелкая куча), добираем до ёмкости из того же источника.</summary>
        void TopUp()
        {
            if (bucketFill == null) return;
            float need = bucketCapacity - bucketFill.Volume;
            if (need > 0.05f) bucketFill.Add(TakeSoil(digNear, need));
        }

        // ---------- Грунт ----------

        float SurfaceAt(Vector3 p)
        {
            foreach (var heap in SoilHeap.All)
                if (heap.ContainsXZ(p) && heap.DepthAt(p) > 0.03f) return heap.SurfaceY(p);
            return GroundY(p);
        }

        static bool InPit(Vector3 p)
        {
            var pit = ConstructionPit.Instance;
            return pit != null && p.x > pit.min.x + 1f && p.x < pit.max.x - 1f && p.z > pit.min.y + 1f && p.z < pit.max.y - 1f;
        }

        /// <summary>Взять до volume м³ рыхлого грунта в точке: из кучи (если она там есть) или из котлована.</summary>
        float TakeSoil(Vector3 at, float volume)
        {
            foreach (var heap in SoilHeap.All)
                if (heap.ContainsXZ(at) && heap.DepthAt(at) > 0.03f)
                    return heap.Scoop(at, 1.3f, volume);
            var pit = ConstructionPit.Instance;
            if (pit != null && InPit(at) && !pit.Finished) return pit.Excavate(volume / bulking) * bulking;
            return 0f;
        }

        /// <summary>Черпание: кромка ниже поверхности и ковш закрывается (угол ковша к горизонту убывает) — ковш наполняется.</summary>
        [System.NonSerialized] float lastBucketAbs;
        void Scoop(float dt)
        {
            if (bucketFill == null || bucketTip == null) return;
            float abs = joints.boom + joints.stick + joints.bucket;
            float closing = lastBucketAbs - abs;
            lastBucketAbs = abs;
            if (closing <= 0.01f || bucketFill.Volume >= bucketCapacity) return;
            Vector3 tip = bucketTip.position;
            if (tip.y > SurfaceAt(tip) - 0.05f) return;
            float rate = bucketCapacity / 1.5f;                              // полный ковш за ~1,5 с резания
            bucketFill.Add(TakeSoil(tip, Mathf.Min(rate * dt, bucketCapacity - bucketFill.Volume)));
        }

        /// <summary>Высыпание: зев смотрит вниз — грунт выходит гранулами (~1 м³/с); нет свободных тел — сразу в ёмкость под ковшом.</summary>
        void Dump(float dt)
        {
            if (bucketFill == null || bucketFill.Volume <= 0f || bucketMouth == null) return;
            if (!IsDriven && phase != Phase.Dump) return;                    // в цикле грунт высыпается только над кузовом
            float down = Vector3.Dot(bucketFill.transform.up, Vector3.down);
            if (down < 0.35f) return;
            dumpAccumulator += bucketCapacity * 1.1f * down * dt;
            var granules = BulkGranules.Instance;
            while (dumpAccumulator >= granuleVolume && bucketFill.Volume > 0f)
            {
                float v = bucketFill.Take(Mathf.Min(granuleVolume, dumpAccumulator));
                dumpAccumulator -= granuleVolume;
                deliveredThisLoad += v;
                var jitter = new Vector3(Random.Range(-0.4f, 0.4f), 0f, Random.Range(-0.4f, 0.4f));
                Vector3 p = bucketMouth.position + Vector3.down * 0.3f + jitter * 0.5f;
                if (granules != null && granules.Spawn(p, Vector3.down * 0.5f + Random.insideUnitSphere * 0.3f, v)) continue;
                DirectDrop(p, v);
            }
            if (bucketFill.Volume <= 0f) dumpAccumulator = 0f;
        }

        /// <summary>Лимит гранул исчерпан: объём падает прямо в ёмкость под точкой (кузов) или в кучу.</summary>
        static void DirectDrop(Vector3 p, float v)
        {
            foreach (var r in BulkReceiver.All)
                if (r.acceptsGranules && r.Contains(p, 4f)) { v = r.Add(v); break; }
            if (v > 0f) BulkGranules.DepositNearest(p, v);
        }

        // ---------- Вождение ----------

        protected override void OnEnterDriving()
        {
            loading = false;
            demo = false;
            phase = Phase.Idle;
            target = joints;
            State = "под управлением игрока";
        }

        protected override void OnExitDriving()
        {
            driveInput = Vector2.zero;
            slewIn = boomIn = stickIn = bucketIn = 0f;
            State = "стоит";
        }

        protected override void ReadDriverInput(Keyboard kb)
        {
            driveInput = new Vector2((kb.dKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed ? 1f : 0f),
                (kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f));
            if (brakeHeld) driveInput = Vector2.zero;   // Space — тормоз: гусеницы/колёса останавливаются
            slewIn = (kb.eKey.isPressed ? 1f : 0f) - (kb.qKey.isPressed ? 1f : 0f);
            boomIn = (kb.iKey.isPressed ? 1f : 0f) - (kb.kKey.isPressed ? 1f : 0f);
            stickIn = (kb.lKey.isPressed ? 1f : 0f) - (kb.jKey.isPressed ? 1f : 0f);
            bucketIn = (kb.oKey.isPressed ? 1f : 0f) - (kb.uKey.isPressed ? 1f : 0f);
        }

        void DriveStep(float dt)
        {
            joints.slew += slewIn * slewSpeed * dt;
            joints.boom = Mathf.Clamp(joints.boom + boomIn * boomSpeed * dt, boomLimits.x, boomLimits.y);
            joints.stick = Mathf.Clamp(joints.stick + stickIn * stickSpeed * dt, stickLimits.x, stickLimits.y);
            joints.bucket = Mathf.Clamp(joints.bucket + bucketIn * bucketSpeed * dt, bucketLimits.x, bucketLimits.y);
            target = joints;
            float v = driveInput.y * maxTrackSpeed, omega = driveInput.x * 0.5f;
            ConstructionMath.TankInverse(v, omega, gauge, maxTrackSpeed, out float vL, out float vR);
            if (Mathf.Abs(vL) + Mathf.Abs(vR) > 0.01f) TrackedStep(vL, vR, gauge, leftTrack, rightTrack, halfLength, halfWidth, dt);
            else SpeedMps = 0f;
            bool busy = Mathf.Abs(slewIn) + Mathf.Abs(boomIn) + Mathf.Abs(stickIn) + Mathf.Abs(bucketIn) + driveInput.sqrMagnitude > 0f;
            rpm = Mathf.MoveTowards(rpm, busy ? 0.85f : 0.2f, dt * 2f);
        }

        // ---------- Сохранение ----------

        protected override float[] CaptureValues() => new[] { joints.slew, joints.boom, joints.stick, joints.bucket, LoadM3 };

        protected override void RestoreValues(float[] v)
        {
            if (v == null || v.Length < 5) return;
            SetJoints(new Joints { slew = v[0], boom = v[1], stick = v[2], bucket = v[3] });
            bucketFill?.SetVolume(v[4]);
            loading = false;
            phase = Phase.Idle;
            poseInitialized = false;
            SnapToGround(halfLength, halfWidth);
        }
    }
}
