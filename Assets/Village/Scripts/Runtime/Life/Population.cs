using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Диспетчер жителей деревни (практика 6–7, бюджет скриптов 8 мс):
    /// <list type="bullet">
    /// <item>раз в 0,25 с сортирует жителей по расстоянию до камеры: 40 ближайших в радиусе 140 м получают
    /// NavMeshAgent (обход друг друга), остальные идут по готовому пути PathFollower;</item>
    /// <item>уровни анимации: ближе 40 м — каждый кадр, 40–120 м — 15 Гц, дальше — аниматор выключен;</item>
    /// <item>тик дальних жителей разнесён по 4 корзинам (каждый — раз в 4 кадра с накопленным dt);</item>
    /// <item>«думание» (выбор действия) — не больше <see cref="thinksPerFrame"/> жителей за кадр по кругу.</item>
    /// </list>
    /// Один Update вместо шестидесяти — ещё и меньше накладных расходов на вызовы из движка.
    /// </summary>
    [AutoStaticsCleanup]
    [DefaultExecutionOrder(-50)]
    public sealed partial class Population : MonoBehaviour
    {
        static readonly ProfilerMarker TickMarker = new("Life.Population.Tick");
        static readonly ProfilerMarker ThinkMarker = new("Life.Population.Think");
        static readonly ProfilerMarker LodMarker = new("Life.Population.Lod");

        public static Population Instance { get; private set; }

        [Tooltip("Точка у крыльца каждого двора (мир), индекс — номер двора.")]
        public Vector3[] homeDoors;
        [Tooltip("Семья игрока: Tab переключает между ними.")]
        public Villager[] family;
        public Camera viewCamera;

        [Header("Бюджет")]
        public int maxAgents = 40;
        public float agentRadius = 140f;
        public float fullAnimDistance = 40f;
        public float reducedAnimDistance = 120f;
        public int thinksPerFrame = 4;
        [Tooltip("Дальние жители тикают раз в столько кадров (с накопленным временем).")]
        public int farTickEvery = 4;
        public int seed = 1961;

        /// <summary>Жители по возрастанию расстояния до камеры (обновляется раз в 0,25 с).</summary>
        public static IReadOnlyList<Villager> Nearest => Instance != null ? Instance.sorted : System.Array.Empty<Villager>();
        public static float DistanceToCamera(int nearestIndex) => Instance.distances[nearestIndex];

        readonly List<Villager> sorted = new();
        float[] distances = new float[64];
        float lodClock;
        int thinkCursor, frame;

        /// <summary>Точка у крыльца дома двора yard (мир); для yard &lt; 0 — fallback.</summary>
        public static Vector3 HomeDoor(int yard, Vector3 fallback)
        {
            var p = Instance;
            if (p == null || p.homeDoors == null || yard < 0 || yard >= p.homeDoors.Length) return fallback;
            return p.homeDoors[yard];
        }

        /// <summary>Следующий член семьи игрока после current (Tab).</summary>
        public static Villager NextFamily(Villager current, int step = 1)
        {
            var p = Instance;
            if (p == null || p.family == null || p.family.Length == 0) return current;
            int index = System.Array.IndexOf(p.family, current);
            for (int i = 1; i <= p.family.Length; i++)
            {
                int k = ((index + step * i) % p.family.Length + p.family.Length) % p.family.Length;
                if (p.family[k] != null && p.family[k].isActiveAndEnabled) return p.family[k];
            }
            return current;
        }

        void Awake()
        {
            Instance = this;
            NavAreas.ApplyCosts();
            if (viewCamera == null) viewCamera = Camera.main;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        void Start()
        {
            // Разные стартовые потребности: иначе все проголодаются в одну минуту и пойдут обедать строем.
            var rnd = new System.Random(seed);
            foreach (var v in Villager.All)
            {
                for (int i = 0; i < v.needs.Length; i++) v.needs[i] = 45f + 45f * (float)rnd.NextDouble();
                bool worker = v.role != Role.Adult && v.role != Role.Pensioner && v.role != Role.Child;
                if (worker) v.needs[(int)Need.Duty] = 25f + 20f * (float)rnd.NextDouble();
                v.needs[(int)Need.Energy] = 70f + 25f * (float)rnd.NextDouble();      // утро: выспались
                v.nextThink = Time.time + (float)rnd.NextDouble() * 2f;
            }
            UpdateLod();
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;                       // пауза: никто не думает и не двигается
            frame++;

            lodClock -= Time.unscaledDeltaTime;
            if (lodClock <= 0f)
            {
                lodClock = 0.25f;
                UpdateLod();
            }

            var all = Villager.All;
            using (TickMarker.Auto())
            {
                int every = Mathf.Max(1, farTickEvery);
                for (int i = 0; i < all.Count; i++)
                {
                    var v = all[i];
                    v.pendingDt += dt;
                    // Дальний житель без агента: тик раз в every кадров (корзина по индексу — нагрузка ровная).
                    if (v.animLod == 2 && !v.UsingAgent && (frame + i) % every != 0) continue;
                    v.Tick(v.pendingDt);
                    v.pendingDt = 0f;
                }
            }

            using (ThinkMarker.Auto())
            {
                int budget = thinksPerFrame, n = all.Count;
                float now = Time.time;
                for (int k = 0; k < n && budget > 0; k++)
                {
                    thinkCursor = (thinkCursor + 1) % n;
                    var v = all[thinkCursor];
                    if (v.CurrentState != Villager.State.Idle || now < v.nextThink) continue;
                    v.Think();
                    budget--;
                }
            }
        }

        /// <summary>Сортировка вставками по расстоянию (60 жителей, почти упорядочены с прошлого раза — O(n)).</summary>
        void UpdateLod()
        {
            using (LodMarker.Auto())
            {
                var all = Villager.All;
                if (viewCamera == null) viewCamera = Camera.main;
                Vector3 cam = viewCamera != null ? viewCamera.transform.position : Vector3.zero;

                // Список sorted держим в том же составе, что All (жители могут выключаться).
                if (sorted.Count != all.Count || !SameSet())
                {
                    sorted.Clear();
                    sorted.AddRange(all);
                }
                if (distances.Length < sorted.Count) distances = new float[sorted.Count * 2];
                for (int i = 0; i < sorted.Count; i++)
                {
                    var v = sorted[i];
                    float d = Vector3.Distance(cam, v.transform.position);
                    if (v.UsingAgent) d -= 8f;          // гистерезис: агент не мигает на границе 140 м
                    distances[i] = d;
                }
                for (int i = 1; i < sorted.Count; i++)
                {
                    var v = sorted[i];
                    float d = distances[i];
                    int j = i - 1;
                    while (j >= 0 && distances[j] > d)
                    {
                        sorted[j + 1] = sorted[j];
                        distances[j + 1] = distances[j];
                        j--;
                    }
                    sorted[j + 1] = v;
                    distances[j + 1] = d;
                }

                int agents = 0, movers = 0;
                for (int i = 0; i < sorted.Count; i++)
                {
                    var v = sorted[i];
                    float d = distances[i];
                    bool near = agents < maxAgents && d < agentRadius && !v.Hidden && v.CurrentState != Villager.State.Controlled;
                    v.SetAgentMode(near);
                    if (near) agents++;
                    v.animLod = d < fullAnimDistance ? 0 : d < reducedAnimDistance ? 1 : 2;
                    if (v.CurrentState == Villager.State.Controlled) v.animLod = 0;
                    if (v.CurrentState == Villager.State.Walking && !v.UsingAgent) movers++;
                }
                int active = 0;
                foreach (var v in sorted) if (v.UsingAgent) active++;
                LifeStats.ActiveAgents = active;
                LifeStats.PathMovers = movers;
            }
        }

        bool SameSet()
        {
            // Тот же размер — проверяем, что в sorted нет выбывших (дёшево: 60 проверок флага активности).
            foreach (var v in sorted) if (v == null || !v.isActiveAndEnabled) return false;
            return true;
        }
    }
}
