using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Life;

namespace Village.Field
{
    /// <summary>
    /// ИИ-тракторист полевых работ. Два режима:
    /// • с орудиями (МТЗ-82 «mtz-1», К-700 «k700-1»): смотрит, какая операция нужна полям (FieldCycle.NeededOp),
    ///   берёт свою заявку, едет на машинный двор за орудием (подъезд по полосе, задний ход по дуге к точке
    ///   сцепки, сцепка ToolHitch), по дорогам — на поле, работает челноком (ряд вдоль Z, «омега» на краю,
    ///   орудие опускается с упреждением lead = v·t_гидр перед кромкой и поднимается за ней), сделав операцию —
    ///   отвозит орудие на место; в конце смены — домой под навес, бак заправляется;
    /// • отвозчик с прицепом (МТЗ-82 №2 «mtz-2» + 2ПТС-4): ждёт комбайн у поля, по запросу встаёт рядом так,
    ///   чтобы кузов оказался под выгрузным шнеком, принимает зерно, везёт на ток, опрокидывает кузов —
    ///   зерно идёт в FarmStock.GrainTons.
    /// Маршрут из цифрового двойника (TwinBridge) прерывает расписание: при необходимости меняется орудие, машина
    /// едет по дорогам к первой точке и проходит маршрут (рабочий — с опущенным орудием), затем возвращается к плану.
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(ToolHitch))]
    public sealed partial class FieldTractor : FieldMachine
    {
        static readonly ProfilerMarker Marker = new("Field.Tractor");

        [Header("Машинный двор")]
        [Tooltip("От выезда со двора (yardJoin) до начала полосы подъезда к орудиям.")]
        public Vector3[] yardIn;
        public float yardSpeed = 3f;

        [Header("Отвозка зерна (если есть прицеп)")]
        public GrainCart cart;
        [Tooltip("Подъезд к месту выгрузки на току (последняя точка — где опрокидывать кузов).")]
        public Vector3[] dumpApproach;
        public float haulSpeed = 6f;

        public ToolHitch Hitch { get; private set; }
        public FieldImplement Implement => Hitch != null ? Hitch.Attached : null;
        public bool IsHauler => cart != null;
        public override string ImplementName => Implement != null ? Implement.displayName : "";
        public override float LoadTons => cart != null ? cart.Tons : 0f;
        protected override float SavedTons
        {
            get => cart != null ? cart.Tons : 0f;
            set { if (cart != null) cart.SetTons(value); }
        }

        // Работа
        FieldOp jobOp;
        bool working, northbound, waitLower, dumping;
        int jobRows;   // проходов в текущей работе (для сокращённого демо)
        int coupleTries;
        // Двойник
        bool twinPending, twinWorking;
        Vector3[] twinPoints;
        FieldOp twinOp;
        // Отвозка
        CombineHarvester servingCombine;
        bool atWait, loading;
        float dumpedTons;

        protected override void Awake()
        {
            base.Awake();
            Hitch = GetComponent<ToolHitch>();
        }

        void Start()
        {
            Vehicle.Teleport(parkPoint, parkYaw);
            if (cart != null) AttachCartInPlace();
            ParkNow(IsHauler ? "Стоит с прицепом на машинном дворе" : "Стоит под навесом");
        }

        /// <summary>Прицеп отвозчика всегда на серьге: ставим его ровно за трактором и сцепляем.</summary>
        void AttachCartInPlace()
        {
            var imp = cart.Implement;
            if (imp == null || Hitch.drawbar == null) return;
            if (Hitch.Attached == imp) return;
            if (Hitch.Attached != null) Hitch.Detach();
            var rot = transform.rotation;
            Vector3 pos = Hitch.drawbar.position - rot * imp.HitchLocal;
            imp.transform.SetPositionAndRotation(pos, rot);
            imp.Body.position = pos;
            imp.Body.rotation = rot;
            Hitch.Attach(imp, true);
        }

        protected override void OnRestorePark()
        {
            if (cart != null) AttachCartInPlace();
            else
            {
                foreach (var imp in FieldImplement.All)
                    if (imp.tractorId == machineId) imp.ParkAtHome();
            }
        }

        protected override void OnGoHome()
        {
            working = twinWorking = false;
            foreach (var f in FieldCycle.All) f.Release(this);
            Dispatch();
        }

        protected override bool CanFinishLeg()
        {
            if (Hitch.Snapping) return false;
            if (waitLower && Hitch.Lowered01 < 0.99f) return false;
            if (loading && servingCombine != null && servingCombine.UnloadingTo(this)) return false;
            if (dumping) return false;
            return true;
        }

        void Update()
        {
            using (Marker.Auto())
            {
                UpdateImplement();
                if (dumping) UpdateDump();
                logicTimer -= Time.deltaTime;
                if (logicTimer > 0f) return;
                logicTimer = 0.25f;
                Think();
            }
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
                if (working && CurrentField != null && !CurrentField.Needs(jobOp) && !twinWorking) FinishWork("операция закончена");
                return;
            }
            Dispatch();
        }

        /// <summary>Гидравлика: опускать только в рабочей зоне участка (или на рабочем маршруте двойника).</summary>
        void UpdateImplement()
        {
            var imp = Implement;
            if (imp == null || cart != null) return;
            bool lower = waitLower;
            if (twinWorking) lower = imp.op != FieldOp.Haul;
            else if (working && CurrentField != null && imp.workPoint != null)
                lower = InWorkZone(CurrentField, imp.workPoint.position, northbound, Mathf.Max(1.5f, Vehicle.Speed * imp.liftTime));
            Hitch.WantLowered = lower;
            Vehicle.ExtraLoad = imp.Lowered01 > 0.9f && Vehicle.Speed > 0.3f ? imp.load : 0.15f;
        }

        // ---------- Выбор работы ----------

        static bool IsToolOp(FieldOp op) => op is FieldOp.Plough or FieldOp.Cultivate or FieldOp.Sow or FieldOp.Spray;

        FieldImplement MyImplement(FieldOp op, bool preferredOnly)
        {
            FieldImplement best = null;
            foreach (var imp in FieldImplement.All)
            {
                if (imp.tractorId != machineId || imp.op != op) continue;
                if (imp.Hitch != null && imp.Hitch != Hitch) continue;
                if (preferredOnly && !imp.preferred) continue;
                if (best == null || imp.workWidth > best.workWidth) best = imp;
            }
            return best;
        }

        /// <summary>Есть ли другой трактор с основным (preferred) орудием для op.</summary>
        bool SomeoneElsePrefers(FieldOp op)
        {
            foreach (var imp in FieldImplement.All)
                if (imp.op == op && imp.preferred && imp.tractorId != machineId && FieldTelemetry.FindMachine(imp.tractorId) != null) return true;
            return false;
        }

        bool FindJob(out FieldCycle field, out FieldOp op, out FieldImplement imp)
        {
            field = null;
            op = FieldOp.None;
            imp = null;
            if (fields == null) return false;
            foreach (var f in fields)
            {
                if (!MayWorkOn(f)) continue;
                var need = f.NeededOp;
                if (!IsToolOp(need)) continue;
                float waited = f.WaitingHours(need);
                var claimed = f.ClaimedBy(need);
                if (claimed != null && claimed != this) continue;
                var candidate = MyImplement(need, false);
                if (candidate == null) continue;
                // Запасное орудие (узкий плуг МТЗ) берём, только если основной агрегат не приехал за 2 ч (в демо — 0,3 ч).
                if (!candidate.preferred && claimed != this && SomeoneElsePrefers(need) && waited < (f.DemoActive ? 0.3f : 2f)) continue;
                field = f;
                op = need;
                imp = candidate;
                return true;
            }
            return false;
        }

        void Dispatch()
        {
            if (IsHauler)
            {
                DispatchHaul();
                return;
            }
            var attached = Implement;
            if (WorkTime && FindJob(out var f, out var op, out var need))
            {
                f.TryClaim(op, this);
                CurrentField = f;
                jobOp = op;
                if (attached == need) GoWork();
                else
                {
                    if (attached != null) DropLegs(attached);
                    PickUpLegs(need);
                }
                return;
            }
            if (attached != null)
            {
                DropLegs(attached);
                return;
            }
            if (!Parked)
            {
                Enqueue(RouteHome(), roadSpeed, "Возвращается на машинный двор", FieldOp.Drive, () => ParkNow("Стоит под навесом"));
                CurrentField = null;
            }
        }

        // ---------- Сцепка на машинном дворе ----------

        bool NearYardJoin => (FieldMath.Flat(Vehicle.RearAxle) - FieldMath.Flat(yardJoin)).sqrMagnitude < 64f;

        List<Vector3> RouteToYardLane()
        {
            List<Vector3> pts;
            if (Parked) pts = Concat(parkExit);
            else if (NearYardJoin) pts = new List<Vector3>();
            else pts = RouteTo(yardJoin);
            if (yardIn != null) pts.AddRange(yardIn);
            return pts;
        }

        void PickUpLegs(FieldImplement imp)
        {
            coupleTries = 0;
            Enqueue(Concat(RouteToYardLane(), imp.approachPath), roadSpeed, $"Едет за орудием: {imp.displayName}", FieldOp.Drive);
            Enqueue(Concat(imp.reversePath), yardSpeed, "Сдаёт задом к орудию", FieldOp.Drive, () => Couple(imp), true);
        }

        void Couple(FieldImplement imp)
        {
            Vehicle.Refuel();   // заправка у мастерской, пока цепляем орудие
            if (Hitch.CanAttach(imp, out float d, out float a)) Hitch.Attach(imp);
            else if (coupleTries < 1 && d < 4f && a < 45f && imp.reversePath != null && imp.reversePath.Length > 1)
            {
                // Промахнулись: отъехать вперёд по своей же дуге на ~8 м и сдать ещё раз.
                coupleTries++;
                FieldTelemetry.HitchRetries++;
                var back = new List<Vector3>(imp.reversePath);
                back.Reverse();   // P → E
                var forward = new List<Vector3>();
                float len = 0f;
                for (int i = 1; i < back.Count && len < 8f; i++)
                {
                    len += Vector3.Distance(back[i - 1], back[i]);
                    forward.Add(back[i]);
                }
                var again = new List<Vector3>(forward);
                again.Reverse();
                again.Add(back[0]);
                Enqueue(forward, yardSpeed, "Поправляется для сцепки", FieldOp.Drive);
                Enqueue(again, yardSpeed, "Сдаёт задом к орудию", FieldOp.Drive, () => Couple(imp), true);
                return;
            }
            else
            {
                // Страховка: подтянуть орудие (видно как короткий «рывок»), чтобы никто не застрял во дворе.
                FieldTelemetry.HitchRetries++;
                if (!Hitch.Attach(imp, true)) return;
            }
            Vehicle.Status = $"Сцепка: {imp.displayName}";
            EnqueueAction(null);   // ждём, пока орудие дотянется (CanFinishLeg)
            Enqueue(Concat(imp.departPath), yardSpeed, $"Выезжает с орудием: {imp.displayName}", FieldOp.Drive);
        }

        void DropLegs(FieldImplement imp)
        {
            working = false;
            Enqueue(Concat(RouteToYardLane(), imp.approachPath), roadSpeed, $"Везёт на место: {imp.displayName}", FieldOp.Drive);
            Enqueue(Concat(imp.reversePath), yardSpeed, "Ставит орудие на стоянку", FieldOp.Drive, () => waitLower = true, true);
            EnqueueAction(() =>
            {
                waitLower = false;
                Hitch.Detach();
                Vehicle.Status = $"Отцепил {imp.displayName}";
                Enqueue(Concat(imp.departPath), yardSpeed, "Отъезжает от орудия", FieldOp.Drive);
            });
        }

        // ---------- Работа в поле ----------

        void GoWork()
        {
            var f = CurrentField;
            var imp = Implement;
            jobRows = 0;
            RefuelIfLow();
            int row = NextRow(f, jobOp, imp.workWidth);
            if (row < 0)
            {
                f.AdvanceStage();   // остались огрехи меньше ряда — дорабатываются «вручную»
                FinishWork("огрехи доделаны");
                return;
            }
            northbound = true;
            FieldMath.RowLine(f.Plot, row, imp.workWidth, f.stepSign, RowLead, out var start, out _);
            if (start.z > f.Plot.center.y) FieldMath.RowLine(f.Plot, row, imp.workWidth, f.stepSign, RowLead, out _, out start);
            var route = FieldCycle.At(Vehicle.RearAxle, 14f) == f ? new List<Vector3> { start } : Concat(RouteTo(f.gate), GateToRow(f, start));
            Enqueue(route, roadSpeed, $"Едет на {f.displayName}: {FieldNames.Op(jobOp)}", FieldOp.Drive, () => BeginRow(row));
        }

        float RowLead => 6f;

        void BeginRow(int row)
        {
            var f = CurrentField;
            var imp = Implement;
            if (f == null || imp == null || !f.Needs(jobOp))
            {
                FinishWork("операция закончена");
                return;
            }
            FieldMath.RowLine(f.Plot, row, imp.workWidth, f.stepSign, RowLead, out var a, out var b);
            if ((b.z > a.z) != northbound) (a, b) = (b, a);
            working = true;
            int n = FieldMath.RowCount(f.Plot.width, imp.workWidth);
            Enqueue(new List<Vector3> { a, b }, imp.workSpeed, $"{Capital(FieldNames.Op(jobOp))}: {f.displayName}, ряд {row + 1}/{n}", jobOp, () => RowDone(row));
        }

        static string Capital(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1);

        void RowDone(int row)
        {
            var f = CurrentField;
            var imp = Implement;
            if (f == null || imp == null || !f.Needs(jobOp))
            {
                FinishWork("операция закончена");
                return;
            }
            if (!MayWorkOn(f))
            {
                FinishWork(DemoRunning ? "демо на другом поле" : "конец смены");
                return;
            }
            RefuelIfLow();
            if (f.DemoShortcut(++jobRows))
            {
                f.CompleteOperation(jobOp);
                FinishWork($"демо: {f.demoRows} проходов вживую, остаток поля засчитан");
                return;
            }
            int next = NextRow(f, jobOp, imp.workWidth);
            if (next < 0)
            {
                f.AdvanceStage();
                FinishWork("огрехи доделаны");
                return;
            }
            FieldMath.RowLine(f.Plot, row, imp.workWidth, f.stepSign, RowLead, out var a, out var b);
            if ((b.z > a.z) != northbound) (a, b) = (b, a);
            FieldMath.RowLine(f.Plot, next, imp.workWidth, f.stepSign, RowLead, out var c, out _);
            Vector3 dir = (b - a).normalized;
            Vector3 side = new Vector3(c.x - b.x, 0f, 0f);
            var turn = new List<Vector3>();
            if (side.sqrMagnitude < 0.01f) turn.Add(b + dir * 2f);
            else VehicleMath.OmegaTurn(b, dir, side.normalized, side.magnitude, turnRadius, turn);
            northbound = !northbound;
            working = false;
            Enqueue(turn, fieldSpeed, "Разворачивается на краю поля", FieldOp.Drive, () => BeginRow(next));
        }

        void FinishWork(string why)
        {
            if (CurrentField != null)
            {
                CurrentField.Release(this);
                if (why == "конец смены")
                    EventLog.Add($"{DisplayName}: {CurrentField.displayName} — {FieldNames.Op(jobOp)} {CurrentField.Progress01 * 100f:0} %, до завтра", transform.position, transform);
            }
            working = false;
            Hitch.WantLowered = false;
            ClearLegs();
            Vehicle.Stop();
            Vehicle.Status = $"Закончил: {why}";
        }

        // ---------- Цифровой двойник ----------

        protected override bool AcceptRoute(Vector3[] points, FieldOp op)
        {
            if (IsHauler)
            {
                if (op != FieldOp.Drive && op != FieldOp.Haul) return false;
            }
            else if (IsToolOp(op))
            {
                if (MyImplement(op, false) == null) return false;
            }
            else if (op != FieldOp.Drive) return false;
            twinPoints = points;
            twinOp = op;
            twinPending = true;
            return true;
        }

        void StartTwin()
        {
            twinPending = false;
            foreach (var f in FieldCycle.All) f.Release(this);
            working = twinWorking = false;
            loading = atWait = false;
            ClearLegs();
            Vehicle.Stop();
            var pts = FieldMath.SmoothSnake(twinPoints, turnRadius);
            if (pts.Count == 0) return;
            if (IsToolOp(twinOp))
            {
                var need = MyImplement(twinOp, false);
                var attached = Implement;
                if (attached != need)
                {
                    if (attached != null) DropLegs(attached);
                    PickUpLegs(need);
                }
                EnqueueAction(() =>
                {
                    CurrentField = FieldCycle.At(pts[0], 20f);
                    Enqueue(RouteTo(pts[0]), roadSpeed, $"Двойник: едет к началу маршрута ({FieldNames.Op(twinOp)})", FieldOp.Drive, () =>
                    {
                        twinWorking = true;
                        Enqueue(pts, Implement != null ? Implement.workSpeed : fieldSpeed, $"Двойник: {FieldNames.Op(twinOp)} по маршруту", twinOp, TwinDone);
                    });
                });
                return;
            }
            var route = RouteTo(pts[0]);
            route.AddRange(pts);
            Enqueue(route, IsHauler ? haulSpeed : roadSpeed, "Двойник: едет по маршруту", FieldOp.Drive, TwinDone);
        }

        void TwinDone()
        {
            twinWorking = false;
            TwinActive = false;
            Hitch.WantLowered = false;
            EventLog.Add($"{DisplayName}: маршрут двойника выполнен", transform.position, transform);
        }

        // ---------- Отвозка зерна ----------

        CombineHarvester CombineToServe()
        {
            foreach (var c in CombineHarvester.All)
            {
                if (c == null || !c.NeedsHauler) continue;
                if (fields == null || fields.Length == 0 || System.Array.IndexOf(fields, c.CurrentField) >= 0) return c;
            }
            return null;
        }

        void DispatchHaul()
        {
            if (loading)
            {
                loading = false;
                if (servingCombine != null) servingCombine.ReleaseHauler(this);
            }
            var c = CombineToServe();
            bool full = cart.Fill01 >= 0.6f;
            if (cart.Tons > 0.05f && (c == null || full || !WorkTime))
            {
                GoDump();
                return;
            }
            if (c != null && WorkTime)
            {
                var f = c.CurrentField;
                CurrentField = f;
                if (servingCombine != c || !atWait)
                {
                    servingCombine = c;
                    atWait = false;
                    Enqueue(RouteTo(f.haulWaitPoint), haulSpeed, $"Едет к комбайну: {f.displayName}", FieldOp.Haul, () => atWait = true);
                    return;
                }
                if (c.WaitingForHauler)
                {
                    atWait = false;
                    ApproachCombine(c);
                    return;
                }
                Vehicle.Status = $"Ждёт комбайн у поля «{f.displayName}» (бункер {c.BunkerTons:0.0} т)";
                Task = FieldOp.Haul;
                return;
            }
            servingCombine = null;
            atWait = false;
            if (!Parked)
                Enqueue(RouteHome(), haulSpeed, "Возвращается на машинный двор", FieldOp.Drive, () => ParkNow("Стоит с прицепом на машинном дворе"));
        }

        /// <summary>
        /// Встать бортом к комбайну: центр кузова под концом шнека. Задняя ось трактора T = S + f·(c + l), где S —
        /// проекция носика шнека на землю, f — курс комбайна, c — от задней оси до серьги, l — от серьги до центра кузова.
        /// Подъезд — по прямой вдоль курса комбайна с 18 м.
        /// </summary>
        void ApproachCombine(CombineHarvester c)
        {
            var imp = cart.Implement;
            Vector3 f = FieldMath.Flat(c.transform.forward).normalized;
            float hitchOffset = Vector3.Dot(Vehicle.RearAxle - FieldMath.Flat(Hitch.drawbar.position), FieldMath.Flat(transform.forward).normalized);
            float bed = cart.grainLoad != null
                ? Vector3.Distance(FieldMath.Flat(imp.hitchPoint.position), FieldMath.Flat(cart.grainLoad.position))
                : 3.2f;
            Vector3 t = FieldMath.Flat(c.SpoutPoint) + f * (Mathf.Abs(hitchOffset) + bed);
            var f0 = c.CurrentField;
            var path = new List<Vector3>();
            if (f0 != null && (FieldMath.Flat(Vehicle.RearAxle) - FieldMath.Flat(f0.haulWaitPoint)).sqrMagnitude < 100f)
                path.Add(new Vector3(f0.haulWaitPoint.x, 0f, f0.gate.z - 3f));
            path.Add(t - f * 18f);
            path.Add(t - f * 8f);
            path.Add(t);
            Enqueue(path, 2.5f, "Подъезжает под выгрузной шнек", FieldOp.Haul, () =>
            {
                loading = c.BeginUnload(this);
                Vehicle.Status = "Принимает зерно от комбайна";
            });
            EnqueueAction(() =>
            {
                loading = false;
                c.ReleaseHauler(this);
                Vehicle.Status = $"В прицепе {cart.Tons:0.00} т";
            });
        }

        public GrainCart Cart => cart;

        void GoDump()
        {
            if (dumpApproach == null || dumpApproach.Length == 0)
            {
                FarmStock.GrainTons += cart.Tons;
                cart.SetTons(0f);
                return;
            }
            var route = RouteTo(dumpApproach[0]);
            for (int i = 1; i < dumpApproach.Length; i++) route.Add(dumpApproach[i]);
            Enqueue(route, haulSpeed, $"Везёт зерно на ток ({cart.Tons:0.0} т)", FieldOp.Haul, () =>
            {
                dumping = true;
                dumpedTons = 0f;
                cart.Tip(true);
                Vehicle.Status = "Опрокидывает кузов на току";
            });
            EnqueueAction(null);   // ждём, пока высыплется (CanFinishLeg: dumping)
        }

        void UpdateDump()
        {
            float t = cart.Discharge(Time.deltaTime);
            if (t > 0f)
            {
                FarmStock.GrainTons += t;
                dumpedTons += t;
            }
            if (cart.Tons <= 0.001f && cart.Tipping)
            {
                cart.Tip(false);
                EventLog.Add($"{DisplayName}: на ток засыпано {dumpedTons:0.00} т зерна", transform.position, transform);
            }
            if (!cart.Tipping && cart.Tilt01 < 0.02f) dumping = false;
        }
    }
}
