using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Core;

namespace Village.Life
{
    /// <summary>
    /// Куры по дворам и у птичника. Днём бродят и клюют во дворе, на закате (по высоте Солнца) уходят в курятник
    /// и «пропадают» внутри, утром выходят, петух при выходе кукарекает и хлопает крыльями. На брошенное зерно
    /// сбегаются со всего двора (зерно — кучки из пула, их съедают), от техники, собак и бегущих людей
    /// разбегаются (Threats). Несушки раз в сутки несут яйцо в гнездо у курятника — яйцо из пула, его собирают.
    /// Потребности курицы: голод, отдых (ночь в курятнике), страх (в задаче стаи).
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class ChickenYards : FlockSystem
    {
        static readonly ProfilerMarker ThinkMarker = new("Life.Animals.Chickens");
        protected override ProfilerMarker Marker => ThinkMarker;

        public static ChickenYards Instance { get; private set; }

        enum Mode { Roam, Peck, Grain, ToNest, Laying, HomeOut, HomeIn, Inside, Exit }

        sealed class Pile
        {
            public Transform transform;
            public int amount;
        }

        [Header("Пулы")]
        public Transform grainPrefab;
        public Transform eggPrefab;
        public int grainPrewarm = 40;
        public int eggPrewarm = 60;
        public int maxEggsPerYard = 10;
        [Tooltip("Индекс окраса петуха (самый крупный, кукарекает).")]
        public int roosterVariant = 3;

        Pool<Transform> grainPool, eggPool;
        readonly Dictionary<int, int> groupByYard = new();
        List<Pile>[] piles;
        List<Transform>[] eggs;
        // Рантайм-состояние особей: NonSerialized, иначе после перезагрузки домена массивы приходят пустыми.
        [System.NonSerialized] Mode[] mode;
        [System.NonSerialized] float[] timer, hunger, eggClock;
        [System.NonSerialized] Pile[] targetPile;

        public int EggsWaiting { get; private set; }
        public int ChickensInside { get; private set; }

        protected override void Awake()
        {
            Instance = this;
            base.Awake();
            var poolRoot = new GameObject("Пул: зерно и яйца").transform;
            poolRoot.SetParent(transform, false);
            if (grainPrefab != null) grainPool = new Pool<Transform>(grainPrefab, poolRoot, grainPrewarm);
            if (eggPrefab != null) eggPool = new Pool<Transform>(eggPrefab, poolRoot, eggPrewarm);

            piles = new List<Pile>[groups.Length];
            eggs = new List<Transform>[groups.Length];
            for (int g = 0; g < groups.Length; g++)
            {
                piles[g] = new List<Pile>();
                eggs[g] = new List<Transform>();
                if (groups[g].yard >= 0) groupByYard[groups[g].yard] = g;
            }
            // К старту (утро) в гнёздах уже есть вчерашние яйца.
            for (int g = 0; g < groups.Length; g++)
                if (groups[g].yard >= 0)
                    for (int k = random.NextInt(0, 3); k > 0; k--) LayEgg(g);
        }

        protected override void OnDestroy()
        {
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        protected override void Spawn(int agent, Group group, ref AgentState state, ref AgentCtl control)
        {
            EnsureArrays();
            hunger[agent] = random.NextFloat(0.1f, 0.5f);
            eggClock[agent] = random.NextFloat(0f, 22f);
            if (ShouldBeInside(control.seed))
            {
                state.position = group.doorIn;
                control.flags = AgentFlags.Hidden;
                mode[agent] = Mode.Inside;
            }
            else
            {
                state.position = RandomIn(group, 0.4f);
                mode[agent] = Mode.Peck;
                timer[agent] = random.NextFloat(0f, 6f);
                control.flags = AgentFlags.Graze;
            }
        }

        void EnsureArrays()
        {
            int n = 0;
            foreach (var g in groups) n += g.variants.Length;
            if (mode != null && mode.Length == n) return;
            mode = new Mode[n];
            timer = new float[n];
            hunger = new float[n];
            eggClock = new float[n];
            targetPile = new Pile[n];
        }

        /// <summary>
        /// Пора ли в курятник: вечером — когда Солнце опустилось ниже 1…5° (у каждой курицы свой порог),
        /// утром выходят, когда оно поднялось выше 2…8°. Порог от seed разносит уход и выход по времени.
        /// </summary>
        static bool ShouldBeInside(float seed)
        {
            float elevation = GameClock.SunElevation;
            return GameClock.Hour > 12f ? elevation < 1f + 4f * seed : elevation < 2f + 6f * seed;
        }

        protected override void BeforeThink()
        {
            int inside = 0;
            for (int a = 0; a < count; a++) if (mode[a] == Mode.Inside) inside++;
            ChickensInside = inside;
            int e = 0;
            foreach (var list in eggs) e += list.Count;
            EggsWaiting = e;
        }

        protected override void Think(int a, Group g, float dtHours)
        {
            int gi = ctl[a].group;
            float dt = dtHours * 60f;                  // игровые минуты = реальные секунды при ×1
            hunger[a] = Mathf.Clamp01(hunger[a] + dtHours / 9f);
            eggClock[a] += dtHours;
            timer[a] -= dt;
            bool rooster = agentVariant[a] == roosterVariant;
            bool inside = ShouldBeInside(Seed(a));

            switch (mode[a])
            {
                case Mode.Inside:
                    if (!inside)
                    {
                        // Выход утром: появляемся в курятнике и идём к выходу, область не держит.
                        Teleport(a, g.doorIn);
                        SetGoal(a, g.doorOut, 1f, 0.8f, AgentFlags.Free);
                        mode[a] = Mode.Exit;
                    }
                    return;
                case Mode.Exit:
                    if (Near(a, g.doorOut, 0.8f))
                    {
                        mode[a] = Mode.Roam;
                        timer[a] = rooster ? 2.5f : 0f;
                        SetGoal(a, g.doorOut, 0f, 0f, rooster ? AgentFlags.Crow : 0);
                    }
                    return;
                case Mode.HomeOut:
                    if (Near(a, g.doorOut, 0.8f))      // у лаза толпятся — радиус «дошла» с запасом
                    {
                        SetGoal(a, g.doorIn, 1f, 0.7f, AgentFlags.Free);
                        mode[a] = Mode.HomeIn;
                    }
                    return;
                case Mode.HomeIn:
                    if (Near(a, g.doorIn, 0.5f))
                    {
                        SetGoal(a, g.doorIn, 0f, 0f, AgentFlags.Hidden);
                        mode[a] = Mode.Inside;
                    }
                    return;
            }

            if (inside && mode[a] != Mode.Laying)
            {
                SetGoal(a, g.doorOut, 1f, 0.9f, 0);
                mode[a] = Mode.HomeOut;
                ReleaseTarget(a);
                return;
            }

            // Зерно важнее всего: бежим к ближайшей кучке.
            if (mode[a] != Mode.Laying && hunger[a] > 0.1f && piles[gi].Count > 0)
            {
                var pile = targetPile[a];
                if (pile == null || pile.amount <= 0) pile = targetPile[a] = NearestPile(gi, Position(a));
                if (pile != null)
                {
                    mode[a] = Mode.Grain;
                    Vector3 spot = pile.transform.position + Offset(a, 0.16f);
                    if (Near(a, spot, 0.3f))
                    {
                        SetGoal(a, spot, 0f, 0f, AgentFlags.Graze);
                        if (timer[a] <= 0f)
                        {
                            timer[a] = 1.2f;
                            hunger[a] = Mathf.Max(0f, hunger[a] - 0.2f);
                            if (--pile.amount <= 0) RemovePile(gi, pile);
                        }
                    }
                    else SetGoal(a, spot, 1.4f, 1.8f, 0);
                    return;
                }
            }
            targetPile[a] = null;

            switch (mode[a])
            {
                case Mode.Laying:
                    if (timer[a] <= 0f)
                    {
                        LayEgg(gi);
                        eggClock[a] = random.NextFloat(-2f, 2f);
                        mode[a] = Mode.Roam;
                        SetGoal(a, Position(a), 0f, 0f, 0);
                    }
                    return;
                case Mode.ToNest:
                    if (Near(a, g.spotA, 0.35f))
                    {
                        mode[a] = Mode.Laying;
                        timer[a] = 15f;                   // 15 игровых минут сидит в гнезде
                        SetGoal(a, g.spotA, 0f, 0f, AgentFlags.Lie);
                    }
                    else if (timer[a] < -40f) mode[a] = Mode.Roam;
                    return;
                case Mode.Grain:
                    mode[a] = Mode.Roam;
                    timer[a] = 0f;
                    break;
            }

            // Несушка: раз в ~сутки, днём, если в гнезде есть место.
            if (g.yard >= 0 && !rooster && eggClock[a] > 24f && GameClock.InWindow(7f, 16f) && eggs[gi].Count < maxEggsPerYard)
            {
                mode[a] = Mode.ToNest;
                timer[a] = 0f;
                SetGoal(a, g.spotA, 1f, 0.8f, 0);
                return;
            }

            if ((Flags(a) & AgentFlags.Crow) != 0 && timer[a] > 0f) return;   // петух ещё кукарекает

            // Бродить ↔ клевать: дошла до точки — клюёт 2–8 с, потом выбирает новую точку двора.
            if (mode[a] == Mode.Peck)
            {
                if (timer[a] <= 0f)
                {
                    mode[a] = Mode.Roam;
                    SetGoal(a, RandomIn(g, 0.5f), 1f, random.NextFloat(0.5f, 1f), 0);
                    timer[a] = 25f;
                }
                return;
            }
            if (Near(a, ctl[a].goal, 0.3f) || timer[a] <= 0f || ctl[a].goalWeight <= 0f)
            {
                mode[a] = Mode.Peck;
                timer[a] = random.NextFloat(2f, 8f);
                hunger[a] = Mathf.Max(0f, hunger[a] - 0.02f);
                SetGoal(a, Position(a), 0f, 0f, AgentFlags.Graze);
            }
        }

        Vector3 Offset(int a, float r)
        {
            float angle = Seed(a) * 40f;
            return new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * r;
        }

        Pile NearestPile(int g, Vector3 p)
        {
            Pile best = null;
            float bestD = float.MaxValue;
            foreach (var pile in piles[g])
            {
                if (pile.amount <= 0) continue;
                float d = (pile.transform.position - p).sqrMagnitude;
                if (d < bestD) { bestD = d; best = pile; }
            }
            return best;
        }

        void RemovePile(int g, Pile pile)
        {
            piles[g].Remove(pile);
            grainPool?.Release(pile.transform);
            for (int a = 0; a < count; a++) if (targetPile[a] == pile) targetPile[a] = null;
        }

        void ReleaseTarget(int a) => targetPile[a] = null;

        void LayEgg(int g)
        {
            if (eggPool == null || groups[g].yard < 0 || eggs[g].Count >= maxEggsPerYard) return;
            var nest = groups[g].spotA;
            Vector2 jitter = random.NextFloat2Direction() * random.NextFloat(0f, 0.25f);
            var p = Ground(new Vector2(nest.x + jitter.x, nest.z + jitter.y)) + Vector3.up * 0.022f;   // яйцо лежит на боку
            var egg = eggPool.Get(p, Quaternion.Euler(0f, random.NextFloat(0f, 360f), 90f));
            eggs[g].Add(egg);
        }

        int GroupFor(int yard, Vector3 point)
        {
            if (groupByYard.TryGetValue(yard, out int g)) return g;
            if (yard >= 0) return -1;                     // во дворе нет кур
            int best = -1;
            float bestD = 30f * 30f;
            var p = new Vector2(point.x, point.z);
            for (int i = 0; i < groups.Length; i++)
            {
                float d = (groups[i].zone.Clamp(p, 0f) - p).sqrMagnitude;
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        // ---------- Контракт для жителей ----------

        /// <summary>Хозяйка насыпала зерно: несколько кучек вокруг point (внутри двора) — куры сбегаются.</summary>
        public void ThrowGrain(int yard, Vector3 point)
        {
            int g = GroupFor(yard, point);
            if (g < 0 || grainPool == null) return;
            var zone = groups[g].zone;
            Vector2 c = zone.Clamp(new Vector2(point.x, point.z), 0.8f);
            for (int k = 0; k < 5; k++)
            {
                if (piles[g].Count >= 12)
                {
                    foreach (var old in piles[g]) old.amount = Mathf.Min(8, old.amount + 2);
                    break;
                }
                Vector2 p = zone.Clamp(c + (Vector2)(random.NextFloat2Direction() * random.NextFloat(0.2f, 1.3f)), 0.4f);
                var t = grainPool.Get(Ground(p), Quaternion.Euler(0f, random.NextFloat(0f, 360f), 0f));
                piles[g].Add(new Pile { transform = t, amount = 4 });
            }
        }

        /// <summary>Собрать яйца двора: возвращает их число, яйца уходят обратно в пул.</summary>
        public int CollectEggs(int yard)
        {
            if (!groupByYard.TryGetValue(yard, out int g)) return 0;
            int n = eggs[g].Count;
            foreach (var e in eggs[g]) eggPool?.Release(e);
            eggs[g].Clear();
            return n;
        }

        /// <summary>Есть ли куры во дворе (для интерфейса и жителей).</summary>
        public bool HasChickens(int yard) => groupByYard.ContainsKey(yard);

        public int EggsInYard(int yard) => groupByYard.TryGetValue(yard, out int g) ? eggs[g].Count : 0;
    }
}
