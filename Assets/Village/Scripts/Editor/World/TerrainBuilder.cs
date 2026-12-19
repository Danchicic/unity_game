using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using L = Village.EditorTools.World.VillageLayout;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Террейн 1 536 × 1 536 м, heightmap 1 025, 4 слоя (трава, грунт, гравий, пашня) — один проход шейдера (PRD,
    /// раздел «Террейн»). Деревья — экземпляры террейна с префабами-LOD, трава — детали с процедурной текстурой.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class TerrainBuilder
    {
        public const string DataPath = VillageAssets.TerrainFolder + "/VillageTerrain.asset";
        const int HeightRes = 1025, SplatRes = 1024, DetailRes = 1024;

        public static Terrain Build(List<Rect> gardens)
        {
            var data = AssetDatabase.LoadAssetAtPath<TerrainData>(DataPath);
            if (data == null)
            {
                data = new TerrainData();
                AssetDatabase.CreateAsset(data, DataPath);
            }
            data.heightmapResolution = HeightRes;
            data.size = new Vector3(L.Size, L.TerrainHeight, L.Size);

            var heights = new float[HeightRes, HeightRes];
            for (int zi = 0; zi < HeightRes; zi++)
            for (int xi = 0; xi < HeightRes; xi++)
            {
                float x = xi / (float)(HeightRes - 1) * L.Size - L.Half;
                float z = zi / (float)(HeightRes - 1) * L.Size - L.Half;
                heights[zi, xi] = Mathf.Clamp01(L.Height(x, z) / L.TerrainHeight);
            }
            data.SetHeights(0, 0, heights);

            data.terrainLayers = VillageAssets.TerrainLayers();
            data.alphamapResolution = SplatRes;
            var splat = new float[SplatRes, SplatRes, 4];
            for (int zi = 0; zi < SplatRes; zi++)
            for (int xi = 0; xi < SplatRes; xi++)
            {
                float x = (xi + 0.5f) / SplatRes * L.Size - L.Half;
                float z = (zi + 0.5f) / SplatRes * L.Size - L.Half;
                Vector4 w = L.Splat(x, z, gardens);
                splat[zi, xi, 0] = w.x; splat[zi, xi, 1] = w.y; splat[zi, xi, 2] = w.z; splat[zi, xi, 3] = w.w;
            }
            data.SetAlphamaps(0, 0, splat);

            BuildGrass(data, gardens);
            EditorUtility.SetDirty(data);

            var go = Terrain.CreateTerrainGameObject(data);
            go.name = "Террейн";
            var terrain = go.GetComponent<Terrain>();
            terrain.materialTemplate = TerrainMaterial();
            terrain.drawInstanced = true;
            terrain.heightmapPixelError = 6f;
            terrain.basemapDistance = 260f;
            terrain.treeDistance = 650f;
            terrain.treeBillboardDistance = 650f;
            terrain.treeMaximumFullLODCount = 60;
            terrain.detailObjectDistance = 60f;
            terrain.detailObjectDensity = 1f;
            terrain.allowAutoConnect = false;
            // Рельеф в ядре плоский, а каждый каскад тени заново рисовал бы патчи террейна.
            terrain.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return terrain;
        }

        static Material TerrainMaterial()
        {
            string path = VillageAssets.MaterialsFolder + "/Terrain_Lit.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(Shader.Find("Universal Render Pipeline/Terrain/Lit"));
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.EnableKeyword("_NORMALMAP");
            return mat;
        }

        static void BuildGrass(TerrainData data, List<Rect> gardens)
        {
            data.SetDetailResolution(DetailRes, 32);
            // В новых TerrainData по умолчанию CoverageMode (0–255 — доля покрытия); нам нужно число травинок на ячейку.
            data.SetDetailScatterMode(DetailScatterMode.InstanceCountMode);
            data.wavingGrassStrength = 0.25f;
            data.wavingGrassAmount = 0.25f;
            data.wavingGrassSpeed = 0.35f;
            data.wavingGrassTint = new Color(0.75f, 0.8f, 0.65f);
            data.detailPrototypes = new[]
            {
                new DetailPrototype
                {
                    prototypeTexture = VillageAssets.GrassBladeTexture(),
                    renderMode = DetailRenderMode.Grass,
                    usePrototypeMesh = false,
                    healthyColor = new Color(0.36f, 0.52f, 0.2f),
                    dryColor = new Color(0.55f, 0.56f, 0.3f),
                    minWidth = 0.35f, maxWidth = 0.7f,
                    minHeight = 0.25f, maxHeight = 0.55f,
                    noiseSpread = 0.25f,
                },
            };
            var density = new int[DetailRes, DetailRes];
            for (int zi = 0; zi < DetailRes; zi++)
            for (int xi = 0; xi < DetailRes; xi++)
            {
                float x = (xi + 0.5f) / DetailRes * L.Size - L.Half;
                float z = (zi + 0.5f) / DetailRes * L.Size - L.Half;
                var p = new Vector2(x, z);
                if (!L.IsOpenGround(x, z, 1.5f)) continue;
                bool inGarden = false;
                foreach (var g in gardens) if (g.Contains(p)) { inGarden = true; break; }
                if (inGarden) continue;
                float n = Mathf.PerlinNoise(x * 0.03f, z * 0.03f);
                int value = L.Meadow.Contains(p) ? 10 : Mathf.RoundToInt(3 + 5 * n);
                density[zi, xi] = value;
            }
            data.SetDetailLayer(0, 0, 0, density);
        }

        // ---------- Деревья ----------
        public static void PlaceTrees(Terrain terrain, GameObject[] prototypes, List<Vector2> yardTrees)
        {
            var data = terrain.terrainData;
            var protos = new TreePrototype[prototypes.Length];
            for (int i = 0; i < prototypes.Length; i++) protos[i] = new TreePrototype { prefab = prototypes[i] };
            data.treePrototypes = protos;

            var rnd = new System.Random(42);
            var instances = new List<TreeInstance>();
            void Add(float x, float z, int proto, float scale)
            {
                instances.Add(new TreeInstance
                {
                    position = new Vector3((x + L.Half) / L.Size, 0f, (z + L.Half) / L.Size),
                    prototypeIndex = proto,
                    widthScale = scale * (0.9f + 0.2f * (float)rnd.NextDouble()),
                    heightScale = scale,
                    rotation = (float)(rnd.NextDouble() * Mathf.PI * 2),
                    color = Color.Lerp(Color.white, new Color(0.85f, 0.9f, 0.8f), (float)rnd.NextDouble()),
                    lightmapColor = Color.white,
                });
            }

            // Лес по периметру: ель, сосна, берёза; редеет к краю опушки.
            const float step = 13f;
            for (float x = -L.Half + 6; x < L.Half - 6; x += step)
            for (float z = -L.Half + 6; z < L.Half - 6; z += step)
            {
                float jx = x + ((float)rnd.NextDouble() - 0.5f) * step * 0.8f;
                float jz = z + ((float)rnd.NextDouble() - 0.5f) * step * 0.8f;
                float edge = 560f + 50f * Mathf.PerlinNoise(jx * 0.01f, jz * 0.01f);
                if (Mathf.Max(Mathf.Abs(jx), Mathf.Abs(jz)) < edge) continue;
                if (Mathf.PerlinNoise(jx * 0.02f + 11, jz * 0.02f + 5) < 0.3f) continue;
                if (!L.IsOpenGround(jx, jz, 4f)) continue;
                double r = rnd.NextDouble();
                Add(jx, jz, r < 0.55 ? 1 : r < 0.8 ? 2 : 0, 0.85f + 0.4f * (float)rnd.NextDouble());
            }

            // Берёзовые колки в полях.
            var groves = new[] { new Vector2(-420, 200), new Vector2(-380, -250), new Vector2(180, 380), new Vector2(480, 150), new Vector2(-230, 390), new Vector2(480, -180) };
            foreach (var g in groves)
            {
                int count = 30 + rnd.Next(40);
                for (int i = 0; i < count; i++)
                {
                    float a = (float)(rnd.NextDouble() * Mathf.PI * 2), d = 34f * Mathf.Sqrt((float)rnd.NextDouble());
                    float x = g.x + Mathf.Cos(a) * d, z = g.y + Mathf.Sin(a) * d;
                    if (!L.IsOpenGround(x, z, 3f)) continue;
                    Add(x, z, rnd.NextDouble() < 0.85 ? 0 : 1, 0.8f + 0.4f * (float)rnd.NextDouble());
                }
            }

            // Берёзы вдоль берега.
            for (float x = -L.Half + 20; x < L.Half - 20; x += 22f)
            {
                if (rnd.NextDouble() < 0.35) continue;
                float side = rnd.NextDouble() < 0.5 ? -1f : 1f;
                float z = L.RiverZ(x) + side * (16f + 8f * (float)rnd.NextDouble());
                if (!L.IsOpenGround(x, z, 3f)) continue;
                Add(x, z, 0, 0.9f + 0.3f * (float)rnd.NextDouble());
            }

            foreach (var p in yardTrees) Add(p.x, p.y, 3, 0.85f + 0.3f * (float)rnd.NextDouble());

            data.SetTreeInstances(instances.ToArray(), true);
            Debug.Log($"[Village] Деревьев на террейне: {instances.Count}");
        }
    }
}
