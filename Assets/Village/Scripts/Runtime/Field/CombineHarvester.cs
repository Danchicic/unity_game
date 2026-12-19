using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Life;

namespace Village.Field
{
    /// <summary>
    /// Зерноуборочный комбайн СК-5 «Нива» («combine-1»). Кинематика — Vehicle с управляемым задним мостом
    /// (rearSteer: опорная точка — передний ведущий мост). Когда поле созрело и идёт смена (9–20 ч или демо),
    /// едет на поле и убирает челноком загонами ширины жатки (5 м с перекрытием 5 %): жатка опускается перед
    /// кромкой (поворот вокруг шарнира наклонной камеры), мотовило крутится, сзади летит солома; линия среза
    /// «рисует» в маске «убрано», намолот = урожайность × площадь идёт в бункер (6 т). Бункер полон или поле убрано —
    /// комбайн встаёт на краю поля в позу выгрузки, раскладывает шнек и ждёт отвозчика (трактор с прицепом):
    /// поток зерна (частицы) идёт в кузов со скоростью unloadRate. Нет отвозчика 2 минуты — зерно уходит
    /// «машиной со стороны» сразу на склад, чтобы не простаивать.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class CombineHarvester : FieldMachine
    {
        static readonly ProfilerMarker Marker = new("Field.Combine");
        static readonly List<CombineHarvester> all = new();
        public static IReadOnlyList<CombineHarvester> All => all;

        [Header("Узлы модели")]
        public Transform header, reel, auger, spout, grainHeap;
        [Tooltip("Поворот жатки при подъёме (добавка к рабочей позе), град.")]
        public Vector3 headerRaisedEuler = new(-9f, 0f, 0f);
        [Tooltip("Поза сложенного шнека (абсолютная localEuler).")]
        public Vector3 augerFoldedEuler = new(0f, -90f, 0f);
        public ParticleSystem grainFx, strawFx, chaffDustFx;

        [Header("Уборка")]
        public float headerWidth = 5f;
        [Tooltip("От переднего моста до линии среза, м.")]
        public float cutAhead = 3.0f;
        public float harvestSpeed = 1.6f;
        public float bunkerCapacity = 6f;
        [Tooltip("Выгрузка шнеком, т/с масштабированного времени.")]
        public float unloadRate = 0.06f;
        public float headerTime = 1.5f;
        public float augerTime = 2.5f;
        [Tooltip("Сколько ждать отвозчика, с.")]
        public float haulerTimeout = 120f;

        public float BunkerTons { get; private set; }
        public float Bunker01 => BunkerTons / Mathf.Max(0.01f, bunkerCapacity);
        public float HeaderLowered01 { get; private set; }
        public float AugerOut01 { get; private set; }
        /// <summary>Стоит в позе выгрузки и ждёт/принимает отвозчика.</summary>
        public bool WaitingForHauler { get; private set; }
        public bool Unloading => hauler != null && WaitingForHauler;
        /// <summary>Нужен отвозчик: идёт уборка или на краю поля ждёт выгрузки.</summary>
        public bool NeedsHauler => CurrentField != null && (harvesting || WaitingForHauler || Task == FieldOp.Harvest);
        public override float LoadTons => BunkerTons;
        public override string ImplementName => "Жатка ЖНУ-5";
        /// <summary>Точка носика выгрузного шнека в разложенном положении (мир).</summary>
        public Vector3 SpoutPoint => spout != null ? SpoutOpen() : transform.position - transform.right * 5f;
        protected override float SavedTons { get => BunkerTons; set => SetBunker(value); }

        bool harvesting, northbound, twinWorking, twinPending;
        int jobRows;   // загонов с последнего выезда (для сокращённого демо)
        FieldTractor hauler;
        float waitTimer, paintTimer, fxTimer, reelAngle;
        Vector3 lastCut;
        bool hasCut;
        Quaternion headerWork = Quaternion.identity, augerOpen = Quaternion.identity;
        Vector3 heapScale = Vector3.one;
        Vector3[] twinPoints;
        FieldOp twinOp;

        protected override void Awake()
        {
            base.Awake();
            if (header != null) headerWork = header.localRotation;
            if (auger != null) augerOpen = auger.localRotation;
            if (grainHeap != null) heapScale = grainHeap.localScale;
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            all.Add(this);
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            all.Remove(this);
        }

        void Start()
        {
            Vehicle.Teleport(parkPoint, parkYaw);
            SetBunker(0f);
            AugerOut01 = 0f;
            ApplyPoses();
            ParkNow("Стоит на машинном дворе");
        }

        /// <summary>Носик при разложенном шнеке: текущая точка, повёрнутая из текущей позы шнека в рабочую.</summary>
        Vector3 SpoutOpen()
        {
            if (auger == null) return spout.position;
            Vector3 local = auger.parent.InverseTransformPoint(spout.position) - auger.localPosition;
            local = augerOpen * (Quaternion.Inverse(auger.localRotation) * local);
            return auger.parent.TransformPoint(auger.localPosition + local);
        }

        void SetBunker(float tons)
        {
            BunkerTons = Mathf.Clamp(tons, 0f, bunkerCapacity);
            if (grainHeap != null)
            {
                grainHeap.gameObject.SetActive(BunkerTons > 0.02f);
                grainHeap.localScale = new Vector3(heapScale.x, heapScale.y * Mathf.Max(0.05f, Bunker01), heapScale.z);
            }
        }

        protected override void OnGoHome()
        {
            harvesting = twinWorking = false;
            foreach (var f in FieldCycle.All) f.Release(this);
            Dispatch();
        }

        protected override bool CanFinishLeg() => !WaitingForHauler;

        void Update()
        {
            using (Marker.Auto())
            {
                float dt = Time.deltaTime;
                bool lower = twinWorking || harvesting && CurrentField != null &&
                    InWorkZone(CurrentField, CutPoint, northbound, Mathf.Max(1.5f, Vehicle.Speed * headerTime));
                HeaderLowered01 = Mathf.MoveTowards(HeaderLowered01, lower ? 1f : 0f, dt / headerTime);
                AugerOut01 = Mathf.MoveTowards(AugerOut01, WaitingForHauler ? 1f : 0f, dt / augerTime);
                bool cutting = HeaderLowered01 > 0.95f && Vehicle.SignedSpeed > 0.3f;
                if (HeaderLowered01 > 0.5f) reelAngle = (reelAngle + dt * 240f) % 360f;   // ~40 об/мин
                ApplyPoses();
                Vehicle.ExtraLoad = cutting ? 0.65f : (WaitingForHauler ? 0.3f : 0.1f);

                paintTimer -= dt;
                if (paintTimer <= 0f)
                {
                    paintTimer = 0.1f;
                    Cut(cutting);
                }
                if (WaitingForHauler) UpdateUnload(dt);
                fxTimer -= dt;
                if (fxTimer <= 0f)
                {
                    fxTimer = 0.25f;
                    SetRate(strawFx, cutting ? 30f : 0f);
                    SetRate(chaffDustFx, cutting ? 15f : 0f);
                    SetRate(grainFx, Unloading && AugerOut01 > 0.95f && BunkerTons > 0.01f ? 150f : 0f);
                }

                logicTimer -= dt;
                if (logicTimer > 0f) return;
                logicTimer = 0.25f;
                Think();
            }
        }

        static void SetRate(ParticleSystem ps, float rate)
        {
            if (ps == null) return;
            var e = ps.emission;
            e.rateOverTime = rate;
        }

        void ApplyPoses()
        {
            if (header != null)
                header.localRotation = headerWork * Quaternion.Euler(headerRaisedEuler * (1f - Mathf.SmoothStep(0f, 1f, HeaderLowered01)));
            if (reel != null) reel.localRotation = Quaternion.Euler(reelAngle, 0f, 0f);
            if (auger != null)
                auger.localRotation = Quaternion.Slerp(Quaternion.Euler(augerFoldedEuler), augerOpen, Mathf.SmoothStep(0f, 1f, AugerOut01));
        }

        Vector3 CutPoint => transform.position + FieldMath.Flat(transform.forward).normalized * cutAhead;

        /// <summary>Линия среза от прошлой точки до текущей — в маску «убрано»; намолот — в бункер.</summary>
        void Cut(bool cutting)
        {
            Vector3 p = CutPoint;
            if (cutting && hasCut && BunkerTons < bunkerCapacity)
            {
                var f = FieldCycle.At(p, headerWidth) ?? CurrentField;
                if (f != null)
                {
                    float tons = f.Paint(FieldOp.Harvest, lastCut, p, headerWidth);
                    if (tons > 0f)
                    {
                        f.AddHarvested(tons);
                        SetBunker(BunkerTons + tons);
                    }
                }
            }
            lastCut = p;
            hasCut = cutting;
        }

        void Think()
        {
            if (twinPending)
            {
                StartTwin();
                return;
            }
            RunLegs();
            if (Busy)
            {
                if (harvesting && CurrentField != null && CurrentField.Stage != FieldStage.Ripe) EndHarvest();
                return;
            }
            Dispatch();
        }

        void Dispatch()
        {
            if (WorkTime && fields != null)
            {
                foreach (var f in fields)
                {
                    if (!MayWorkOn(f) || !f.Needs(FieldOp.Harvest)) continue;
                    var claimed = f.ClaimedBy(FieldOp.Harvest);
                    if (claimed != null && claimed != this) continue;
                    f.TryClaim(FieldOp.Harvest, this);
                    CurrentField = f;
                    if (Bunker01 >= 0.9f) GoUnload();
                    else GoHarvest();
                    return;
                }
            }
            if (BunkerTons > 0.05f && CurrentField != null)
            {
                GoUnload();
                return;
            }
            if (!Parked)
            {
                CurrentField = null;
                Enqueue(RouteHome(), roadSpeed, "Возвращается на машинный двор", FieldOp.Drive, () => ParkNow("Стоит на машинном дворе"));
            }
        }

        float Width => headerWidth * 0.95f;
        const float Lead = 7f;

        void GoHarvest()
        {
            var f = CurrentField;
            jobRows = 0;
            RefuelIfLow();
            int row = NextRow(f, FieldOp.Harvest, Width);
            if (row < 0)
            {
                f.AdvanceStage();
                EndHarvest();
                return;
            }
            northbound = true;
            FieldMath.RowLine(f.Plot, row, Width, f.stepSign, Lead, out var start, out var end);
            if (start.z > end.z) start = end;
            var route = FieldCycle.At(Vehicle.RearAxle, 14f) == f ? new List<Vector3> { start } : Concat(RouteTo(f.gate), GateToRow(f, start));
            Enqueue(route, roadSpeed, $"Едет убирать: {f.displayName}", FieldOp.Harvest, () => BeginRow(row));
        }

        void BeginRow(int row)
        {
            var f = CurrentField;
            if (f == null || !f.Needs(FieldOp.Harvest))
            {
                EndHarvest();
                return;
            }
            FieldMath.RowLine(f.Plot, row, Width, f.stepSign, Lead, out var a, out var b);
            if ((b.z > a.z) != northbound) (a, b) = (b, a);
            harvesting = true;
            int n = FieldMath.RowCount(f.Plot.width, Width);
            Enqueue(new List<Vector3> { a, b }, harvestSpeed, $"Уборка: {f.displayName}, загон {row + 1}/{n}", FieldOp.Harvest, () => RowDone(row));
        }

        void RowDone(int row)
        {
            var f = CurrentField;
            if (f == null || !f.Needs(FieldOp.Harvest))
            {
                EndHarvest();
                return;
            }
            int next = NextRow(f, FieldOp.Harvest, Width);
            if (next < 0 || f.DemoShortcut(++jobRows))
            {
                // Конец поля или демо (остаток засчитывается сразу на ток); бункер — отвозчику (EndHarvest → выгрузка).
                f.CompleteOperation(FieldOp.Harvest);
                EndHarvest();
                return;
            }
            RefuelIfLow();
            if (Bunker01 >= 0.85f || !MayWorkOn(f))
            {
                harvesting = false;
                GoUnload();
                return;
            }
            FieldMath.RowLine(f.Plot, row, Width, f.stepSign, Lead, out var a, out var b);
            if ((b.z > a.z) != northbound) (a, b) = (b, a);
            FieldMath.RowLine(f.Plot, next, Width, f.stepSign, Lead, out var c, out _);
            Vector3 dir = (b - a).normalized;
            Vector3 side = new(c.x - b.x, 0f, 0f);
            var turn = new List<Vector3>();
            if (side.sqrMagnitude < 0.01f) turn.Add(b + dir * 2f);
            else VehicleMath.OmegaTurn(b, dir, side.normalized, side.magnitude, turnRadius, turn);
            northbound = !northbound;
            harvesting = false;
            Enqueue(turn, fieldSpeed, "Разворачивается на краю поля", FieldOp.Harvest, () => BeginRow(next));
        }

        void EndHarvest()
        {
            harvesting = false;
            ClearLegs();
            Vehicle.Stop();
            if (CurrentField != null) CurrentField.Release(this);
            if (BunkerTons > 0.05f) GoUnload();
        }

        /// <summary>Встать в позу выгрузки на краю поля (вдоль поворотной полосы) и ждать отвозчика.</summary>
        void GoUnload()
        {
            var f = CurrentField;
            if (f == null) return;
            Vector3 dir = Quaternion.Euler(0f, f.unloadYaw, 0f) * Vector3.forward;
            var path = new List<Vector3>();
            Vector3 p = Vehicle.RearAxle;
            if (FieldCycle.At(p, 14f) == f && p.z > f.plotMin.y - 6f) path.Add(new Vector3(p.x, 0f, f.plotMin.y - 9f));
            path.Add(f.unloadPoint - dir * 16f);
            path.Add(f.unloadPoint);
            Enqueue(path, fieldSpeed, $"Едет на выгрузку: бункер {BunkerTons:0.0} т", FieldOp.Harvest, () =>
            {
                WaitingForHauler = true;
                waitTimer = 0f;
                Vehicle.Status = $"Ждёт отвозчика (бункер {BunkerTons:0.0} т)";
            });
        }

        /// <summary>Отвозчик встал под шнек. false — комбайн не ждёт.</summary>
        public bool BeginUnload(FieldTractor t)
        {
            if (!WaitingForHauler || t == null || t.Cart == null) return false;
            hauler = t;
            return true;
        }

        public bool UnloadingTo(FieldTractor t) => hauler == t && WaitingForHauler;

        public void ReleaseHauler(FieldTractor t)
        {
            if (hauler == t) hauler = null;
        }

        void UpdateUnload(float dt)
        {
            if (hauler == null)
            {
                waitTimer += dt;
                bool anyHauler = false;
                foreach (var m in FieldTelemetry.Machines) if (m is FieldTractor ft && ft.IsHauler) anyHauler = true;
                if (waitTimer > haulerTimeout || !anyHauler || BunkerTons <= 0.05f)
                {
                    // Пустой бункер (всё уже выгружено) — просто закончить ожидание, без записи в журнал.
                    FarmStock.GrainTons += BunkerTons;
                    if (BunkerTons > 0.05f)
                        EventLog.Add($"{DisplayName}: отвозчика нет — {BunkerTons:0.0} т увезено машиной со стороны", transform.position, transform);
                    SetBunker(0f);
                    FinishUnload();
                }
                return;
            }
            if (AugerOut01 < 0.95f) return;
            var cart = hauler.Cart;
            float tons = cart.AddGrain(Mathf.Min(BunkerTons, unloadRate * dt));
            SetBunker(BunkerTons - tons);
            Vehicle.Status = $"Выгружает зерно в прицеп: {cart.Tons:0.00} т";
            if (BunkerTons <= 0.001f || cart.Fill01 >= 0.999f)
            {
                EventLog.Add($"{DisplayName}: выгрузил в прицеп, в кузове {cart.Tons:0.00} т", transform.position, transform);
                hauler = null;
                if (BunkerTons <= 0.001f) FinishUnload();
                else waitTimer = 0f;
            }
        }

        void FinishUnload()
        {
            WaitingForHauler = false;
            hauler = null;
            Vehicle.Status = "Складывает шнек";
        }

        // ---------- Цифровой двойник ----------

        protected override bool AcceptRoute(Vector3[] points, FieldOp op)
        {
            if (op != FieldOp.Drive && op != FieldOp.Harvest) return false;
            twinPoints = points;
            twinOp = op;
            twinPending = true;
            return true;
        }

        void StartTwin()
        {
            twinPending = false;
            foreach (var f in FieldCycle.All) f.Release(this);
            harvesting = twinWorking = false;
            if (WaitingForHauler) FinishUnload();
            ClearLegs();
            Vehicle.Stop();
            var pts = FieldMath.SmoothSnake(twinPoints, turnRadius);
            if (pts.Count == 0) return;
            if (twinOp == FieldOp.Harvest)
            {
                CurrentField = FieldCycle.At(pts[0], 20f);
                Enqueue(RouteTo(pts[0]), roadSpeed, "Двойник: едет к началу маршрута уборки", FieldOp.Drive, () =>
                {
                    twinWorking = true;
                    Enqueue(pts, harvestSpeed, "Двойник: уборка по маршруту", FieldOp.Harvest, TwinDone);
                });
                return;
            }
            var route = RouteTo(pts[0]);
            route.AddRange(pts);
            Enqueue(route, roadSpeed, "Двойник: едет по маршруту", FieldOp.Drive, TwinDone);
        }

        void TwinDone()
        {
            twinWorking = false;
            TwinActive = false;
            EventLog.Add($"{DisplayName}: маршрут двойника выполнен", transform.position, transform);
            if (BunkerTons > 0.05f && CurrentField != null) GoUnload();
        }
    }
}
