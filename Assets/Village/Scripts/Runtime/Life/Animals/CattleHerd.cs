using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Молочное стадо фермы: 30 коров, 10 телят, бык. Расписание коров (с запасом на то, что 400 м прогона идут
    /// игровые часы): с 4:00 — из загона на доильную площадку у коровника, к 5:00 утренняя дойка; с 6:00 — выгон по прогону
    /// (вдоль западного проезда) на луг, пастьба, в полдень лёжа жуют жвачку; с 14:30 — обратно, вечерняя дойка;
    /// с 21:00 — ночь в выгульном загоне. Выходят цепочкой (у каждой коровы своё запаздывание), идущие сзади
    /// притормаживают перед идущими впереди, а перекрытия тел разводятся — сквозь друг друга не проходят.
    /// Телята — на площадке у телятника, бык — в своём загоне. Испуг от Ан-2 и техники — разбегаются в пределах области.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class CattleHerd : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.Animals.Cattle");

        public static CattleHerd Instance { get; private set; }

        [Header("Животные")]
        public Cattle[] cows = new Cattle[0];
        public Cattle[] calves = new Cattle[0];
        public Cattle bull;

        [Header("Ферма (мировые координаты)")]
        public FlockZone penZone;
        public Vector3 penGateIn, penGateOut;
        public Vector3[] penSpots = new Vector3[0];
        [Tooltip("Доильная площадка: места в ряд у стены коровника.")]
        public Vector3[] slots = new Vector3[0];
        public float slotYaw;
        [Tooltip("Проход вдоль ряда мест (z), по нему коровы подходят к своему месту.")]
        public float slotWalkway;
        [Tooltip("Прогон от фермы до луга: точки по дорогам в обход дворов.")]
        public Vector3[] meadowRoute = new Vector3[0];
        public float routeHalfWidth = 1.5f;
        public FlockZone meadowZone, calfZone, bullZone;

        [Header("Расписание, часы")]
        public float morningMilking = 4f;
        public float toMeadow = 6f;
        public float fromMeadow = 14.5f;
        public float toPen = 21f;
        [Tooltip("Запаздывание каждой следующей коровы, игровых часов (цепочка на прогоне).")]
        public float stagger = 0.035f;

        readonly List<Vector3> plan = new();
        Cattle[] all;
        Cattle[] slotOwner;
        Vector3 anchor;
        Unity.Mathematics.Random random;
        int frame;
        bool departedLogged, returnLogged;
        float anchorTimer;

        public int OnMeadow { get; private set; }
        public int InPen { get; private set; }
        public int AtMilking { get; private set; }
        public int OnRoute { get; private set; }

        void Awake()
        {
            Instance = this;
            random = new Unity.Mathematics.Random(9173u);
            var list = new List<Cattle>(cows);
            list.AddRange(calves);
            if (bull != null) list.Add(bull);
            all = list.ToArray();
            for (int i = 0; i < all.Length; i++) all[i].index = i;
            slotOwner = new Cattle[slots.Length];
            anchor = new Vector3(meadowZone.center.x, 0f, meadowZone.center.y);
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        void Start() => SpawnByState();

        /// <summary>Спавн по состоянию: где корова должна быть в текущий час, там она и стоит (старт и загрузка сохранения).</summary>
        void SpawnByState()
        {
            for (int i = 0; i < cows.Length; i++)
            {
                var c = cows[i];
                c.lag = i * stagger;
                var place = Desired(c);
                c.spot = i % Mathf.Max(1, penSpots.Length);
                switch (place)
                {
                    case Cattle.Place.Meadow:
                        Put(c, FreePoint(i, () => MeadowPoint(14f)), random.NextFloat(0f, 360f));
                        c.timer = random.NextFloat(0f, 30f);
                        break;
                    case Cattle.Place.Slots:
                        c.slot = ReserveSlot(c);
                        Put(c, c.slot >= 0 ? slots[c.slot] : penGateOut, slotYaw);
                        break;
                    default:
                        Put(c, penSpots.Length > 0 ? penSpots[c.spot] : penGateIn, random.NextFloat(0f, 360f));
                        c.resting = true;
                        break;
                }
                c.CurrentPlace = c.Destination = place;
            }
            foreach (var c in calves) Put(c, AreaPoint(calfZone, 1f), random.NextFloat(0f, 360f));
            if (bull != null) Put(bull, AreaPoint(bullZone, 1.5f), random.NextFloat(0f, 360f));
            foreach (var c in calves) c.CurrentPlace = c.Destination = Cattle.Place.Area;
            if (bull != null) bull.CurrentPlace = bull.Destination = Cattle.Place.Area;
        }

        /// <summary>Точка спавна не ближе 3 м к уже поставленным коровам (выборка с отбраковкой, до 20 попыток).</summary>
        Vector3 FreePoint(int placed, System.Func<Vector3> sample)
        {
            Vector3 p = sample();
            for (int attempt = 0; attempt < 20; attempt++)
            {
                bool free = true;
                for (int k = 0; k < placed && free; k++)
                {
                    Vector3 d = cows[k].transform.position - p;
                    d.y = 0f;
                    free = d.sqrMagnitude > 9f;
                }
                if (free) break;
                p = sample();
            }
            return p;
        }

        void Put(Cattle c, Vector3 p, float yaw)
        {
            p.y = AnimalWorld.GroundHeight(p);
            c.heading = yaw;
            c.transform.SetPositionAndRotation(p, Quaternion.Euler(0f, yaw, 0f));
        }

        // ---------- Расписание ----------

        /// <summary>Где корова должна быть сейчас: час сдвигается на её запаздывание (цепочка), окна — по расписанию.</summary>
        Cattle.Place Desired(Cattle c)
        {
            float h = Mathf.Repeat(GameClock.Hour - c.lag, 24f);
            if (h >= morningMilking && h < toMeadow) return Cattle.Place.Slots;
            if (h >= toMeadow && h < fromMeadow) return Cattle.Place.Meadow;
            if (h >= fromMeadow && h < toPen) return Cattle.Place.Slots;
            return Cattle.Place.Pen;
        }

        /// <summary>Свободное место дойки, самое дальнее от прохода (первые пришедшие встают в дальний конец ряда).</summary>
        int ReserveSlot(Cattle c)
        {
            int best = -1;
            for (int s = 0; s < slots.Length; s++)
                if (slotOwner[s] == null && (best < 0 || slots[s].x > slots[best].x)) best = s;
            if (best >= 0) slotOwner[best] = c;
            return best;
        }

        void FreeSlot(Cattle c)
        {
            if (c.slot >= 0 && c.slot < slotOwner.Length && slotOwner[c.slot] == c) slotOwner[c.slot] = null;
            c.slot = -1;
        }

        /// <summary>Ранг места с запада: уходят с площадки первыми самые западные (ближние к прогону) — никто не идёт сквозь стоящих.</summary>
        int SlotRank(int slot)
        {
            int rank = 0;
            for (int s = 0; s < slots.Length; s++) if (slots[s].x < slots[slot].x) rank++;
            return rank;
        }

        Vector3 Walkway(float x) => new(x, 0f, slotWalkway);

        void AddRoute(bool forward, int index)
        {
            // Боковой сдвиг коровы на прогоне: от −w до +w по номеру, чтобы шли не точно след в след.
            float side = ((index * 7) % 5 - 2) / 2f * routeHalfWidth;
            int n = meadowRoute.Length;
            for (int k = 0; k < n; k++)
            {
                int i = forward ? k : n - 1 - k;
                Vector3 a = meadowRoute[Mathf.Max(0, i - 1)], b = meadowRoute[Mathf.Min(n - 1, i + 1)];
                Vector3 dir = b - a;
                dir.y = 0f;
                Vector3 normal = dir.sqrMagnitude > 1e-4f ? Vector3.Cross(Vector3.up, dir.normalized) : Vector3.zero;
                plan.Add(meadowRoute[i] + normal * side);
            }
        }

        void Depart(Cattle c, Cattle.Place to)
        {
            plan.Clear();
            var from = c.CurrentPlace;
            if (from == Cattle.Place.Pen) { plan.Add(penGateIn); plan.Add(penGateOut); }
            if (from == Cattle.Place.Slots)
            {
                plan.Add(Walkway(c.transform.position.x));
                FreeSlot(c);
            }
            if (from == Cattle.Place.Meadow) AddRoute(false, c.index);

            switch (to)
            {
                case Cattle.Place.Slots:
                    c.slot = ReserveSlot(c);
                    if (c.slot < 0) { to = Cattle.Place.Pen; goto case Cattle.Place.Pen; }
                    plan.Add(Walkway(slots[c.slot].x));
                    plan.Add(slots[c.slot]);
                    break;
                case Cattle.Place.Pen:
                    if (from != Cattle.Place.Pen) { plan.Add(penGateOut); plan.Add(penGateIn); }
                    plan.Add(penSpots.Length > 0 ? penSpots[c.spot] : penGateIn);
                    break;
                case Cattle.Place.Meadow:
                    AddRoute(true, c.index);
                    plan.Add(MeadowPoint(10f));
                    if (!departedLogged && from != Cattle.Place.Meadow)
                    {
                        departedLogged = true;
                        returnLogged = false;
                        EventLog.Add("Стадо пошло на пастбище", c.transform.position, c.transform);
                    }
                    break;
            }
            if (from == Cattle.Place.Meadow && !returnLogged)
            {
                returnLogged = true;
                departedLogged = false;
                EventLog.Add("Стадо возвращается с пастбища", c.transform.position, c.transform);
            }
            c.Go(plan, to, 1f);
            c.resting = false;
        }

        Vector3 MeadowPoint(float radius)
        {
            Vector2 p = new Vector2(anchor.x, anchor.z) + (Vector2)(random.NextFloat2Direction() * radius * Mathf.Sqrt(random.NextFloat()));
            p = meadowZone.Clamp(p, 3f);
            return new Vector3(p.x, 0f, p.y);
        }

        Vector3 AreaPoint(FlockZone zone, float inset)
        {
            Vector2 p = zone.RandomPoint(ref random, inset);
            return new Vector3(p.x, 0f, p.y);
        }

        // ---------- Кадр ----------

        void Update()
        {
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            Tick(dt, GameClock.Instance != null ? GameClock.DeltaHours : dt / 60f, Camera.main);
        }

        /// <summary>Кадр стада: dt — секунды (масштабированные), dtHours — игровые часы за кадр.</summary>
        public void Tick(float dt, float dtHours, Camera cam)
        {
            using (Marker.Auto())
            {
                if (all == null || all.Length == 0) return;
                frame++;

                // Опорная точка стада на лугу медленно бродит — стадо «пасётся, медленно сдвигаясь».
                anchorTimer -= dtHours * 60f;
                if (anchorTimer <= 0f)
                {
                    anchorTimer = 6f;
                    Vector2 a = new Vector2(anchor.x, anchor.z) + (Vector2)(random.NextFloat2Direction() * 3f);
                    a = meadowZone.Clamp(a, 12f);
                    anchor = new Vector3(a.x, 0f, a.y);
                }

                // Решения — раз в 8 кадров на животное, разнесены по кадрам.
                for (int i = frame % 8; i < all.Length; i += 8) Think(all[i], dtHours * 8f);

                Separate();
                Unblock(dt);

                Vector3 eye = cam != null ? cam.transform.position : Vector3.zero;
                int meadow = 0, pen = 0, milking = 0, route = 0;
                foreach (var c in all)
                {
                    bool held = c.smart != null && c.smart.Occupants > 0;      // житель гладит/доит — стоим
                    float pace = c.CurrentPlace == Cattle.Place.Travel && c.Fear > 0.25f ? 1.6f : 1f;   // испуг на прогоне — прибавить шаг
                    float travelled = held ? 0f : c.Move(dt, pace);
                    if (!c.HasRoute && !c.Walking && c.CurrentPlace == Cattle.Place.Slots && c.slot >= 0)
                        travelled += c.TurnTo(slotYaw, dt);
                    var pose = c.HasRoute || c.Walking ? QuadrupedRig.Pose.Stand : c.pose;
                    bool visible = cam == null || (c.transform.position - eye).sqrMagnitude < 150f * 150f;
                    if (c.rig != null) c.rig.Step(travelled, c.speed, pose, dt, visible);
                    if (c.kind == CattleKind.Cow)
                        switch (c.CurrentPlace)
                        {
                            case Cattle.Place.Meadow: meadow++; break;
                            case Cattle.Place.Pen: pen++; break;
                            case Cattle.Place.Slots: milking++; break;
                            case Cattle.Place.Travel: route++; break;
                        }
                }
                OnMeadow = meadow;
                InPen = pen;
                AtMilking = milking;
                OnRoute = route;
            }
        }

        void Think(Cattle c, float dtHours)
        {
            // Потребности: сытость падает за ~16 ч, вода за ~10 ч, отдых за ~18 ч, «дойка» за 12 ч.
            c.needs[0] = Mathf.Clamp(c.needs[0] - dtHours * 100f / 16f + (c.pose == QuadrupedRig.Pose.Graze ? dtHours * 30f : 0f), 0f, 100f);
            c.needs[1] = Mathf.Clamp(c.needs[1] - dtHours * 10f, 0f, 100f);
            c.needs[2] = Mathf.Clamp(c.needs[2] + (c.pose == QuadrupedRig.Pose.Lie ? dtHours * 25f : -dtHours * 100f / 18f), 0f, 100f);
            if (c.kind == CattleKind.Cow) c.needs[3] = Mathf.Clamp(c.needs[3] - dtHours * 100f / 12f, 0f, 100f);
            c.timer -= dtHours * 60f;

            // Испуг: угроза рядом — бежим от неё внутри своей области (на прогоне просто прибавляем шаг).
            Threats.Nearest(c.transform.position, out var from, out float strength);
            c.Fear = Mathf.Max(strength, c.Fear - dtHours * 60f * 0.2f);
            if (strength > 0.25f && c.CurrentPlace != Cattle.Place.Travel && c.CurrentPlace != Cattle.Place.Slots)
            {
                Vector3 away = c.transform.position - from;
                away.y = 0f;
                Vector3 p = c.transform.position + away.normalized * 12f;
                var zone = ZoneOf(c);
                Vector2 q = zone.Clamp(new Vector2(p.x, p.z), 2f);
                c.Walk(new Vector3(q.x, 0f, q.y), c.runSpeed / c.walkSpeed);
                c.pose = QuadrupedRig.Pose.Stand;
                c.StateText = "Испугалась, убегает";
                c.timer = 4f;
                return;
            }

            if (c.kind != CattleKind.Cow)
            {
                Wander(c, ZoneOf(c), c.kind == CattleKind.Calf);
                return;
            }
            if (c.CurrentPlace == Cattle.Place.Travel)
            {
                c.StateText = c.Destination switch
                {
                    Cattle.Place.Meadow => "Идёт на пастбище",
                    Cattle.Place.Slots => "Идёт на дойку",
                    _ => "Идёт в загон",
                };
                return;
            }

            // Ушла ли пора: перерасчёт запаздывания по месту дойки (с площадки первыми уходят западные).
            c.lag = c.CurrentPlace == Cattle.Place.Slots && c.slot >= 0 ? SlotRank(c.slot) * stagger : c.index * stagger;
            var desired = Desired(c);
            if (desired != c.CurrentPlace)
            {
                Depart(c, desired);
                return;
            }

            switch (c.CurrentPlace)
            {
                case Cattle.Place.Slots:
                    c.pose = QuadrupedRig.Pose.Stand;
                    bool milkTime = GameClock.InWindow(morningMilking, toMeadow + 0.5f) || GameClock.InWindow(fromMeadow + 3.5f, toPen + 0.5f);
                    if (milkTime) c.needs[3] = Mathf.Min(100f, c.needs[3] + dtHours * 300f);   // доят ~20 игровых минут
                    c.needs[1] = Mathf.Min(100f, c.needs[1] + dtHours * 200f);                // поилка у коровника
                    c.StateText = milkTime && c.needs[3] < 99f ? "Доится" : "Ждёт на площадке";
                    break;
                case Cattle.Place.Pen:
                    c.needs[1] = Mathf.Min(100f, c.needs[1] + dtHours * 100f);
                    c.needs[0] = Mathf.Min(100f, c.needs[0] + dtHours * 15f);              // сено в кормушках
                    c.pose = QuadrupedRig.Pose.Lie;
                    c.StateText = "Отдыхает в загоне";
                    break;
                case Cattle.Place.Meadow:
                    Graze(c);
                    break;
            }
        }

        FlockZone ZoneOf(Cattle c) => c.kind switch
        {
            CattleKind.Calf => calfZone,
            CattleKind.Bull => bullZone,
            _ => c.CurrentPlace == Cattle.Place.Pen ? penZone : meadowZone,
        };

        /// <summary>Пастьба: щиплет траву 15–40 мин, переходит на несколько метров к стаду, в полдень ложится жевать.</summary>
        void Graze(Cattle c)
        {
            if (c.HasRoute) { c.StateText = "Переходит"; return; }
            if (c.timer > 0f) return;
            bool chew = GameClock.InWindow(11f, 13.5f) ? random.NextFloat() < 0.45f : c.needs[2] < 35f;
            if (c.pose == QuadrupedRig.Pose.Lie && c.needs[2] < 90f && random.NextFloat() < 0.6f)
            {
                c.timer = random.NextFloat(15f, 30f);
                return;
            }
            if (chew)
            {
                c.pose = QuadrupedRig.Pose.Lie;
                c.timer = random.NextFloat(30f, 70f);
                c.StateText = "Лежит, жуёт жвачку";
                return;
            }
            if (c.pose == QuadrupedRig.Pose.Graze && random.NextFloat() < 0.5f)
            {
                Vector3 p = c.transform.position;
                Vector3 toward = anchor - p;
                toward.y = 0f;
                Vector3 step = toward.magnitude > 10f ? toward.normalized * 6f : (Vector3)new Vector3(random.NextFloat(-1f, 1f), 0f, random.NextFloat(-1f, 1f)) * 5f;
                Vector2 q = meadowZone.Clamp(new Vector2(p.x + step.x, p.z + step.z), 3f);
                c.Walk(new Vector3(q.x, 0f, q.y), 0.35f);
                c.pose = QuadrupedRig.Pose.Stand;
                c.StateText = "Пасётся";
                c.timer = 0.5f;
                return;
            }
            c.pose = QuadrupedRig.Pose.Graze;
            c.StateText = "Пасётся";
            c.timer = random.NextFloat(15f, 40f);
        }

        /// <summary>Телята и бык: бродят и пасутся в своей площадке; телята иногда носятся вприпрыжку; ночью лежат.</summary>
        void Wander(Cattle c, FlockZone zone, bool playful)
        {
            if (c.HasRoute || c.timer > 0f) return;
            if (GameClock.IsNight)
            {
                c.pose = QuadrupedRig.Pose.Lie;
                c.StateText = "Спит";
                c.timer = 20f;
                return;
            }
            float r = random.NextFloat();
            if (playful && r < 0.2f)
            {
                c.Walk(AreaPoint(zone, 1f), 1.6f);
                c.pose = QuadrupedRig.Pose.Stand;
                c.StateText = "Носится";
                c.timer = 1f;
            }
            else if (r < 0.55f)
            {
                c.Walk(AreaPoint(zone, 1.5f), 0.4f);
                c.pose = QuadrupedRig.Pose.Stand;
                c.StateText = "Бродит";
                c.timer = 1f;
            }
            else if (r < 0.75f)
            {
                c.pose = QuadrupedRig.Pose.Lie;
                c.StateText = "Лежит";
                c.timer = random.NextFloat(20f, 50f);
            }
            else
            {
                c.pose = QuadrupedRig.Pose.Graze;
                c.StateText = c.kind == CattleKind.Calf ? "Жуёт сено" : "Пасётся";
                c.timer = random.NextFloat(10f, 30f);
            }
        }

        /// <summary>
        /// Разведение тел. Каждое животное — две окружности (перед и зад) радиуса r. Идущий притормаживает, если
        /// на его пути впереди другое животное ближе полутора метров зазора; при встречном уступает меньший номер.
        /// Если тела всё же перекрылись (d &lt; r1 + r2) — расталкиваем обоих на половину перекрытия.
        /// </summary>
        void Separate()
        {
            int n = all.Length;
            for (int i = 0; i < n; i++) all[i].brake = 1f;
            for (int i = 0; i < n; i++)
            {
                var a = all[i];
                a.BodyCircles(out var af, out var ab);
                float rad = a.heading * Mathf.Deg2Rad;
                var fwdA = new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad));
                for (int j = i + 1; j < n; j++)
                {
                    var b = all[j];
                    Vector3 d = b.transform.position - a.transform.position;
                    d.y = 0f;
                    float reach = (a.halfLength + b.halfLength) * 2f + a.Radius + b.Radius;
                    if (d.sqrMagnitude > reach * reach) continue;

                    // Торможение перед идущим впереди.
                    float rb = b.heading * Mathf.Deg2Rad;
                    var fwdB = new Vector3(Mathf.Sin(rb), 0f, Mathf.Cos(rb));
                    // «Впереди» — другое тело на моём пути: проекция на курс > 0, а боковое смещение (векторное
                    // произведение) меньше суммы радиусов. Соседа по стойлу сбоку (1,5 м) это не задевает.
                    float dist = d.magnitude;
                    float clearance = a.Radius + b.Radius + 0.15f;
                    bool bAhead = Vector3.Dot(fwdA, d) > 0f && Mathf.Abs(fwdA.x * d.z - fwdA.z * d.x) < clearance;
                    bool aAhead = Vector3.Dot(fwdB, -d) > 0f && Mathf.Abs(fwdB.x * d.z - fwdB.z * d.x) < clearance;
                    // Полный ход при зазоре ≥ 1,5 м между телами, стоп — при 0,3 м.
                    float bodies = (a.halfLength * a.transform.localScale.x + a.Radius) + (b.halfLength * b.transform.localScale.x + b.Radius);
                    float k = Mathf.Clamp01((dist - bodies - 0.3f) / 1.5f);
                    // Встречные: уступает тот, у кого номер меньше (a), иначе оба встали бы навсегда.
                    if (bAhead && a.HasRoute) a.brake = Mathf.Min(a.brake, k);
                    if (aAhead && b.HasRoute && !(bAhead && a.HasRoute)) b.brake = Mathf.Min(b.brake, k);

                    // Перекрытие окружностей тел.
                    b.BodyCircles(out var bf, out var bb);
                    Push(a, b, af, bf);
                    Push(a, b, af, bb);
                    Push(a, b, ab, bf);
                    Push(a, b, ab, bb);
                }
            }
            // Никто не замирает навсегда: минимальный ход 5 % — перекрытие тут же разведёт расталкивание.
            foreach (var c in all) if (c.brake < 0.05f && c.HasRoute) c.brake = 0.05f;
        }

        /// <summary>
        /// Если путь загородило стоящее животное: на лугу и в загоне через 3 с выбираем другое занятие,
        /// на прогоне через 5 с 2,5 с идём не тормозя — расталкивание тел само отодвинет стоящего.
        /// </summary>
        void Unblock(float dt)
        {
            foreach (var c in all)
            {
                if (c.squeeze > 0f)
                {
                    c.squeeze -= dt;
                    c.brake = 1f;
                }
                c.blocked = c.HasRoute && c.brake < 0.25f ? c.blocked + dt : 0f;
                if (c.CurrentPlace != Cattle.Place.Travel && c.blocked > 3f)
                {
                    c.StopRoute();
                    c.timer = 0f;
                    c.blocked = 0f;
                }
                else if (c.blocked > 5f)
                {
                    c.squeeze = 2.5f;
                    c.blocked = 0f;
                }
            }
        }

        static void Push(Cattle a, Cattle b, Vector3 pa, Vector3 pb)
        {
            Vector3 d = pb - pa;
            d.y = 0f;
            float min = a.Radius + b.Radius;
            float len = d.magnitude;
            if (len >= min) return;
            Vector3 dir = len > 1e-3f ? d / len : Vector3.right;
            Vector3 shift = dir * ((min - len) * 0.5f);
            // Стоящего (в стойле, лёжа) двигаем меньше — пусть уступает идущий.
            float wa = a.Walking ? 1f : 0.3f, wb = b.Walking ? 1f : 0.3f, sum = wa + wb;
            a.transform.position -= shift * (2f * wa / sum);
            b.transform.position += shift * (2f * wb / sum);
        }

        /// <summary>Строка для HUD.</summary>
        public string Describe() =>
            $"Стадо: на лугу {OnMeadow}, в пути {OnRoute}, на дойке {AtMilking}, в загоне {InPen}; телят {calves.Length}, быков {(bull != null ? 1 : 0)}";
    }
}
