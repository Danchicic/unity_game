using System.Collections.Generic;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Правила импорта для ассетов Poly Haven (раздел PRD «Импорт-пайплайн»): нормали — Normal Map, размер 1K,
    /// mip streaming, HDRI — кубмапа. Срабатывает при каждом импорте файлов из папки ThirdParty/PolyHaven.
    /// </summary>
    public sealed class PolyHavenImportRules : AssetPostprocessor
    {
        public const string Root = "Assets/Village/ThirdParty/PolyHaven";

        public override uint GetVersion() => 2;

        void OnPreprocessTexture()
        {
            if (!assetPath.StartsWith(Root)) return;
            var importer = (TextureImporter)assetImporter;
            if (assetPath.EndsWith(".hdr"))
            {
                importer.textureShape = TextureImporterShape.TextureCube;
                importer.generateCubemap = TextureImporterGenerateCubemap.AutoCubemap;
                importer.maxTextureSize = 2048;
                importer.mipmapEnabled = true;
                return;
            }
            importer.textureType = assetPath.Contains("_nor_gl_") ? TextureImporterType.NormalMap : TextureImporterType.Default;
            importer.maxTextureSize = 1024;
            importer.streamingMipmaps = true;
            importer.anisoLevel = 4;
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
        }
    }

    /// <summary>Материалы, слои террейна и процедурные текстуры деревни. Повторные вызовы переиспользуют ассеты.</summary>
    [NoAutoStaticsCleanup]
    public static class VillageAssets
    {
        public const string Generated = "Assets/Village/Generated";
        public const string MaterialsFolder = Generated + "/Materials";
        public const string TexturesFolder = Generated + "/Textures";
        public const string MeshesFolder = Generated + "/Meshes";
        public const string PrefabsFolder = Generated + "/Prefabs";
        public const string TerrainFolder = Generated + "/Terrain";

        static readonly Dictionary<string, Material> cache = new();

        public static void ResetCache() => cache.Clear();

        public static void EnsureFolders()
        {
            foreach (var f in new[] { MaterialsFolder, TexturesFolder, MeshesFolder, PrefabsFolder, TerrainFolder })
                Directory.CreateDirectory(f);
            AssetDatabase.Refresh();
        }

        static Texture2D PhTexture(string id, string kind) =>
            AssetDatabase.LoadAssetAtPath<Texture2D>($"{PolyHavenImportRules.Root}/{id}/{id}_{kind}_1k.jpg");

        /// <summary>URP Lit с текстурами Poly Haven. tileMeters — сколько метров покрывает одна текстура.</summary>
        public static Material Textured(string name, string polyHavenId, float tileMeters, Color tint, float smoothness = 0.2f)
        {
            if (cache.TryGetValue(name, out var cached)) return cached;
            var mat = LoadOrCreate(name);
            mat.SetTexture("_BaseMap", PhTexture(polyHavenId, "diff"));
            var normal = PhTexture(polyHavenId, "nor_gl");
            mat.SetTexture("_BumpMap", normal);
            if (normal != null) mat.EnableKeyword("_NORMALMAP");
            mat.SetTextureScale("_BaseMap", Vector2.one / tileMeters);
            mat.SetColor("_BaseColor", tint);
            mat.SetFloat("_Smoothness", smoothness);
            return Finish(name, mat);
        }

        public static Material Plain(string name, Color color, float smoothness = 0.2f, float metallic = 0f, Color? emission = null)
        {
            if (cache.TryGetValue(name, out var cached)) return cached;
            var mat = LoadOrCreate(name);
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Smoothness", smoothness);
            mat.SetFloat("_Metallic", metallic);
            if (emission.HasValue)
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", emission.Value);
                mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;
            }
            return Finish(name, mat);
        }

        /// <summary>Материал с процедурной текстурой; cutout — альфа-отсечение (сетка-рабица).</summary>
        public static Material WithTexture(string name, Texture2D texture, Vector2 tiling, Color tint, bool cutout = false, float smoothness = 0.2f)
        {
            if (cache.TryGetValue(name, out var cached)) return cached;
            var mat = LoadOrCreate(name);
            mat.SetTexture("_BaseMap", texture);
            mat.SetTextureScale("_BaseMap", tiling);
            mat.SetColor("_BaseColor", tint);
            mat.SetFloat("_Smoothness", smoothness);
            if (cutout)
            {
                mat.SetFloat("_AlphaClip", 1f);
                mat.SetFloat("_Cutoff", 0.5f);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.SetFloat("_Cull", (float)CullMode.Off);
                mat.renderQueue = (int)RenderQueue.AlphaTest;
            }
            return Finish(name, mat);
        }

        // ---------- Дальние деревья ----------

        /// <summary>Порядок цветов палитры дальних деревьев: кора, береста, листва берёзы, ели, сосны, яблони.</summary>
        static Material[] TreeFarSources => new[] { Bark, BirchBark, Leaves(0), Leaves(1), Leaves(2), Leaves(3) };

        /// <summary>Один материал на дальний LOD всех деревьев: палитра 8 × 1 без мипмапов и фильтрации.</summary>
        public static Material TreeFar => WithTexture("Tree_Far", TreeFarPalette(), Vector2.one, Color.white, false, 0.1f);

        /// <summary>UV центра пикселя палитры, где лежит средний цвет материала source.</summary>
        public static Vector2 TreeFarUv(Material source)
        {
            int i = System.Array.IndexOf(TreeFarSources, source);
            return new Vector2((Mathf.Max(0, i) + 0.5f) / 8f, 0.5f);
        }

        /// <summary>
        /// Палитра: средний цвет текстуры материала × _BaseColor (кора — по пикселям диффузной карты Poly Haven,
        /// береста — по процедурной текстуре). Point-фильтр и без мипмапов — иначе соседние цвета смешаются вдали.
        /// </summary>
        static Texture2D TreeFarPalette()
        {
            string path = $"{TexturesFolder}/Tree_Far_Palette.png";
            var sources = TreeFarSources;
            var tex = new Texture2D(8, 1, TextureFormat.RGBA32, false);
            for (int i = 0; i < 8; i++)
                tex.SetPixel(i, 0, i < sources.Length ? AverageColor(sources[i]) : Color.white);
            tex.Apply();
            byte[] png = tex.EncodeToPNG();
            Object.DestroyImmediate(tex);
            if (!File.Exists(path) || !System.Linq.Enumerable.SequenceEqual(File.ReadAllBytes(path), png))
            {
                File.WriteAllBytes(path, png);
                AssetDatabase.ImportAsset(path);
            }
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            if (importer.mipmapEnabled || importer.filterMode != FilterMode.Point || importer.textureCompression != TextureImporterCompression.Uncompressed)
            {
                importer.mipmapEnabled = false;
                importer.filterMode = FilterMode.Point;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        static Color AverageColor(Material mat)
        {
            Color tint = mat.GetColor("_BaseColor");
            var texture = mat.GetTexture("_BaseMap");
            string file = texture != null ? AssetDatabase.GetAssetPath(texture) : null;
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) return new Color(tint.r, tint.g, tint.b, 1f);
            var copy = new Texture2D(2, 2);
            copy.LoadImage(File.ReadAllBytes(file));
            var pixels = copy.GetPixels32();
            Object.DestroyImmediate(copy);
            double r = 0, g = 0, b = 0;
            foreach (var p in pixels) { r += p.r; g += p.g; b += p.b; }
            double n = pixels.Length * 255.0;
            return new Color((float)(r / n) * tint.r, (float)(g / n) * tint.g, (float)(b / n) * tint.b, 1f);
        }

        static Material LoadOrCreate(string name)
        {
            string path = $"{MaterialsFolder}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;
            mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        static Material Finish(string name, Material mat)
        {
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            cache[name] = mat;
            return mat;
        }

        // ---------- Палитра деревни ----------
        public static Material WallPlanks(int variant) => variant switch
        {
            0 => Textured("Wall_Planks_Natural", "brown_planks_05", 2f, new Color(0.95f, 0.88f, 0.78f)),
            1 => Textured("Wall_Planks_Green", "brown_planks_05", 2f, new Color(0.55f, 0.72f, 0.5f)),
            2 => Textured("Wall_Planks_Blue", "brown_planks_05", 2f, new Color(0.55f, 0.68f, 0.88f)),
            3 => Textured("Wall_Planks_Yellow", "brown_planks_05", 2f, new Color(1f, 0.86f, 0.55f)),
            _ => Textured("Wall_Logs", "dark_wooden_planks", 1.6f, new Color(0.85f, 0.72f, 0.6f)),
        };

        public static Material Roof(int variant) => variant switch
        {
            0 => Textured("Roof_Iron_Grey", "corrugated_iron_02", 2f, new Color(0.75f, 0.77f, 0.78f), 0.35f),
            1 => Textured("Roof_Iron_Green", "corrugated_iron_02", 2f, new Color(0.45f, 0.62f, 0.45f), 0.35f),
            2 => Textured("Roof_Iron_Red", "corrugated_iron_02", 2f, new Color(0.72f, 0.38f, 0.32f), 0.35f),
            _ => Textured("Roof_Rusty", "rusty_corrugated_iron", 2.5f, Color.white, 0.25f),
        };

        public static Material DarkPlanks => Textured("Planks_Dark", "dark_wooden_planks", 2f, new Color(0.8f, 0.75f, 0.7f));
        public static Material FenceWood => Textured("Fence_Wood", "brown_planks_07", 1.2f, new Color(0.85f, 0.8f, 0.72f));
        public static Material Brick => Textured("Brick", "brick_4", 2f, Color.white);
        public static Material PlasterWhite => Textured("Plaster_White", "grey_plaster", 3f, new Color(0.98f, 0.97f, 0.92f));
        public static Material PlasterYellow => Textured("Plaster_Yellow", "grey_plaster", 3f, new Color(1f, 0.9f, 0.68f));
        public static Material Concrete => Textured("Concrete", "concrete", 3f, new Color(1.15f, 1.15f, 1.12f));
        public static Material Metal => Textured("Metal_Rusty", "rusty_metal_02", 2f, Color.white, 0.35f);
        public static Material Bark => Textured("Bark", "bark_brown_02", 1.5f, Color.white);
        public static Material Sand => Textured("Sand_Pile", "brown_mud_dry", 3f, new Color(1f, 0.88f, 0.62f));
        public static Material Gravel => Textured("Gravel_Pile", "gravel_floor_02", 2f, Color.white);
        public static Material Trim => Plain("Trim_White", new Color(0.93f, 0.93f, 0.9f), 0.3f);
        public static Material TrimBlue => Plain("Trim_Blue", new Color(0.35f, 0.55f, 0.85f), 0.3f);
        public static Material Glass => Plain("Window_Glass", new Color(0.12f, 0.16f, 0.2f), 0.92f);
        public static Material Door => Textured("Door_Planks", "dark_wooden_planks", 1.2f, new Color(0.55f, 0.42f, 0.32f));
        public static Material Hay => Plain("Hay", new Color(0.86f, 0.74f, 0.42f), 0.1f);
        public static Material Silage => Plain("Silage", new Color(0.42f, 0.4f, 0.22f), 0.15f);
        public static Material Manure => Plain("Manure", new Color(0.24f, 0.18f, 0.12f), 0.35f);
        public static Material Water => Plain("Water", new Color(0.2f, 0.3f, 0.32f), 0.9f);
        public static Material PaintedBlue => Plain("Painted_Blue", new Color(0.2f, 0.42f, 0.75f), 0.4f);
        public static Material PaintedRed => Plain("Painted_Red", new Color(0.78f, 0.16f, 0.14f), 0.4f);
        public static Material PaintedWhite => Plain("Painted_White", new Color(0.95f, 0.95f, 0.95f), 0.4f);
        public static Material Rubber => Plain("Rubber_Black", new Color(0.06f, 0.06f, 0.06f), 0.3f);
        public static Material Leaves(int kind) => kind switch
        {
            0 => Plain("Leaves_Birch", new Color(0.42f, 0.6f, 0.24f), 0.1f),
            1 => Plain("Leaves_Spruce", new Color(0.13f, 0.27f, 0.16f), 0.1f),
            2 => Plain("Leaves_Pine", new Color(0.2f, 0.34f, 0.18f), 0.1f),
            _ => Plain("Leaves_Apple", new Color(0.32f, 0.5f, 0.2f), 0.1f),
        };
        public static Material Vegetables(int kind) => kind == 0
            ? Plain("Veg_Cabbage", new Color(0.62f, 0.8f, 0.45f), 0.25f)
            : Plain("Veg_Potato", new Color(0.28f, 0.45f, 0.2f), 0.1f);
        public static Material BirchBark => WithTexture("Bark_Birch", BirchBarkTexture(), new Vector2(1f, 0.5f), Color.white);
        public static Material ChainLink => WithTexture("ChainLink", ChainLinkTexture(), new Vector2(1f, 1f), new Color(0.7f, 0.72f, 0.72f), cutout: true, smoothness: 0.5f);
        public static Material Villager => Plain("Villager_Clothes", new Color(0.4f, 0.47f, 0.6f), 0.25f);
        public static Material Lamp => Plain("Lamp_Warm", new Color(1f, 0.95f, 0.85f), 0.5f, 0f, new Color(1f, 0.8f, 0.5f) * 1.5f);

        // ---------- Террейн ----------
        public static TerrainLayer[] TerrainLayers() => new[]
        {
            // leafy_grass на деле бурая (опавшая листва) — подкрашиваем в летнюю зелень через remap слоя.
            Layer("TL_Grass", "leafy_grass", 4f, new Color(0.56f, 0.74f, 0.42f)),
            Layer("TL_Dirt", "brown_mud_dry", 4f, new Color(0.95f, 0.9f, 0.85f)),
            Layer("TL_Gravel", "gravel_floor_02", 3f, new Color(0.66f, 0.63f, 0.58f)),
            Layer("TL_Ploughed", "farm_soil", 5f, new Color(0.85f, 0.8f, 0.75f)),
        };

        static TerrainLayer Layer(string name, string id, float tile, Color tint)
        {
            string path = $"{TerrainFolder}/{name}.terrainlayer";
            var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(path);
            if (layer == null)
            {
                layer = new TerrainLayer();
                AssetDatabase.CreateAsset(layer, path);
            }
            layer.diffuseTexture = PhTexture(id, "diff");
            layer.normalMapTexture = PhTexture(id, "nor_gl");
            layer.tileSize = new Vector2(tile, tile);
            layer.normalScale = 1f;
            // По умолчанию гладкость берётся из альфы диффуза; у JPG альфа = 1, и земля бликует как мокрая.
            layer.smoothnessSource = TerrainLayerSmoothnessSource.ConstantOnly;
            layer.smoothness = 0.08f;
            layer.metallic = 0f;
            layer.diffuseRemapMin = Vector4.zero;
            layer.diffuseRemapMax = new Vector4(tint.r, tint.g, tint.b, 1f);
            EditorUtility.SetDirty(layer);
            return layer;
        }

        public static Material Skybox()
        {
            var cube = AssetDatabase.LoadAssetAtPath<Cubemap>($"{PolyHavenImportRules.Root}/farm_field_puresky/farm_field_puresky_2k.hdr");
            string path = $"{MaterialsFolder}/Sky_FarmField.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(Shader.Find("Skybox/Cubemap"));
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.SetTexture("_Tex", cube);
            mat.SetFloat("_Exposure", 1.1f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        // ---------- Процедурные текстуры ----------
        /// <summary>Пучок травинок с альфой для деталей террейна: у основания шире и темнее.</summary>
        public static Texture2D GrassBladeTexture() => ProceduralTexture("Grass_Blades", 128, 128, true, DrawGrass);

        static void DrawGrass(Texture2D tex, System.Random rnd)
        {
            var pixels = new Color[tex.width * tex.height];
            for (int blade = 0; blade < 14; blade++)
            {
                float baseX = (float)rnd.NextDouble() * tex.width;
                float lean = ((float)rnd.NextDouble() - 0.5f) * 30f;
                float height = tex.height * (0.55f + 0.45f * (float)rnd.NextDouble());
                float width = 2.5f + 2f * (float)rnd.NextDouble();
                for (int y = 0; y < height; y++)
                {
                    float t = y / height;
                    float cx = baseX + lean * t * t;
                    float half = width * (1f - t);
                    for (int x = Mathf.FloorToInt(cx - half); x <= Mathf.CeilToInt(cx + half); x++)
                    {
                        if (x < 0 || x >= tex.width) continue;
                        float shade = 0.65f + 0.35f * t;
                        pixels[y * tex.width + x] = new Color(shade, shade, shade, 1f);
                    }
                }
            }
            tex.SetPixels(pixels);
        }

        static Texture2D BirchBarkTexture() => ProceduralTexture("Bark_Birch", 128, 256, false, (tex, rnd) =>
        {
            var pixels = new Color[tex.width * tex.height];
            for (int i = 0; i < pixels.Length; i++)
            {
                float n = 0.88f + 0.08f * (float)rnd.NextDouble();
                pixels[i] = new Color(n, n, n * 0.97f);
            }
            for (int mark = 0; mark < 40; mark++)
            {
                int y0 = rnd.Next(tex.height), x0 = rnd.Next(tex.width);
                int len = 6 + rnd.Next(30), thick = 1 + rnd.Next(3);
                for (int dy = 0; dy < thick; dy++)
                for (int dx = 0; dx < len; dx++)
                {
                    int x = (x0 + dx) % tex.width, y = (y0 + dy) % tex.height;
                    pixels[y * tex.width + x] = new Color(0.12f, 0.11f, 0.1f);
                }
            }
            tex.SetPixels(pixels);
        });

        static Texture2D ChainLinkTexture() => ProceduralTexture("ChainLink", 64, 64, true, (tex, rnd) =>
        {
            var pixels = new Color[tex.width * tex.height];
            for (int y = 0; y < tex.height; y++)
            for (int x = 0; x < tex.width; x++)
            {
                // Ромбическая сетка: две диагонали толщиной 3 px на ячейку 32 px.
                int a = (x + y) % 32, b = (x - y + 64) % 32;
                bool wire = a < 3 || b < 3;
                pixels[y * tex.width + x] = wire ? Color.white : new Color(1, 1, 1, 0);
            }
            tex.SetPixels(pixels);
        });

        static Texture2D ProceduralTexture(string name, int w, int h, bool alpha, System.Action<Texture2D, System.Random> paint)
        {
            string path = $"{TexturesFolder}/{name}.png";
            if (!File.Exists(path))
            {
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                paint(tex, new System.Random(name.GetHashCode()));
                tex.Apply();
                File.WriteAllBytes(path, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(path);
                var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                importer.alphaIsTransparency = alpha;
                importer.wrapMode = alpha && name.StartsWith("Grass") ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        // ---------- Меши и префабы ----------
        public static Mesh SaveMesh(Mesh mesh, string name)
        {
            string path = $"{MeshesFolder}/{name}.asset";
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(mesh, path);
                return mesh;
            }
            EditorUtility.CopySerialized(mesh, existing);
            existing.name = name;
            Object.DestroyImmediate(mesh);
            return existing;
        }

        public static GameObject SavePrefab(GameObject go, string name)
        {
            string path = $"{PrefabsFolder}/{name}.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            return prefab;
        }
    }
}
