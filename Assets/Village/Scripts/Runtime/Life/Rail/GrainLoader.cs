using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Core;

namespace Village.Life
{
    /// <summary>
    /// Загрузочная труба («хобот») элеватора: пока идёт погрузка, из её устья сыплются комочки зерна. Комочки — частые
    /// короткоживущие объекты, поэтому они берутся из пула и возвращаются в него, когда долетели до горки
    /// (никаких Instantiate/Destroy в игровом цикле). Полёт — свободное падение: v += g·Δt, y += v·Δt.
    /// Пыль над люком — ParticleSystem, её интенсивность включается вместе с потоком.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class GrainLoader : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.GrainLoader");

        public Transform dropPrefab;
        public int prewarm = 80;
        public float dropsPerSecond = 40f;
        [Tooltip("Разброс струи по горизонтали, м.")]
        public float spread = 0.14f;
        public float exitSpeed = 2f;
        public ParticleSystem dust;
        public float dustRate = 30f;
        [Tooltip("Сплошная струя: меш единичной длины вниз от устья, масштаб по Y = высота падения.")]
        public Transform stream;

        struct Drop
        {
            public Transform t;
            public Vector3 v;
            public float floorY;
        }

        Pool<Transform> pool;
        readonly List<Drop> drops = new();
        bool pouring;
        float surfaceY, accumulator;
        System.Random random = new(5);

        public bool Pouring => pouring;
        public int ActiveDrops => drops.Count;

        void Awake()
        {
            if (dropPrefab != null) pool = new Pool<Transform>(dropPrefab, transform, prewarm);
            SetDust(false);
            if (stream != null) stream.gameObject.SetActive(false);
        }

        /// <summary>Сыпать до высоты surfaceY (верх горки в хоппере, мир).</summary>
        public void Pour(float surface)
        {
            surfaceY = surface;
            if (!pouring) SetDust(true);
            pouring = true;
            if (stream != null)
            {
                if (!stream.gameObject.activeSelf) stream.gameObject.SetActive(true);
                var scale = stream.localScale;
                stream.localScale = new Vector3(scale.x, Mathf.Max(0.05f, transform.position.y - surface), scale.z);
            }
            if (dust != null)
            {
                var p = dust.transform.position;
                dust.transform.position = new Vector3(p.x, surface, p.z);
            }
        }

        public void Stop()
        {
            if (pouring) SetDust(false);
            pouring = false;
            if (stream != null) stream.gameObject.SetActive(false);
        }

        void SetDust(bool on)
        {
            if (dust == null) return;
            var em = dust.emission;
            em.rateOverTime = on ? dustRate : 0f;
        }

        void Update()
        {
            using (Marker.Auto())
            {
                float dt = Time.deltaTime;
                if (dt <= 0f || pool == null) return;
                Vector3 mouth = transform.position;

                if (pouring)
                {
                    accumulator += dt * dropsPerSecond;
                    while (accumulator >= 1f)
                    {
                        accumulator -= 1f;
                        var offset = new Vector3(Rand() * spread, 0f, Rand() * spread);
                        var rot = Quaternion.Euler(Rand() * 180f, Rand() * 180f, 0f);
                        var t = pool.Get(mouth + offset, rot);
                        drops.Add(new Drop { t = t, v = new Vector3(0f, -exitSpeed * (0.8f + 0.2f * Rand()), 0f), floorY = surfaceY });
                    }
                }

                Vector3 g = Physics.gravity;
                for (int i = drops.Count - 1; i >= 0; i--)
                {
                    var d = drops[i];
                    d.v += g * dt;                      // свободное падение
                    Vector3 p = d.t.position + d.v * dt;
                    if (p.y <= d.floorY)
                    {
                        pool.Release(d.t);
                        drops[i] = drops[^1];
                        drops.RemoveAt(drops.Count - 1);
                        continue;
                    }
                    d.t.position = p;
                    drops[i] = d;
                }
            }
        }

        float Rand() => (float)(random.NextDouble() * 2.0 - 1.0);
    }
}
