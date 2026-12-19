using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Сетка высот террейна для Burst-задач. Высота между узлами — билинейная интерполяция:
    /// h = lerp(lerp(h00, h10, fx), lerp(h01, h11, fx), fz), где fx, fz — дробные части координат в клетках.
    /// </summary>
    public struct HeightGrid
    {
        public float2 origin;      // мировые x, z угла террейна
        public float cellSize;     // метров между узлами
        public int resolution;     // узлов по стороне
        public float baseY;        // мировая высота нуля террейна
        public float scaleY;       // высота террейна (heightmap хранит 0..1)

        public readonly float Sample(NativeArray<float> heights, float2 xz)
        {
            if (resolution < 2) return baseY;
            float2 g = (xz - origin) / cellSize;
            g = math.clamp(g, 0f, resolution - 1.001f);
            int2 i = (int2)math.floor(g);
            float2 f = g - i;
            int row = i.y * resolution;
            float h00 = heights[row + i.x], h10 = heights[row + i.x + 1];
            float h01 = heights[row + resolution + i.x], h11 = heights[row + resolution + i.x + 1];
            float h = math.lerp(math.lerp(h00, h10, f.x), math.lerp(h01, h11, f.x), f.y);
            return baseY + h * scaleY;
        }
    }

    /// <summary>
    /// Общие данные мира для животных: сетка высот террейна (копируется один раз на старте из TerrainData.GetHeights
    /// в NativeArray — её читают Burst-задачи стай) и снимок угроз (Threats) на текущий кадр в виде float4
    /// (x, z, радиус, 0). Обновляется раньше систем животных.
    /// </summary>
    [AutoStaticsCleanup, DefaultExecutionOrder(-40)]
    public sealed partial class AnimalWorld : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.Animals.World");
        const int MaxThreats = 64;

        public static AnimalWorld Instance { get; private set; }

        public Terrain terrain;

        NativeArray<float> heights;
        NativeArray<float4> threats;
        HeightGrid grid;

        public HeightGrid Grid => grid;
        public NativeArray<float> Heights => heights;
        public NativeArray<float4> ThreatData => threats;
        public int ThreatCount { get; private set; }

        void Awake()
        {
            Instance = this;
            if (terrain == null) terrain = Terrain.activeTerrain;
            threats = new NativeArray<float4>(MaxThreats, Allocator.Persistent);
            if (terrain != null && terrain.terrainData != null)
            {
                var data = terrain.terrainData;
                int res = data.heightmapResolution;
                var src = data.GetHeights(0, 0, res, res);     // [z, x], 0..1
                heights = new NativeArray<float>(res * res, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                for (int z = 0; z < res; z++)
                for (int x = 0; x < res; x++)
                    heights[z * res + x] = src[z, x];
                Vector3 pos = terrain.transform.position;
                grid = new HeightGrid
                {
                    origin = new float2(pos.x, pos.z), cellSize = data.size.x / (res - 1), resolution = res,
                    baseY = pos.y, scaleY = data.size.y,
                };
            }
            else
            {
                heights = new NativeArray<float>(1, Allocator.Persistent);
                grid = new HeightGrid { resolution = 0 };
            }
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (heights.IsCreated) heights.Dispose();
            if (threats.IsCreated) threats.Dispose();
        }

        void Update()
        {
            using (Marker.Auto())
            {
                int n = 0;
                var all = Threats.All;
                for (int i = 0; i < all.Count && n < MaxThreats; i++)
                {
                    var s = all[i];
                    if (s.transform == null || s.radius <= 0f || !s.transform.gameObject.activeInHierarchy) continue;
                    Vector3 p = s.transform.position;
                    threats[n++] = new float4(p.x, p.z, s.radius, 0f);
                }
                ThreatCount = n;
            }
        }

        /// <summary>Высота земли в точке (для объектов на главном потоке).</summary>
        public float Height(Vector3 p) => terrain != null ? terrain.SampleHeight(p) + terrain.transform.position.y : grid.Sample(heights, new float2(p.x, p.z));

        /// <summary>Высота земли без экземпляра AnimalWorld (fallback — активный террейн).</summary>
        public static float GroundHeight(Vector3 p)
        {
            if (Instance != null) return Instance.Height(p);
            var t = Terrain.activeTerrain;
            return t != null ? t.SampleHeight(p) + t.transform.position.y : p.y;
        }
    }
}
