using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Core;

namespace Village.Construction
{
    /// <summary>
    /// Сыпучий груз «гибридом» (PRD, практика 12–16): рядом с работающей машиной грунт — это физические гранулы-сферы
    /// радиусом ~10 см из пула с высоким трением, а всё, что успокоилось, сливается обратно в объём:
    /// в кузове — через 1 с в «уровень заполнения» (BulkReceiver), на куче — через 1 с в её поле высот (SoilHeap),
    /// на голой земле — через 5 с в ближайшую кучу. Каждая гранула несёт свою порцию объёма v, поэтому
    /// Σ(объёмы куч и кузовов) + Σv(гранул в полёте) = const — масса сохраняется при любом пути грунта.
    /// Жёсткий лимит активных тел (по умолчанию 150 из общего бюджета сцены 300): если пул исчерпан, Spawn
    /// возвращает false и владелец кладёт объём напрямую в кучу/кузов.
    /// Гранулы — не MonoBehaviour: один FixedUpdate обходит массив (дёшево при 150 телах).
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class BulkGranules : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Construction.Granules");
        public static BulkGranules Instance { get; private set; }

        public Mesh mesh;
        public Material material;
        [Tooltip("Жёсткий лимит активных гранул (бюджет сцены — 300 тел на всё).")]
        [Range(10, 300)] public int maxActive = 150;
        public float radius = 0.1f;
        public float mass = 8f;
        [Tooltip("Скорость (относительно ёмкости), ниже которой гранула считается осевшей, м/с.")]
        public float restSpeed = 0.3f;
        public float containerSeconds = 1f;
        public float heapSeconds = 1f;
        public float groundSeconds = 5f;
        public float maxLifetime = 25f;
        [Tooltip("Радиус поиска кучи для гранулы, осевшей на голой земле, м.")]
        public float sweepRadius = 14f;

        struct Live
        {
            public Rigidbody body;
            public float volume, rest, age;
        }

        [System.NonSerialized] List<Live> live;
        [System.NonSerialized] Pool<Rigidbody> pool;
        [System.NonSerialized] PhysicsMaterial physicsMaterial;
        [System.NonSerialized] readonly Collider[] overlapBuffer = new Collider[1];

        public int ActiveCount => live?.Count ?? 0;
        public int Free => Mathf.Max(0, maxActive - ActiveCount);
        /// <summary>Объём, который сейчас «в полёте» гранулами, м³.</summary>
        public float VolumeInFlight { get; private set; }
        /// <summary>Объём, ушедший в землю вдали от куч (просыпь), м³.</summary>
        public float LostVolume { get; private set; }
        /// <summary>Сколько гранул слилось в объём за всё время (статистика).</summary>
        public int Absorbed { get; private set; }

        void Awake()
        {
            Instance = this;
            Init();
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        /// <summary>Шаблон гранулы и пул (вызывается в Awake; повторный вызов ничего не делает).</summary>
        public void Init()
        {
            if (live != null) return;
            live = new List<Live>(maxActive);
            physicsMaterial = new PhysicsMaterial("Грунт")
            {
                dynamicFriction = 0.9f,
                staticFriction = 1f,
                bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Maximum,
                bounceCombine = PhysicsMaterialCombine.Minimum,
            };
            var template = new GameObject("Гранула");
            template.SetActive(false);
            template.transform.SetParent(transform, false);
            if (mesh != null)
            {
                template.AddComponent<MeshFilter>().sharedMesh = mesh;
                var r = template.AddComponent<MeshRenderer>();
                r.sharedMaterial = material;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            var sphere = template.AddComponent<SphereCollider>();
            sphere.radius = radius;
            sphere.sharedMaterial = physicsMaterial;
            var body = template.AddComponent<Rigidbody>();
            body.mass = mass;
            body.linearDamping = 0.05f;
            body.angularDamping = 3f;           // сопротивление качению: шар не катится по куче бесконечно
            body.interpolation = RigidbodyInterpolation.None;
            body.collisionDetectionMode = CollisionDetectionMode.Discrete;
            pool = new Pool<Rigidbody>(body, transform, maxActive / 2);
        }

        /// <summary>Выпустить гранулу с порцией объёма volume. false — лимит тел исчерпан (объём остаётся у вызывающего).</summary>
        public bool Spawn(Vector3 position, Vector3 velocity, float volume)
        {
            if (live == null) Init();
            if (live.Count >= maxActive || volume <= 0f) return false;
            // Гранула не должна появиться внутри другого коллайдера (ковша, борта, соседней гранулы): решатель
            // «выталкивал» бы её с огромной скоростью. Пробуем точку и три сдвига вверх-вбок.
            var physics = gameObject.scene.GetPhysicsScene();
            bool free = false;
            for (int k = 0; k < 4 && !free; k++)
            {
                Vector3 p = position + (k == 0 ? Vector3.zero : Vector3.up * (0.12f * k) + Random.insideUnitSphere * (0.15f * k));
                if (physics.OverlapSphere(p, radius * 1.05f, overlapBuffer, ~0, QueryTriggerInteraction.Ignore) == 0) { position = p; free = true; }
            }
            if (!free) return false;
            var body = pool.Get(position, Random.rotationUniform);
            body.linearVelocity = velocity;
            body.angularVelocity = Random.insideUnitSphere * 3f;
            live.Add(new Live { body = body, volume = volume });
            VolumeInFlight += volume;
            return true;
        }

        void FixedUpdate() => Step(Time.fixedDeltaTime);

        /// <summary>Шаг слияния гранул (публичный — для проверок в PreviewScene без Play Mode).</summary>
        public void Step(float dt)
        {
            if (live == null || live.Count == 0) return;
            using (Marker.Auto())
            {
                for (int n = live.Count - 1; n >= 0; n--)
                {
                    var g = live[n];
                    g.age += dt;
                    Vector3 p = g.body.position;
                    BulkReceiver receiver = null;
                    foreach (var r in BulkReceiver.All)
                        if (r.acceptsGranules && r.Contains(p)) { receiver = r; break; }
                    Vector3 reference = receiver != null ? receiver.PointVelocity(p) : Vector3.zero;
                    float speed = (g.body.linearVelocity - reference).magnitude;
                    g.rest = speed < restSpeed || g.body.IsSleeping() ? g.rest + dt : 0f;

                    bool done = false;
                    if (p.y < -100f) { LostVolume += g.volume; done = true; }
                    else if (receiver != null)
                    {
                        if (g.rest >= containerSeconds)
                        {
                            float overflow = receiver.Add(g.volume);
                            if (overflow > 0f) ToNearestHeap(p, overflow);
                            done = true;
                        }
                    }
                    else
                    {
                        var heap = HeapAt(p);
                        if (heap != null && g.rest >= heapSeconds)
                        {
                            heap.Deposit(p, g.volume, 0.6f);
                            done = true;
                        }
                        else if (g.rest >= groundSeconds || g.age >= maxLifetime)
                        {
                            ToNearestHeap(p, g.volume);
                            done = true;
                        }
                    }

                    if (done)
                    {
                        VolumeInFlight -= g.volume;
                        Absorbed++;
                        pool.Release(g.body);
                        live.RemoveAt(n);
                    }
                    else live[n] = g;
                }
                if (live.Count == 0) VolumeInFlight = 0f;
            }
        }

        /// <summary>Куча под точкой (гранула лежит на её поверхности, а не висит в воздухе над ней).</summary>
        static SoilHeap HeapAt(Vector3 p)
        {
            foreach (var heap in SoilHeap.All)
                if (heap.ContainsXZ(p) && p.y <= heap.SurfaceY(p) + 0.6f) return heap;
            return null;
        }

        /// <summary>Объём, осевший на голой земле, «сгребается» в ближайшую кучу в радиусе sweepRadius, иначе — просыпь.</summary>
        void ToNearestHeap(Vector3 p, float volume)
        {
            if (!DepositNearest(p, volume, sweepRadius)) LostVolume += volume;
        }

        /// <summary>Положить объём в ближайшую кучу не дальше maxDistance от точки; false — куч рядом нет.</summary>
        public static bool DepositNearest(Vector3 p, float volume, float maxDistance = 14f)
        {
            SoilHeap best = null;
            float bestD = maxDistance;
            foreach (var heap in SoilHeap.All)
            {
                var c = heap.transform.position;
                float dx = Mathf.Max(0f, Mathf.Max(c.x - p.x, p.x - c.x - heap.size.x));
                float dz = Mathf.Max(0f, Mathf.Max(c.z - p.z, p.z - c.z - heap.size.y));
                float d = Mathf.Sqrt(dx * dx + dz * dz);
                if (d <= bestD) { bestD = d; best = heap; }
            }
            if (best == null) return false;
            best.Deposit(p, volume, 0.8f);
            return true;
        }

        /// <summary>Мгновенно слить все гранулы (перед сохранением/загрузкой).</summary>
        public void AbsorbAll()
        {
            if (live == null) return;
            for (int n = live.Count - 1; n >= 0; n--)
            {
                var g = live[n];
                g.rest = groundSeconds;
                live[n] = g;
            }
            for (int k = 0; k < 3 && live.Count > 0; k++) Step(0f);
            foreach (var g in live) { ToNearestHeap(g.body.position, g.volume); pool.Release(g.body); }
            live.Clear();
            VolumeInFlight = 0f;
        }
    }
}
