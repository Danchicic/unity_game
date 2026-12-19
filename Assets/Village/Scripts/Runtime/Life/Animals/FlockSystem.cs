using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Village.Life
{
    /// <summary>
    /// Основа стайных животных (куры, овцы, свиньи, лошади, гуси, утки): особи не GameObject'ы, а записи в NativeArray.
    /// Каждый кадр Update запускает BoidsJob + PoseJob (Burst, параллельно с остальными скриптами), LateUpdate
    /// дожидается их и рисует всех Graphics.RenderMeshInstanced — по вызову на вариант окраса и часть тела.
    /// Поведение (цели, режимы) — в наследниках: Think вызывается для каждой особи раз в несколько кадров.
    /// </summary>
    [AutoStaticsCleanup]
    public abstract partial class FlockSystem : MonoBehaviour
    {
        public static readonly List<FlockSystem> All = new();

        /// <summary>Вид животного: меши частей по вариантам окраса, скелет и параметры стаи.</summary>
        [Serializable]
        public sealed class Species
        {
            public string name = "Вид";
            public Material material;
            [Tooltip("Тело по вариантам окраса (начало координат — земля под центром тела, +Z — вперёд).")]
            public Mesh[] bodies;
            public Mesh[] heads;
            public Mesh[] wingsL;
            public Mesh[] wingsR;
            public Mesh leg;
            [Header("Скелет (в координатах тела)")]
            public Vector3 headPivot;
            public Vector3 wingPivot;
            public Vector3[] hips = new Vector3[0];
            public Vector4 gait = new(0.25f, 0.75f, 0f, 0.5f);
            public float legLength = 0.2f;
            public float stride = 0.3f;
            public float bob = 0.02f;
            public float grazePitch = 1f;
            public float nod = 0.08f;
            public bool pecks;
            public float peckRate = 7f;
            public float flap = 1.2f;
            public float lieDrop = 0.1f;
            public float draft;
            [Header("Стая")]
            public float walkSpeed = 0.5f;
            public float runSpeed = 2f;
            public float turnRate = 240f;
            public float accel = 2f;
            public float arrive = 0.8f;
            public float separation = 0.35f;
            public float neighbor = 2f;
            public float wSeparation = 1f;
            public float wAlignment = 0.2f;
            public float wCohesion = 0.15f;
            public float wFear = 1.5f;
            public float drawDistance = 220f;
        }

        /// <summary>Стая: вид, область, двери (снаружи у входа → внутри постройки), особые точки и окрасы особей.</summary>
        [Serializable]
        public sealed class Group
        {
            public string name = "Стая";
            public int species;
            public FlockZone zone;
            [Tooltip("Точка у входа в постройку внутри области.")]
            public Vector3 doorOut;
            [Tooltip("Точка внутри постройки: здесь особь скрывается.")]
            public Vector3 doorIn;
            [Tooltip("Особая точка: гнездо, корыто, место у пруда.")]
            public Vector3 spotA;
            public Vector3 spotB;
            public int yard = -1;
            [Tooltip("Окрас каждой особи (индекс в Species.bodies); длина = численность.")]
            public int[] variants = new int[0];
            public float[] scales = new float[0];
            [NonSerialized] public List<int> members = new();
        }

        public Species[] species = new Species[0];
        public Group[] groups = new Group[0];
        [Tooltip("Сколько кадров между «мыслями» одной особи (поведение разнесено по кадрам).")]
        public int thinkEvery = 6;

        protected NativeArray<AgentState> stateA, stateB;
        protected NativeArray<AgentCtl> ctl;
        NativeArray<SpeciesData> speciesData;
        NativeArray<ZoneData> zoneData;
        NativeArray<float4x4> bodyM, headM, wingLM, wingRM, legM;
        // Видимые особи кадра, сжатые подряд (см. LateUpdate): то же, что bodyM…legM, но без невидимых.
        NativeArray<float4x4> drawBody, drawHead, drawWingL, drawWingR, drawLeg;
        static readonly Plane[] frustum = new Plane[6];
        JobHandle handle;
        bool scheduled;
        protected int count;
        protected int[] agentVariant;
        int[] speciesLegStart, speciesLegCount;
        Bounds[] speciesBounds;
        protected Unity.Mathematics.Random random;
        int frame;

        protected abstract ProfilerMarker Marker { get; }

        /// <summary>Начальное состояние особи (позиция, скрыта ли) — до первого кадра.</summary>
        protected abstract void Spawn(int agent, Group group, ref AgentState state, ref AgentCtl control);

        /// <summary>Поведение особи: выставить цель, флаги и скорость в ctl. dtHours — игровых часов с прошлой мысли.</summary>
        protected abstract void Think(int agent, Group group, float dtHours);

        protected virtual void Awake()
        {
            random = new Unity.Mathematics.Random(((uint)GetType().Name.GetHashCode() * 7919u + 17u) | 1u);
            Build();
        }

        protected virtual void OnEnable() => All.Add(this);

        protected virtual void OnDisable()
        {
            All.Remove(this);
            CompleteJobs();
        }

        protected virtual void OnDestroy()
        {
            CompleteJobs();
            foreach (var a in new[] { stateA, stateB }) if (a.IsCreated) a.Dispose();
            if (ctl.IsCreated) ctl.Dispose();
            if (speciesData.IsCreated) speciesData.Dispose();
            if (zoneData.IsCreated) zoneData.Dispose();
            foreach (var m in new[] { bodyM, headM, wingLM, wingRM, legM, drawBody, drawHead, drawWingL, drawWingR, drawLeg })
                if (m.IsCreated) m.Dispose();
        }

        /// <summary>Дождаться задач кадра (стая сдвинута, матрицы готовы).</summary>
        public void Complete() => CompleteJobs();

        void CompleteJobs()
        {
            if (!scheduled) return;
            handle.Complete();
            scheduled = false;
            (stateA, stateB) = (stateB, stateA);
        }

        // ---------- Сборка массивов ----------

        void Build()
        {
            count = 0;
            foreach (var g in groups) count += g.variants.Length;
            int legTotal = 0;
            foreach (var g in groups) legTotal += g.variants.Length * species[g.species].hips.Length;

            stateA = new NativeArray<AgentState>(Mathf.Max(1, count), Allocator.Persistent);
            stateB = new NativeArray<AgentState>(Mathf.Max(1, count), Allocator.Persistent);
            ctl = new NativeArray<AgentCtl>(Mathf.Max(1, count), Allocator.Persistent);
            bodyM = new NativeArray<float4x4>(Mathf.Max(1, count), Allocator.Persistent);
            headM = new NativeArray<float4x4>(Mathf.Max(1, count), Allocator.Persistent);
            wingLM = new NativeArray<float4x4>(Mathf.Max(1, count), Allocator.Persistent);
            wingRM = new NativeArray<float4x4>(Mathf.Max(1, count), Allocator.Persistent);
            legM = new NativeArray<float4x4>(Mathf.Max(1, legTotal), Allocator.Persistent);
            drawBody = new NativeArray<float4x4>(Mathf.Max(1, count), Allocator.Persistent);
            drawHead = new NativeArray<float4x4>(Mathf.Max(1, count), Allocator.Persistent);
            drawWingL = new NativeArray<float4x4>(Mathf.Max(1, count), Allocator.Persistent);
            drawWingR = new NativeArray<float4x4>(Mathf.Max(1, count), Allocator.Persistent);
            drawLeg = new NativeArray<float4x4>(Mathf.Max(1, legTotal), Allocator.Persistent);
            agentVariant = new int[count];
            speciesData = new NativeArray<SpeciesData>(Mathf.Max(1, species.Length), Allocator.Persistent);
            zoneData = new NativeArray<ZoneData>(Mathf.Max(1, groups.Length), Allocator.Persistent);
            speciesLegStart = new int[species.Length];
            speciesLegCount = new int[species.Length];
            speciesBounds = new Bounds[species.Length];

            // Особи упорядочены по (вид, окрас): тогда у каждого окраса непрерывный диапазон матриц —
            // один вызов RenderMeshInstanced на окрас и часть тела.
            foreach (var g in groups) g.members = new List<int>();
            int agent = 0, leg = 0;
            for (int s = 0; s < species.Length; s++)
            {
                var sp = species[s];
                int start = agent;
                speciesLegStart[s] = leg;
                bool any = false;
                for (int v = 0; v < Mathf.Max(1, sp.bodies.Length); v++)
                for (int gi = 0; gi < groups.Length; gi++)
                {
                    var g = groups[gi];
                    if (g.species != s) continue;
                    for (int m = 0; m < g.variants.Length; m++)
                    {
                        if (Mathf.Clamp(g.variants[m], 0, Mathf.Max(0, sp.bodies.Length - 1)) != v) continue;
                        agentVariant[agent] = v;
                        var c = new AgentCtl
                        {
                            group = gi, species = s, seed = random.NextFloat(), speedScale = 1f,
                            scale = m < g.scales.Length && g.scales[m] > 0f ? g.scales[m] : 1f,
                            legStart = leg,
                        };
                        var st = new AgentState { heading = random.NextFloat(0f, 2f * math.PI) };
                        g.members.Add(agent);
                        Spawn(agent, g, ref st, ref c);
                        if (c.goalWeight <= 0f) c.goal = st.position;
                        ctl[agent] = c;
                        stateA[agent] = stateB[agent] = st;
                        Encapsulate(s, st.position, ref any);
                        agent++;
                        leg += sp.hips.Length;
                    }
                }
                speciesLegCount[s] = leg - speciesLegStart[s];
                speciesData[s] = ToData(sp, start, agent);
            }
            for (int gi = 0; gi < groups.Length; gi++)
            {
                zoneData[gi] = groups[gi].zone.ToData();
                var z = groups[gi].zone;
                var ext = z.radius > 0f ? new Vector2(z.radius, z.radius) : new Vector2(z.half.magnitude, z.half.magnitude);
                bool any = speciesBounds[groups[gi].species].size != Vector3.zero;
                Encapsulate(groups[gi].species, new float3(z.center.x - ext.x, 0f, z.center.y - ext.y), ref any);
                Encapsulate(groups[gi].species, new float3(z.center.x + ext.x, 60f, z.center.y + ext.y), ref any);
                Encapsulate(groups[gi].species, groups[gi].doorIn, ref any);
            }
        }

        void Encapsulate(int s, float3 p, ref bool any)
        {
            if (!any) { speciesBounds[s] = new Bounds(p, Vector3.one); any = true; }
            else speciesBounds[s].Encapsulate((Vector3)p);
        }

        static SpeciesData ToData(Species sp, int start, int end)
        {
            Vector3 H(int k) => k < sp.hips.Length ? sp.hips[k] : Vector3.zero;
            return new SpeciesData
            {
                start = start, end = end,
                walkSpeed = sp.walkSpeed, runSpeed = sp.runSpeed, turnRate = sp.turnRate, accel = sp.accel, arrive = sp.arrive,
                separation = sp.separation, neighbor = sp.neighbor, wSeparation = sp.wSeparation, wAlignment = sp.wAlignment,
                wCohesion = sp.wCohesion, wFear = sp.wFear,
                stride = sp.stride,
                // A = asin(stride / 4L): за опорную половину цикла стопа отходит назад ровно на полшага.
                swing = math.asin(math.min(0.9f, sp.stride / (4f * Mathf.Max(0.01f, sp.legLength)))),
                bob = sp.bob, grazePitch = sp.grazePitch, nod = sp.nod, peckRate = sp.peckRate, flap = sp.flap,
                lieDrop = sp.lieDrop, draft = sp.draft, drawDistance = sp.drawDistance,
                legCount = sp.hips.Length, pecks = sp.pecks ? 1 : 0,
                headPivot = sp.headPivot, wingPivot = sp.wingPivot, hip0 = H(0), hip1 = H(1), hip2 = H(2), hip3 = H(3),
                gait = sp.gait,
            };
        }

        // ---------- Кадр ----------

        protected virtual void Update()
        {
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            Schedule(dt, GameClock.Instance != null ? GameClock.DeltaHours : dt / 60f, Camera.main);
        }

        /// <summary>Мысли особей и запуск задач кадра; результат забирает Complete (в LateUpdate).</summary>
        public void Schedule(float dt, float dtHoursPerFrame, Camera cam)
        {
            using (Marker.Auto())
            {
                var world = AnimalWorld.Instance;
                if (count == 0 || world == null || !world.Heights.IsCreated) return;
                CompleteJobs();

                // Мысли разнесены по кадрам: каждая особь думает раз в thinkEvery кадров.
                frame++;
                int every = Mathf.Max(1, thinkEvery);
                float dtHours = dtHoursPerFrame * every;
                BeforeThink();
                for (int a = frame % every; a < count; a += every)
                    Think(a, groups[ctl[a].group], dtHours);

                var boids = new BoidsJob
                {
                    stateIn = stateA, stateOut = stateB, ctl = ctl, species = speciesData, zones = zoneData,
                    threats = world.ThreatData, threatCount = world.ThreatCount, heights = world.Heights, grid = world.Grid,
                    dt = dt, time = Time.time,
                };
                var pose = new PoseJob
                {
                    state = stateB, ctl = ctl, species = speciesData, time = Time.time,
                    camera = cam != null ? (float3)cam.transform.position : new float3(0f, 1e6f, 0f),
                    bodies = bodyM, heads = headM, wingsL = wingLM, wingsR = wingRM, legs = legM,
                };
                handle = pose.Schedule(count, 16, boids.Schedule(count, 16));
                scheduled = true;
                JobHandle.ScheduleBatchedJobs();
            }
        }

        /// <summary>Подготовка перед мыслями кадра (общие для вида решения).</summary>
        protected virtual void BeforeThink() { }

        protected virtual void LateUpdate()
        {
            using (Marker.Auto())
            {
                CompleteJobs();
                if (count == 0) return;
                var cam = Camera.main;
                Vector3 eye = cam != null ? cam.transform.position : Vector3.zero;
                // Отсечение по особям. RenderMeshInstanced отбрасывает вызов только целиком (по worldBounds вида —
                // это вся деревня), поэтому раньше рисовались все 83 курицы × ~1000 треугольников в каждом проходе
                // (глубина, цвет, 3 каскада теней) — до 0,5 млн треугольников на улице. Теперь в буфер кадра идут
                // только особи в пирамиде камеры (AABB ±3 м вокруг тела — запас на тень за краем кадра) и ближе
                // drawDistance (дальних PoseJob уже обнулил). Из горницы двор виден через портал другой камерой —
                // тогда отсечение по главной камере не применяем.
                bool cull = cam != null && !Village.Interior.InteriorLink.PlayerInside;
                if (cull) GeometryUtility.CalculateFrustumPlanes(cam, frustum);
                int agent = 0;
                for (int s = 0; s < species.Length; s++)
                {
                    var sp = species[s];
                    var data = speciesData[s];
                    agent = data.start;
                    if (data.end <= data.start || sp.material == null) continue;
                    var b = speciesBounds[s];
                    if (cam != null && b.SqrDistance(eye) > sp.drawDistance * sp.drawDistance) continue;
                    var rp = new RenderParams(sp.material)
                    {
                        worldBounds = b,
                        shadowCastingMode = ShadowCastingMode.On,
                        receiveShadows = true,
                        layer = gameObject.layer,
                    };
                    int legs = sp.hips.Length, legFrom = speciesLegStart[s], legN = 0;
                    // Диапазоны окрасов: особи вида уже отсортированы по окрасу; видимые сжимаются подряд с позиции from.
                    while (agent < data.end)
                    {
                        int v = agentVariant[agent], from = agent, n = 0;
                        for (; agent < data.end && agentVariant[agent] == v; agent++)
                        {
                            var body = bodyM[agent];
                            if (body.c3.w == 0f) continue;   // скрыта в постройке или дальше drawDistance
                            if (cull && !GeometryUtility.TestPlanesAABB(frustum, new Bounds((Vector3)body.c3.xyz, new Vector3(6f, 6f, 6f))))
                                continue;
                            int k = from + n++;
                            drawBody[k] = body;
                            drawHead[k] = headM[agent];
                            drawWingL[k] = wingLM[agent];
                            drawWingR[k] = wingRM[agent];
                            int leg0 = ctl[agent].legStart;
                            for (int l = 0; l < legs; l++) drawLeg[legFrom + legN++] = legM[leg0 + l];
                        }
                        Draw(rp, Pick(sp.bodies, v), drawBody, n, from);
                        Draw(rp, Pick(sp.heads, v), drawHead, n, from);
                        Draw(rp, Pick(sp.wingsL, v), drawWingL, n, from);
                        Draw(rp, Pick(sp.wingsR, v), drawWingR, n, from);
                    }
                    if (sp.leg != null && legN > 0)
                        Draw(rp, sp.leg, drawLeg, legN, legFrom);
                }
            }
        }

        static Mesh Pick(Mesh[] meshes, int v) => meshes == null || meshes.Length == 0 ? null : meshes[Mathf.Min(v, meshes.Length - 1)];

        static void Draw(RenderParams rp, Mesh mesh, NativeArray<float4x4> matrices, int n, int start)
        {
            if (mesh == null || n <= 0) return;
            Graphics.RenderMeshInstanced(rp, mesh, 0, matrices.Reinterpret<Matrix4x4>(), n, start);
        }

        // ---------- Помощники для наследников и счётчиков ----------

        public int Count => count;

        public Vector3 Position(int agent) => stateA[agent].position;
        public float Fear(int agent) => stateA[agent].fear;
        public bool IsHidden(int agent) => (ctl[agent].flags & AgentFlags.Hidden) != 0;

        protected bool Near(int agent, Vector3 point, float radius)
        {
            float3 d = stateA[agent].position - (float3)point;
            return d.x * d.x + d.z * d.z < radius * radius;
        }

        protected void SetGoal(int agent, Vector3 goal, float weight, float speedScale, int flags)
        {
            var c = ctl[agent];
            c.goal = goal;
            c.goalWeight = weight;
            c.speedScale = speedScale;
            c.flags = flags;
            ctl[agent] = c;
        }

        protected int Flags(int agent) => ctl[agent].flags;
        protected float Seed(int agent) => ctl[agent].seed;

        /// <summary>Мгновенно переставить особь (появление из постройки).</summary>
        protected void Teleport(int agent, Vector3 p)
        {
            var s = stateA[agent];
            s.position = p;
            s.speed = 0f;
            stateA[agent] = s;
        }

        protected Vector3 Ground(Vector2 xz)
        {
            var w = AnimalWorld.Instance;
            var p = new Vector3(xz.x, 0f, xz.y);
            p.y = w != null && w.Heights.IsCreated ? w.Grid.Sample(w.Heights, new float2(xz.x, xz.y)) : AnimalWorld.GroundHeight(p);
            return p;
        }

        protected Vector3 RandomIn(Group g, float inset)
        {
            Vector2 p = g.zone.RandomPoint(ref random, inset);
            return Ground(p);
        }

        /// <summary>Сколько видимых особей стоит в прямоугольнике (x, z мира) — для счётчиков загонов.</summary>
        public int CountInRect(Rect rect)
        {
            // stateA и ctl задачи только читают — читать их с главного потока можно и во время работы задач.
            if (count == 0) return 0;
            int n = 0;
            for (int a = 0; a < count; a++)
            {
                if ((ctl[a].flags & AgentFlags.Hidden) != 0) continue;
                float3 p = stateA[a].position;
                if (rect.Contains(new Vector2(p.x, p.z))) n++;
            }
            return n;
        }

        /// <summary>Сколько особей вида всего и сколько из них в постройке (для HUD).</summary>
        public void Census(int speciesIndex, out int total, out int inside)
        {
            total = inside = 0;
            if (speciesIndex < 0 || speciesIndex >= species.Length || !speciesData.IsCreated) return;
            var d = speciesData[speciesIndex];
            for (int a = d.start; a < d.end; a++)
            {
                total++;
                if ((ctl[a].flags & AgentFlags.Hidden) != 0) inside++;
            }
        }
    }
}
