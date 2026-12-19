using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Village.Construction
{
    /// <summary>
    /// Гусеничный бульдозер (типа Т-130). Движение — танковая схема: v = (v_L + v_R)/2, ω = (v_L − v_R)/B
    /// (ConstructionMath.TankForward), траки бегут по контуру гусеницы на пройденный путь. Отвал на толкающих
    /// брусьях поднимается поворотом вокруг оси у гусениц (кромка поднимается на R·sin θ) и перекашивается.
    /// Опущенный отвал срезает кучу выше кромки и гонит грунт перед собой (SoilHeap.Cut — объём сохраняется),
    /// часть срезанного выпускает гранулами, которые коллайдер отвала толкает физически. Сопротивление призмы
    /// волочения замедляет машину: v = v₀ / (1 + k·V), V — объём грунта перед отвалом, м³.
    /// Рабочий цикл: подъехать к началу полосы → опустить отвал → толкать до конца полосы → поднять → задним ходом назад.
    /// Клавиши: W/S — вперёд/назад, A/D — поворот, I/K — отвал вверх/вниз, U/O — перекос.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class Bulldozer : ConstructionMachine
    {
        static readonly ProfilerMarker Marker = new("Construction.Bulldozer");

        [Header("Отвал")]
        public Transform blade;
        public Transform bladeTilt;
        public Transform bladeEdge;
        public float bladeHalfWidth = 1.6f;
        [Tooltip("Угол толкающих брусьев: вниз (заглубление) … вверх, градусы.")]
        public Vector2 bladeLimits = new(-5f, 18f);
        public float bladeSpeed = 9f;
        public float tiltLimit = 6f;
        [Tooltip("Насколько отвал заглубляется под поверхность при работе, м.")]
        public float workDepth = 0.12f;

        [Header("Ходовая")]
        public TrackBelt leftTrack = new();
        public TrackBelt rightTrack = new();
        public float gauge = 1.88f;
        public float halfLength = 1.7f, halfWidth = 1.2f;
        public float maxTrackSpeed = 1.8f;
        public float pushSpeed = 1.3f;

        [Header("Гранулы перед отвалом")]
        public float granuleShare = 0.15f;
        public float granuleVolume = 0.03f;

        [Header("Работа")]
        [Tooltip("Куча, которую планирует бульдозер.")]
        public SoilHeap heap;
        public Vector3 parkPosition;
        public float parkYaw;

        enum Phase { Idle, ToStart, AlignStart, Lower, Push, Raise, Back, ToPark, AlignPark }

        [System.NonSerialized] Phase phase;
        [System.NonSerialized] float bladeAngle = 10f, bladeTarget = 10f, tiltAngle;
        [System.NonSerialized] Vector3 laneStart, laneEnd;
        [System.NonSerialized] float cutRate, granuleAccumulator, vCmd, omegaCmd, pushedThisPass;
        [System.NonSerialized] Vector2 driveInput;
        [System.NonSerialized] float bladeIn, tiltIn;
        [System.NonSerialized] int passes;
        [System.NonSerialized] float prism;

        public override string Kind => "bulldozer";
        public override string DriverHelp =>
            "Бульдозер: W/S — вперёд/назад, A/D — поворот (разность скоростей гусениц), I/K — отвал вверх/вниз, " +
            "U/O — перекос отвала. Опущенный отвал срезает и толкает кучу. Space — тормоз, C — камера, F или Esc — выйти";
        /// <summary>Грунт перед отвалом (призма волочения), м³.</summary>
        public override float LoadM3 => prism;
        public override float LoadFraction => Mathf.Clamp01(prism / 4f);
        /// <summary>Наибольшая призма за текущий/последний проход, м³.</summary>
        public float PushedThisPass => pushedThisPass;
        public override bool IsWorking => phase != Phase.Idle;
        /// <summary>Отвал опущен и бульдозер в полосе работы (для блокировки зоны отвала самосвалом).</summary>
        public bool InDumpZone => phase is Phase.ToStart or Phase.AlignStart or Phase.Lower or Phase.Push or Phase.Raise or Phase.Back or Phase.ToPark;
        /// <summary>Едет к началу прохода (отвал ещё не работал) — может уступить дорогу самосвалу.</summary>
        public bool Approaching => phase is Phase.ToStart or Phase.AlignStart;
        /// <summary>Стоит на своей стоянке (вне зоны разгрузки).</summary>
        public bool AtPark => Flat(transform.position - parkPosition).magnitude < 1.5f;
        /// <summary>Сдвинуто за всё время, м³.</summary>
        public float PushedTotalM3 { get; private set; }
        public int Passes => passes;
        public event System.Action<Bulldozer> PassFinished;

        void Start()
        {
            SnapToGround(halfLength, halfWidth);
            leftTrack.Place();
            rightTrack.Place();
            ApplyBlade();
        }

        // ---------- Команды ----------

        /// <summary>Один проход: от start до end с опущенным отвалом, затем назад к start.</summary>
        public void PushLane(Vector3 start, Vector3 end)
        {
            if (IsDriven) return;
            laneStart = start;
            laneEnd = end;
            pushedThisPass = 0f;
            phase = Phase.ToStart;
            bladeTarget = bladeLimits.y;
            State = "едет к началу прохода";
        }

        public void GoPark()
        {
            if (IsDriven) return;
            phase = Phase.ToPark;
            bladeTarget = 6f;
            State = "едет на стоянку";
        }

        // ---------- Физика ----------

        void FixedUpdate()
        {
            using (Marker.Auto())
            {
                float dt = Time.fixedDeltaTime;
                float v = 0f, omega = 0f;
                if (IsDriven)
                {
                    bladeAngle = Mathf.Clamp(bladeAngle + bladeIn * bladeSpeed * dt, bladeLimits.x, bladeLimits.y);
                    bladeTarget = bladeAngle;
                    tiltAngle = Mathf.Clamp(tiltAngle + tiltIn * 4f * dt, -tiltLimit, tiltLimit);
                    v = driveInput.y * (driveInput.y > 0f ? maxTrackSpeed : maxTrackSpeed * 0.8f);
                    omega = driveInput.x * 0.6f;
                }
                else Auto(dt, out v, out omega);

                bladeAngle = Mathf.MoveTowards(bladeAngle, bladeTarget, bladeSpeed * dt);
                ApplyBlade();

                // Сопротивление призмы волочения: чем больше грунта перед отвалом, тем медленнее, v = v₀ / (1 + k·V).
                float drag = 1f / (1f + 0.08f * prism);
                vCmd = Mathf.MoveTowards(vCmd, v * drag, 1.5f * dt);
                omegaCmd = Mathf.MoveTowards(omegaCmd, omega, 1.2f * dt);
                ConstructionMath.TankInverse(vCmd, omegaCmd, gauge, maxTrackSpeed, out float vL, out float vR);
                if (Mathf.Abs(vL) + Mathf.Abs(vR) > 0.005f) TrackedStep(vL, vR, gauge, leftTrack, rightTrack, halfLength, halfWidth, dt);
                else SpeedMps = 0f;

                CutHeap(dt);
                rpm = Mathf.Clamp01(0.2f + SpeedMps / maxTrackSpeed * 0.4f + prism * 0.1f);
            }
        }

        void ApplyBlade()
        {
            if (blade != null) blade.localRotation = Quaternion.Euler(-bladeAngle, 0f, 0f);
            if (bladeTilt != null) bladeTilt.localRotation = Quaternion.Euler(0f, 0f, tiltAngle);
        }

        /// <summary>Угол брусьев, при котором кромка на workDepth ниже земли под ней (по текущей позе).</summary>
        float WorkAngle()
        {
            if (blade == null || bladeEdge == null) return 0f;
            float r = Vector3.Distance(blade.position, bladeEdge.position);
            Vector3 ground = bladeEdge.position;
            ground.y = GroundY(ground) - workDepth;
            // Высота кромки относительно оси брусьев: y = y₀ + r·sin(θ + θ₀); ищем θ, при котором кромка на нужной высоте.
            float current = bladeEdge.position.y - blade.position.y;
            float needed = ground.y - blade.position.y;
            float a0 = Mathf.Asin(Mathf.Clamp(current / Mathf.Max(0.1f, r), -1f, 1f)) - bladeAngle * Mathf.Deg2Rad;
            float a = Mathf.Asin(Mathf.Clamp(needed / Mathf.Max(0.1f, r), -1f, 1f)) - a0;
            return Mathf.Clamp(a * Mathf.Rad2Deg, bladeLimits.x, bladeLimits.y);
        }

        void Auto(float dt, out float v, out float omega)
        {
            v = 0f; omega = 0f;
            bool arrived;
            switch (phase)
            {
                case Phase.ToStart:
                    SteerTo(laneStart, false, maxTrackSpeed, 0.6f, out v, out omega, out arrived);
                    if (arrived) phase = Phase.AlignStart;
                    break;
                case Phase.AlignStart:
                    if (TurnTo(Quaternion.LookRotation(Flat(laneEnd - laneStart)).eulerAngles.y, out omega))
                    {
                        phase = Phase.Lower;
                        State = "опускает отвал";
                    }
                    break;
                case Phase.Lower:
                    bladeTarget = WorkAngle();
                    if (Mathf.Abs(bladeAngle - bladeTarget) < 0.3f)
                    {
                        phase = Phase.Push;
                        State = "толкает грунт";
                    }
                    break;
                case Phase.Push:
                    bladeTarget = WorkAngle();
                    SteerTo(laneEnd, false, pushSpeed, 0.5f, out v, out omega, out arrived);
                    if (arrived || PastEnd())
                    {
                        phase = Phase.Raise;
                        State = "поднимает отвал";
                        v = 0f;
                    }
                    break;
                case Phase.Raise:
                    bladeTarget = bladeLimits.y;
                    if (bladeAngle >= bladeLimits.y - 0.5f)
                    {
                        phase = Phase.Back;
                        State = "возвращается задним ходом";
                    }
                    break;
                case Phase.Back:
                    SteerTo(laneStart, true, maxTrackSpeed, 0.6f, out v, out omega, out arrived);
                    if (arrived)
                    {
                        passes++;
                        PushedTotalM3 += pushedThisPass;
                        phase = Phase.Idle;
                        State = $"проход сделан: сдвинуто {pushedThisPass:0.0} м³";
                        PassFinished?.Invoke(this);
                    }
                    break;
                case Phase.ToPark:
                    SteerTo(parkPosition, false, maxTrackSpeed, 0.8f, out v, out omega, out arrived);
                    if (arrived) phase = Phase.AlignPark;
                    break;
                case Phase.AlignPark:
                    if (TurnTo(parkYaw, out omega))
                    {
                        phase = Phase.Idle;
                        State = "стоит";
                    }
                    break;
            }
        }

        bool PastEnd()
        {
            Vector3 lane = Flat(laneEnd - laneStart);
            return Vector3.Dot(Flat(transform.position - laneEnd), lane) > 0f;
        }

        static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);

        /// <summary>Срез кучи кромкой отвала, пока машина едет вперёд; часть срезанного — гранулами перед отвалом.</summary>
        void CutHeap(float dt)
        {
            float cut = 0f;
            float vForward = Vector3.Dot(body != null && !body.isKinematic ? body.linearVelocity : transform.forward * vCmd, transform.forward);
            if (bladeEdge != null && vForward > 0.05f)
            {
                Vector3 edge = bladeEdge.position;
                Vector3 fwd = transform.forward;
                foreach (var h in SoilHeap.All)
                {
                    if (!h.ContainsXZ(edge, bladeHalfWidth + 1f)) continue;
                    cut += h.Cut(edge, fwd, bladeHalfWidth, edge.y);
                }
                if (cut > 0f) ReleaseGranules(cut, edge, fwd);
            }
            cutRate = Mathf.Lerp(cutRate, cut / Mathf.Max(1e-4f, dt), 1f - Mathf.Exp(-dt * 3f));
            // Призма волочения — грунт в полосе перед отвалом (тот, что едет вместе с ним).
            prism = 0f;
            if (cut > 0f && bladeEdge != null)
                foreach (var h in SoilHeap.All)
                    if (h.ContainsXZ(bladeEdge.position, 2f)) prism += h.VolumeInCircle(bladeEdge.position + transform.forward * 1.1f, bladeHalfWidth);
            pushedThisPass = Mathf.Max(pushedThisPass, prism);
        }

        /// <summary>Доля среза вылетает гранулами на призму перед отвалом (они возвращаются в кучу, когда осядут).</summary>
        void ReleaseGranules(float cut, Vector3 edge, Vector3 fwd)
        {
            var granules = BulkGranules.Instance;
            if (granules == null || granules.Free < 20) return;
            granuleAccumulator += cut * granuleShare;
            int guard = 4;
            while (granuleAccumulator >= granuleVolume && guard-- > 0)
            {
                // Объём гранулы берём обратно из кучи в той же точке, где она появится, — баланс не нарушается.
                Vector3 p = edge + fwd * 0.9f + transform.right * Random.Range(-bladeHalfWidth, bladeHalfWidth) * 0.8f;
                float taken = 0f;
                foreach (var h in SoilHeap.All)
                    if (h.ContainsXZ(p)) { taken = h.Scoop(p, 0.8f, granuleVolume); break; }
                granuleAccumulator -= granuleVolume;
                if (taken <= 0f) continue;
                p.y = edge.y + 0.9f;
                Vector3 vel = fwd * (SpeedMps + 0.4f) + Vector3.up * 0.8f + Random.insideUnitSphere * 0.4f;
                if (!granules.Spawn(p, vel, taken)) BulkGranules.DepositNearest(p, taken);
            }
        }

        // ---------- Вождение ----------

        protected override void OnEnterDriving()
        {
            phase = Phase.Idle;
            State = "под управлением игрока";
        }

        protected override void OnExitDriving()
        {
            driveInput = Vector2.zero;
            bladeIn = tiltIn = 0f;
            State = "стоит";
        }

        protected override void ReadDriverInput(Keyboard kb)
        {
            driveInput = new Vector2((kb.dKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed ? 1f : 0f),
                (kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f));
            if (brakeHeld) driveInput = Vector2.zero;   // Space — тормоз: гусеницы/колёса останавливаются
            bladeIn = (kb.iKey.isPressed ? 1f : 0f) - (kb.kKey.isPressed ? 1f : 0f);
            tiltIn = (kb.oKey.isPressed ? 1f : 0f) - (kb.uKey.isPressed ? 1f : 0f);
        }

        // ---------- Сохранение ----------

        protected override float[] CaptureValues() => new[] { bladeAngle, PushedTotalM3, passes };

        protected override void RestoreValues(float[] v)
        {
            if (v == null || v.Length < 3) return;
            bladeAngle = bladeTarget = v[0];
            PushedTotalM3 = v[1];
            passes = (int)v[2];
            phase = Phase.Idle;
            poseInitialized = false;
            SnapToGround(halfLength, halfWidth);
            ApplyBlade();
        }
    }
}
