using System;
using System.Collections.Generic;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using Village.Life;
using M = Village.EditorTools.World.VillageAssets;
using Object = UnityEngine.Object;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Меши, материал и префабы животных. Все животные рисуются ОДНИМ материалом с палитровой текстурой 8×8 цветов:
    /// у каждой вершины UV указывает в центр клетки своего цвета, поэтому окрас — это меш, а не MaterialPropertyBlock
    /// (совместимо с GPU Resident Drawer и инстансингом). Тела собираются из эллипсоидов, цилиндров и коробок.
    /// Соглашения: +Z — вперёд, начало координат тела — земля под центром; голова, крылья и ноги — отдельные меши
    /// с началом в шарнире (шея, плечо, бедро), чтобы их можно было поворачивать матрицами или Transform'ами.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class AnimalFactory
    {
        // ---------- Палитра ----------

        public const int White = 0, Cream = 1, Black = 2, Grey = 3, DarkGrey = 4, RedBrown = 5, Brown = 6, DarkBrown = 7,
            Ginger = 8, Pink = 9, PinkDark = 10, Yellow = 11, Orange = 12, CombRed = 13, DuckGreen = 14, DuckBrown = 15,
            GooseGrey = 16, Wool = 17, WoolGrey = 18, Hoof = 19, Bay = 20, Chestnut = 21, Mane = 22, Horn = 23, Nose = 24,
            Tan = 25, Egg = 26, EggBrown = 27, Grain = 28, Mud = 29, Eye = 30, Wood = 31, Feed = 32;

        static readonly Color[] Colors =
        {
            new(0.93f, 0.92f, 0.88f), new(0.9f, 0.82f, 0.62f), new(0.08f, 0.08f, 0.08f), new(0.55f, 0.55f, 0.53f),
            new(0.28f, 0.28f, 0.28f), new(0.55f, 0.25f, 0.12f), new(0.45f, 0.3f, 0.18f), new(0.22f, 0.13f, 0.08f),
            new(0.85f, 0.5f, 0.2f), new(0.92f, 0.66f, 0.62f), new(0.8f, 0.45f, 0.45f), new(0.95f, 0.78f, 0.2f),
            new(0.95f, 0.55f, 0.12f), new(0.8f, 0.1f, 0.08f), new(0.08f, 0.35f, 0.2f), new(0.5f, 0.38f, 0.26f),
            new(0.6f, 0.58f, 0.54f), new(0.88f, 0.86f, 0.8f), new(0.62f, 0.6f, 0.56f), new(0.15f, 0.12f, 0.1f),
            new(0.45f, 0.24f, 0.12f), new(0.65f, 0.33f, 0.15f), new(0.1f, 0.08f, 0.07f), new(0.85f, 0.8f, 0.68f),
            new(0.35f, 0.25f, 0.25f), new(0.7f, 0.5f, 0.3f), new(0.96f, 0.93f, 0.86f), new(0.8f, 0.6f, 0.42f),
            new(0.85f, 0.72f, 0.35f), new(0.2f, 0.15f, 0.1f), new(0.03f, 0.03f, 0.03f), new(0.5f, 0.36f, 0.22f),
            new(0.75f, 0.65f, 0.35f),
        };

        const int Cells = 8, CellPx = 4;

        static Material material;

        public static void ResetCache() => material = null;

        /// <summary>Общий материал животных: URP Lit, палитровая текстура без фильтрации, инстансинг включён.</summary>
        public static Material Material
        {
            get
            {
                if (material != null) return material;
                material = M.WithTexture("Animals_Palette", PaletteTexture(), Vector2.one, Color.white, false, 0.12f);
                material.enableInstancing = true;
                EditorUtility.SetDirty(material);
                return material;
            }
        }

        static Texture2D PaletteTexture()
        {
            string path = $"{M.TexturesFolder}/Animals_Palette.png";
            int size = Cells * CellPx;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var pixels = new Color[size * size];
            for (int i = 0; i < pixels.Length; i++)
            {
                int cell = (i / size / CellPx) * Cells + (i % size) / CellPx;
                pixels[i] = cell < Colors.Length ? Colors[cell] : Color.magenta;
            }
            tex.SetPixels(pixels);
            tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            if (importer.filterMode != FilterMode.Point || importer.mipmapEnabled || importer.textureCompression != TextureImporterCompression.Uncompressed)
            {
                importer.filterMode = FilterMode.Point;
                importer.mipmapEnabled = false;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        /// <summary>UV центра клетки цвета: u = (i mod 8 + ½)/8, v = (⌊i/8⌋ + ½)/8.</summary>
        static Vector2 CellUV(int color) => new(((color % Cells) + 0.5f) / Cells, ((color / Cells) + 0.5f) / Cells);

        /// <summary>
        /// «Раскраска»: MeshBuilder собирает детали в подмеши с номером = номер цвета; здесь все подмеши сливаются
        /// в один, а UV каждой вершины ставится в клетку её цвета.
        /// </summary>
        static Mesh Paint(MeshBuilder mb, string name)
        {
            var raw = mb.Build(name);
            var vertices = raw.vertices;
            var normals = raw.normals;
            var uv = new Vector2[vertices.Length];
            var triangles = new List<int>();
            for (int s = 0; s < raw.subMeshCount; s++)
            {
                var t = raw.GetTriangles(s);
                if (t.Length == 0) continue;
                var cell = CellUV(s);
                foreach (int index in t) uv[index] = cell;
                triangles.AddRange(t);
            }
            var mesh = new Mesh { name = name };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            Object.DestroyImmediate(raw);
            return M.SaveMesh(mesh, name);
        }

        /// <summary>Лепка из примитивов с цветом; origin — куда ставится деталь (для сборки LOD1 из частей).</summary>
        sealed class Sculpt
        {
            public readonly MeshBuilder mb = new();
            public Matrix4x4 origin = Matrix4x4.identity;
            public bool low;
            int Rings => low ? 4 : 6;
            int Segs => low ? 6 : 9;

            public void Ell(int c, Vector3 center, Vector3 radii, Vector3 euler = default)
            {
                mb.Matrix = origin * Matrix4x4.TRS(center, Quaternion.Euler(euler), Vector3.one);
                mb.Ellipsoid(c, Vector3.zero, radii, Rings, Segs);
            }

            /// <summary>Цилиндр (или конус при r1 = 0) от точки a к точке b.</summary>
            public void Cyl(int c, Vector3 a, Vector3 b, float r0, float r1, int segs = 6)
            {
                Vector3 d = b - a;
                mb.Matrix = origin * Matrix4x4.TRS(a, Quaternion.FromToRotation(Vector3.up, d), Vector3.one);
                mb.Cylinder(c, Vector3.zero, r0, d.magnitude, low ? Mathf.Max(4, segs - 2) : segs, Quaternion.identity, true, 1f, r1);
            }

            public void Box(int c, Vector3 center, Vector3 size, Vector3 euler = default)
            {
                mb.Matrix = origin * Matrix4x4.TRS(center, Quaternion.Euler(euler), Vector3.one);
                mb.Box(c, Vector3.zero, size);
            }

            public Mesh Bake(string name)
            {
                mb.Matrix = Matrix4x4.identity;
                return Paint(mb, name);
            }
        }

        static Mesh Bake(string name, Action<Sculpt> draw, bool low = false)
        {
            var s = new Sculpt { low = low };
            draw(s);
            return s.Bake(name);
        }

        // ---------- Птицы ----------

        /// <summary>Окрас птицы: тело, хвост, голова, крылья, клюв, ноги.</summary>
        readonly struct BirdColors
        {
            public readonly int body, tail, head, wing, bill, leg;
            public BirdColors(int body, int tail, int head, int wing, int bill, int leg)
            { this.body = body; this.tail = tail; this.head = head; this.wing = wing; this.bill = bill; this.leg = leg; }
        }

        static FlockSystem.Species BirdSpecies(string name, string id, BirdColors[] variants, Action<Sculpt, BirdColors, int> body,
            Action<Sculpt, BirdColors, int> head, Action<Sculpt, BirdColors, bool> wing, Action<Sculpt> leg)
        {
            var sp = new FlockSystem.Species
            {
                name = name, material = Material,
                bodies = new Mesh[variants.Length], heads = new Mesh[variants.Length],
                wingsL = new Mesh[variants.Length], wingsR = new Mesh[variants.Length],
                leg = Bake($"Animal_{id}_Leg", leg),
                gait = new Vector4(0f, 0.5f, 0f, 0f),
            };
            for (int v = 0; v < variants.Length; v++)
            {
                var c = variants[v];
                int vv = v;
                sp.bodies[v] = Bake($"Animal_{id}_Body_{v}", s => body(s, c, vv));
                sp.heads[v] = Bake($"Animal_{id}_Head_{v}", s => head(s, c, vv));
                sp.wingsL[v] = Bake($"Animal_{id}_WingL_{v}", s => wing(s, c, true));
                sp.wingsR[v] = Bake($"Animal_{id}_WingR_{v}", s => wing(s, c, false));
            }
            return sp;
        }

        /// <summary>Куры: 0 — белая, 1 — рыжая, 2 — пёстрая, 3 — петух (крупный, хвост-серп, большой гребень).</summary>
        public static FlockSystem.Species Chicken()
        {
            var variants = new[]
            {
                new BirdColors(White, White, White, White, Yellow, Yellow),
                new BirdColors(RedBrown, DarkBrown, RedBrown, Brown, Yellow, Yellow),
                new BirdColors(Grey, Black, DarkGrey, DarkGrey, Yellow, Orange),
                new BirdColors(Ginger, Black, Ginger, RedBrown, Yellow, Orange),
            };
            var sp = BirdSpecies("Куры", "Chicken", variants,
                (s, c, v) =>
                {
                    s.Ell(c.body, new Vector3(0f, 0.27f, 0f), new Vector3(0.12f, 0.12f, 0.17f));
                    s.Ell(c.body, new Vector3(0f, 0.33f, 0.1f), new Vector3(0.065f, 0.085f, 0.07f), new Vector3(-20f, 0f, 0f));
                    if (v == 3)
                    {
                        s.Ell(c.tail, new Vector3(0f, 0.42f, -0.16f), new Vector3(0.03f, 0.13f, 0.08f), new Vector3(-35f, 0f, 0f));
                        s.Ell(DuckGreen, new Vector3(0f, 0.4f, -0.2f), new Vector3(0.025f, 0.11f, 0.07f), new Vector3(-60f, 0f, 0f));
                    }
                    else s.Ell(c.tail, new Vector3(0f, 0.36f, -0.15f), new Vector3(0.04f, 0.08f, 0.06f), new Vector3(-30f, 0f, 0f));
                },
                (s, c, v) =>
                {
                    // Шарнир шеи в (0; 0,33; 0,12): голова выше и впереди шарнира, при клевке поворачивается вниз.
                    s.Ell(c.body, new Vector3(0f, 0.03f, 0.01f), new Vector3(0.05f, 0.07f, 0.05f));
                    s.Ell(c.head, new Vector3(0f, 0.1f, 0.03f), new Vector3(0.045f, 0.05f, 0.055f));
                    float comb = v == 3 ? 0.075f : 0.035f;
                    s.Box(CombRed, new Vector3(0f, 0.15f + comb * 0.3f, 0.03f), new Vector3(0.016f, comb, 0.06f));
                    s.Ell(CombRed, new Vector3(0f, 0.055f, 0.07f), new Vector3(0.012f, v == 3 ? 0.03f : 0.018f, 0.012f));
                    s.Cyl(c.bill, new Vector3(0f, 0.095f, 0.075f), new Vector3(0f, 0.09f, 0.115f), 0.013f, 0f, 4);
                    s.Box(Eye, new Vector3(0.042f, 0.11f, 0.05f), new Vector3(0.01f, 0.012f, 0.012f));
                    s.Box(Eye, new Vector3(-0.042f, 0.11f, 0.05f), new Vector3(0.01f, 0.012f, 0.012f));
                },
                (s, c, left) =>
                {
                    float x = left ? -1f : 1f;
                    s.Ell(c.wing, new Vector3(0.012f * x, -0.035f, -0.08f), new Vector3(0.022f, 0.07f, 0.13f), new Vector3(10f, 0f, 0f));
                },
                s =>
                {
                    s.Cyl(Yellow, new Vector3(0f, 0f, 0f), new Vector3(0f, -0.2f, 0.01f), 0.011f, 0.009f, 5);
                    s.Box(Yellow, new Vector3(0f, -0.195f, 0.03f), new Vector3(0.05f, 0.008f, 0.07f));
                });
            sp.headPivot = new Vector3(0f, 0.33f, 0.12f);
            sp.wingPivot = new Vector3(0.105f, 0.32f, 0.06f);
            sp.hips = new[] { new Vector3(-0.045f, 0.2f, 0f), new Vector3(0.045f, 0.2f, 0f) };
            sp.legLength = 0.2f;
            sp.stride = 0.15f;
            sp.bob = 0.025f;
            sp.grazePitch = 1.5f;
            sp.nod = 0.25f;
            sp.pecks = true;
            sp.peckRate = 9f;
            sp.flap = 1.3f;
            sp.lieDrop = 0.12f;
            sp.walkSpeed = 0.45f;
            sp.runSpeed = 2.2f;
            sp.turnRate = 300f;
            sp.accel = 3f;
            sp.arrive = 0.5f;
            sp.separation = 0.4f;
            sp.neighbor = 2.5f;
            sp.wSeparation = 0.8f;
            sp.wAlignment = 0.1f;
            sp.wCohesion = 0.05f;
            sp.wFear = 1.6f;
            sp.drawDistance = 200f;
            return sp;
        }

        /// <summary>Утки: 0 — кряква (бурая, зелёная голова), 1 — белая пекинская.</summary>
        public static FlockSystem.Species Duck()
        {
            var variants = new[]
            {
                new BirdColors(DuckBrown, DarkGrey, DuckGreen, Brown, Yellow, Orange),
                new BirdColors(White, White, White, White, Orange, Orange),
            };
            var sp = BirdSpecies("Утки", "Duck", variants,
                (s, c, v) =>
                {
                    s.Ell(c.body, new Vector3(0f, 0.17f, 0f), new Vector3(0.11f, 0.09f, 0.19f));
                    s.Ell(c.tail, new Vector3(0f, 0.2f, -0.18f), new Vector3(0.05f, 0.03f, 0.06f), new Vector3(-25f, 0f, 0f));
                },
                (s, c, v) =>
                {
                    s.Ell(c.head, new Vector3(0f, 0.04f, 0f), new Vector3(0.04f, 0.07f, 0.045f));
                    s.Ell(c.head, new Vector3(0f, 0.1f, 0.03f), new Vector3(0.045f, 0.045f, 0.06f));
                    s.Box(c.bill, new Vector3(0f, 0.09f, 0.1f), new Vector3(0.04f, 0.014f, 0.06f));
                    s.Box(Eye, new Vector3(0.042f, 0.11f, 0.05f), new Vector3(0.008f, 0.01f, 0.01f));
                    s.Box(Eye, new Vector3(-0.042f, 0.11f, 0.05f), new Vector3(0.008f, 0.01f, 0.01f));
                },
                (s, c, left) =>
                {
                    float x = left ? -1f : 1f;
                    s.Ell(c.wing, new Vector3(0.01f * x, -0.02f, -0.07f), new Vector3(0.02f, 0.05f, 0.13f), new Vector3(5f, 0f, 0f));
                },
                s =>
                {
                    s.Cyl(Orange, Vector3.zero, new Vector3(0f, -0.1f, 0f), 0.01f, 0.009f, 4);
                    s.Box(Orange, new Vector3(0f, -0.097f, 0.03f), new Vector3(0.05f, 0.006f, 0.06f));
                });
            sp.headPivot = new Vector3(0f, 0.22f, 0.15f);
            sp.wingPivot = new Vector3(0.095f, 0.21f, 0.06f);
            sp.hips = new[] { new Vector3(-0.045f, 0.1f, 0f), new Vector3(0.045f, 0.1f, 0f) };
            sp.legLength = 0.1f;
            sp.stride = 0.1f;
            sp.bob = 0.015f;
            sp.grazePitch = 1.4f;
            sp.nod = 0.15f;
            sp.pecks = true;
            sp.peckRate = 5f;
            sp.flap = 1.2f;
            sp.lieDrop = 0.06f;
            sp.draft = 0.1f;
            sp.walkSpeed = 0.35f;
            sp.runSpeed = 1.5f;
            sp.turnRate = 200f;
            sp.accel = 1.5f;
            sp.arrive = 0.8f;
            sp.separation = 0.5f;
            sp.neighbor = 3f;
            sp.wSeparation = 0.8f;
            sp.wAlignment = 0.15f;
            sp.wCohesion = 0.04f;
            sp.wFear = 1.3f;
            sp.drawDistance = 220f;
            return sp;
        }

        /// <summary>Гуси: 0 — серый, 1 — белый. Длинная шея — часть «головы» с шарниром у основания шеи.</summary>
        public static FlockSystem.Species Goose()
        {
            var variants = new[]
            {
                new BirdColors(GooseGrey, DarkGrey, GooseGrey, DarkGrey, Orange, Orange),
                new BirdColors(White, White, White, White, Orange, Orange),
            };
            var sp = BirdSpecies("Гуси", "Goose", variants,
                (s, c, v) =>
                {
                    s.Ell(c.body, new Vector3(0f, 0.3f, 0f), new Vector3(0.15f, 0.13f, 0.27f));
                    s.Ell(c.body == White ? White : Cream, new Vector3(0f, 0.25f, 0.02f), new Vector3(0.13f, 0.09f, 0.22f));
                    s.Ell(c.tail, new Vector3(0f, 0.33f, -0.26f), new Vector3(0.06f, 0.04f, 0.07f), new Vector3(-25f, 0f, 0f));
                },
                (s, c, v) =>
                {
                    s.Cyl(c.head, Vector3.zero, new Vector3(0f, 0.28f, 0.05f), 0.035f, 0.028f, 6);
                    s.Ell(c.head, new Vector3(0f, 0.3f, 0.06f), new Vector3(0.042f, 0.045f, 0.07f));
                    s.Cyl(c.bill, new Vector3(0f, 0.29f, 0.11f), new Vector3(0f, 0.28f, 0.17f), 0.02f, 0.008f, 5);
                    s.Box(Eye, new Vector3(0.04f, 0.31f, 0.08f), new Vector3(0.008f, 0.01f, 0.01f));
                    s.Box(Eye, new Vector3(-0.04f, 0.31f, 0.08f), new Vector3(0.008f, 0.01f, 0.01f));
                },
                (s, c, left) =>
                {
                    float x = left ? -1f : 1f;
                    s.Ell(c.wing, new Vector3(0.015f * x, -0.03f, -0.1f), new Vector3(0.025f, 0.08f, 0.2f), new Vector3(8f, 0f, 0f));
                },
                s =>
                {
                    s.Cyl(Orange, Vector3.zero, new Vector3(0f, -0.18f, 0f), 0.014f, 0.012f, 5);
                    s.Box(Orange, new Vector3(0f, -0.177f, 0.04f), new Vector3(0.07f, 0.006f, 0.08f));
                });
            sp.headPivot = new Vector3(0f, 0.36f, 0.22f);
            sp.wingPivot = new Vector3(0.13f, 0.35f, 0.08f);
            sp.hips = new[] { new Vector3(-0.06f, 0.18f, 0f), new Vector3(0.06f, 0.18f, 0f) };
            sp.legLength = 0.18f;
            sp.stride = 0.2f;
            sp.bob = 0.02f;
            sp.grazePitch = 1.7f;
            sp.nod = 0.12f;
            sp.pecks = true;
            sp.peckRate = 3f;
            sp.flap = 1.1f;
            sp.lieDrop = 0.1f;
            sp.draft = 0.16f;
            sp.walkSpeed = 0.5f;
            sp.runSpeed = 1.8f;
            sp.turnRate = 160f;
            sp.accel = 1.5f;
            sp.arrive = 0.8f;
            sp.separation = 0.6f;
            sp.neighbor = 3f;
            sp.wSeparation = 0.9f;
            sp.wAlignment = 0.1f;
            sp.wCohesion = 0.02f;
            sp.wFear = 1.2f;
            sp.drawDistance = 240f;
            return sp;
        }

        // ---------- Стайные четвероногие ----------

        static FlockSystem.Species QuadSpecies(string name, string id, int variants, Action<Sculpt, int> body, Action<Sculpt, int> head, Action<Sculpt> leg)
        {
            var sp = new FlockSystem.Species
            {
                name = name, material = Material,
                bodies = new Mesh[variants], heads = new Mesh[variants], wingsL = new Mesh[0], wingsR = new Mesh[0],
                leg = Bake($"Animal_{id}_Leg", leg),
                gait = new Vector4(0.25f, 0.75f, 0f, 0.5f),
            };
            for (int v = 0; v < variants; v++)
            {
                int vv = v;
                sp.bodies[v] = Bake($"Animal_{id}_Body_{v}", s => body(s, vv));
                sp.heads[v] = Bake($"Animal_{id}_Head_{v}", s => head(s, vv));
            }
            return sp;
        }

        static Vector3[] Hips(float x, float y, float zFront, float zBack) => new[]
        {
            new Vector3(-x, y, zFront), new Vector3(x, y, zFront), new Vector3(-x, y, -zBack), new Vector3(x, y, -zBack),
        };

        /// <summary>Овцы: 0 — белая, 1 — серая черномордая.</summary>
        public static FlockSystem.Species Sheep()
        {
            var sp = QuadSpecies("Овцы", "Sheep", 2,
                (s, v) =>
                {
                    int wool = v == 0 ? Wool : WoolGrey;
                    s.Ell(wool, new Vector3(0f, 0.68f, 0f), new Vector3(0.29f, 0.27f, 0.46f));
                    s.Ell(wool, new Vector3(0f, 0.78f, 0.12f), new Vector3(0.25f, 0.2f, 0.3f));
                    s.Ell(wool, new Vector3(0f, 0.74f, -0.2f), new Vector3(0.26f, 0.22f, 0.3f));
                    s.Ell(wool, new Vector3(0f, 0.7f, -0.47f), new Vector3(0.06f, 0.08f, 0.06f));
                },
                (s, v) =>
                {
                    int wool = v == 0 ? Wool : WoolGrey, face = v == 0 ? Cream : Black;
                    s.Ell(wool, new Vector3(0f, 0.04f, 0.1f), new Vector3(0.13f, 0.16f, 0.16f));
                    s.Ell(face, new Vector3(0f, 0.04f, 0.33f), new Vector3(0.085f, 0.1f, 0.17f), new Vector3(15f, 0f, 0f));
                    s.Ell(face, new Vector3(0.1f, 0.1f, 0.27f), new Vector3(0.08f, 0.025f, 0.04f), new Vector3(0f, 0f, -20f));
                    s.Ell(face, new Vector3(-0.1f, 0.1f, 0.27f), new Vector3(0.08f, 0.025f, 0.04f), new Vector3(0f, 0f, 20f));
                    s.Box(Eye, new Vector3(0.07f, 0.08f, 0.38f), new Vector3(0.012f, 0.015f, 0.015f));
                    s.Box(Eye, new Vector3(-0.07f, 0.08f, 0.38f), new Vector3(0.012f, 0.015f, 0.015f));
                },
                s =>
                {
                    s.Cyl(DarkGrey, Vector3.zero, new Vector3(0f, -0.48f, 0f), 0.04f, 0.03f, 5);
                    s.Cyl(Hoof, new Vector3(0f, -0.48f, 0f), new Vector3(0f, -0.43f, 0f), 0.035f, 0.032f, 5);
                });
            sp.headPivot = new Vector3(0f, 0.7f, 0.36f);
            sp.hips = Hips(0.16f, 0.48f, 0.3f, 0.3f);
            sp.legLength = 0.48f;
            sp.stride = 0.65f;
            sp.bob = 0.02f;
            sp.grazePitch = 1.35f;
            sp.nod = 0.06f;
            sp.lieDrop = 0.36f;
            sp.walkSpeed = 0.7f;
            sp.runSpeed = 2.6f;
            sp.turnRate = 140f;
            sp.accel = 1.5f;
            sp.arrive = 1.2f;
            sp.separation = 1.15f;
            sp.neighbor = 5f;
            sp.wSeparation = 1f;
            sp.wAlignment = 0.25f;
            sp.wCohesion = 0.12f;
            sp.wFear = 1.4f;
            sp.drawDistance = 260f;
            return sp;
        }

        /// <summary>Свиньи: 0 — розовая, 1 — пятнистая.</summary>
        public static FlockSystem.Species Pig()
        {
            var sp = QuadSpecies("Свиньи", "Pig", 2,
                (s, v) =>
                {
                    s.Ell(Pink, new Vector3(0f, 0.5f, 0f), new Vector3(0.28f, 0.27f, 0.55f));
                    if (v == 1)
                    {
                        s.Ell(DarkGrey, new Vector3(0.04f, 0.58f, -0.18f), new Vector3(0.26f, 0.2f, 0.17f));
                        s.Ell(DarkGrey, new Vector3(-0.06f, 0.54f, 0.22f), new Vector3(0.26f, 0.17f, 0.12f));
                    }
                    s.Cyl(PinkDark, new Vector3(0f, 0.6f, -0.53f), new Vector3(0f, 0.68f, -0.6f), 0.02f, 0.015f, 4);
                },
                (s, v) =>
                {
                    s.Ell(Pink, new Vector3(0f, -0.02f, 0.12f), new Vector3(0.19f, 0.19f, 0.2f));
                    s.Cyl(PinkDark, new Vector3(0f, -0.06f, 0.26f), new Vector3(0f, -0.07f, 0.36f), 0.075f, 0.07f, 8);
                    s.Ell(PinkDark, new Vector3(0.12f, 0.14f, 0.12f), new Vector3(0.07f, 0.02f, 0.06f), new Vector3(20f, 0f, -30f));
                    s.Ell(PinkDark, new Vector3(-0.12f, 0.14f, 0.12f), new Vector3(0.07f, 0.02f, 0.06f), new Vector3(20f, 0f, 30f));
                    s.Box(Eye, new Vector3(0.09f, 0.05f, 0.27f), new Vector3(0.012f, 0.012f, 0.012f));
                    s.Box(Eye, new Vector3(-0.09f, 0.05f, 0.27f), new Vector3(0.012f, 0.012f, 0.012f));
                },
                s =>
                {
                    s.Cyl(Pink, Vector3.zero, new Vector3(0f, -0.3f, 0f), 0.06f, 0.045f, 5);
                    s.Cyl(Hoof, new Vector3(0f, -0.32f, 0f), new Vector3(0f, -0.28f, 0f), 0.045f, 0.045f, 5);
                });
            sp.headPivot = new Vector3(0f, 0.5f, 0.5f);
            sp.hips = Hips(0.16f, 0.32f, 0.33f, 0.33f);
            sp.legLength = 0.32f;
            sp.stride = 0.45f;
            sp.bob = 0.015f;
            sp.grazePitch = 0.9f;
            sp.nod = 0.08f;
            sp.lieDrop = 0.25f;
            sp.walkSpeed = 0.6f;
            sp.runSpeed = 2.4f;
            sp.turnRate = 130f;
            sp.accel = 1.5f;
            sp.arrive = 1f;
            sp.separation = 1.1f;
            sp.neighbor = 4f;
            sp.wSeparation = 1f;
            sp.wAlignment = 0.1f;
            sp.wCohesion = 0.06f;
            sp.wFear = 1.4f;
            sp.drawDistance = 240f;
            return sp;
        }

        /// <summary>Лошади: 0 — гнедая, 1 — рыжая. Шея и голова — одна деталь с шарниром у груди.</summary>
        public static FlockSystem.Species Horse()
        {
            var sp = QuadSpecies("Лошади", "Horse", 2,
                (s, v) =>
                {
                    int coat = v == 0 ? Bay : Chestnut;
                    s.Ell(coat, new Vector3(0f, 1.32f, 0f), new Vector3(0.3f, 0.34f, 0.8f));
                    s.Ell(coat, new Vector3(0f, 1.34f, -0.5f), new Vector3(0.29f, 0.32f, 0.35f));
                    s.Cyl(Mane, new Vector3(0f, 1.5f, -0.78f), new Vector3(0f, 0.85f, -0.98f), 0.06f, 0.03f, 5);
                },
                (s, v) =>
                {
                    int coat = v == 0 ? Bay : Chestnut;
                    s.Ell(coat, new Vector3(0f, 0.33f, 0.2f), new Vector3(0.13f, 0.4f, 0.17f), new Vector3(35f, 0f, 0f));
                    s.Ell(coat, new Vector3(0f, 0.68f, 0.62f), new Vector3(0.1f, 0.12f, 0.3f), new Vector3(40f, 0f, 0f));
                    s.Ell(Mane, new Vector3(0f, 0.45f, 0.06f), new Vector3(0.04f, 0.42f, 0.08f), new Vector3(35f, 0f, 0f));
                    s.Ell(DarkBrown, new Vector3(0f, 0.53f, 0.84f), new Vector3(0.08f, 0.08f, 0.09f), new Vector3(40f, 0f, 0f));
                    s.Ell(coat, new Vector3(0.06f, 0.87f, 0.48f), new Vector3(0.025f, 0.07f, 0.03f));
                    s.Ell(coat, new Vector3(-0.06f, 0.87f, 0.48f), new Vector3(0.025f, 0.07f, 0.03f));
                    s.Box(Eye, new Vector3(0.09f, 0.72f, 0.6f), new Vector3(0.015f, 0.02f, 0.02f));
                    s.Box(Eye, new Vector3(-0.09f, 0.72f, 0.6f), new Vector3(0.015f, 0.02f, 0.02f));
                },
                s =>
                {
                    s.Cyl(Bay, Vector3.zero, new Vector3(0f, -0.55f, 0f), 0.08f, 0.055f, 6);
                    s.Cyl(Mane, new Vector3(0f, -0.55f, 0f), new Vector3(0f, -0.95f, 0f), 0.045f, 0.045f, 6);
                    s.Cyl(Hoof, new Vector3(0f, -1.0f, 0f), new Vector3(0f, -0.93f, 0f), 0.06f, 0.055f, 6);
                });
            sp.headPivot = new Vector3(0f, 1.3f, 0.72f);
            sp.hips = Hips(0.19f, 1.0f, 0.6f, 0.6f);
            sp.legLength = 1.0f;
            sp.stride = 1.7f;
            sp.bob = 0.03f;
            sp.grazePitch = 1.75f;
            sp.nod = 0.07f;
            sp.lieDrop = 0.6f;
            sp.walkSpeed = 1f;
            sp.runSpeed = 4.5f;
            sp.turnRate = 90f;
            sp.accel = 1.5f;
            sp.arrive = 2f;
            sp.separation = 2.4f;
            sp.neighbor = 9f;
            sp.wSeparation = 1f;
            sp.wAlignment = 0.15f;
            sp.wCohesion = 0.04f;
            sp.wFear = 1.3f;
            sp.drawDistance = 320f;
            return sp;
        }

        // ---------- Животные-GameObject'ы: КРС, собаки, кошки ----------

        sealed class QuadSpec
        {
            public Vector3 headPivot;
            public Vector3[] hips;
            public float legLength, stride, bob, grazePitch, lieDrop, sitPitch;
            public float lod1Height = 0.08f, cullHeight = 0.012f;
            public Vector3 capsuleCenter;
            public float capsuleRadius, capsuleHeight;
            public Action<Sculpt> body, head, leg;
            public Vector3 tailPivot;
            public Action<Sculpt> tail;
        }

        static GameObject Quadruped(string name, QuadSpec q)
        {
            var mat = Material;
            var bodyMesh = Bake($"Animal_{name}_Body", q.body);
            var headMesh = Bake($"Animal_{name}_Head", q.head);
            var legMesh = Bake($"Animal_{name}_Leg", q.leg);
            Mesh tailMesh = q.tail != null ? Bake($"Animal_{name}_Tail", q.tail) : null;

            // LOD1: все части одним мешем в нейтральной позе, меньше полигонов.
            var lo = new Sculpt { low = true };
            q.body(lo);
            lo.origin = Matrix4x4.Translate(q.headPivot);
            q.head(lo);
            foreach (var hip in q.hips)
            {
                lo.origin = Matrix4x4.Translate(hip);
                q.leg(lo);
            }
            if (q.tail != null)
            {
                lo.origin = Matrix4x4.Translate(q.tailPivot);
                q.tail(lo);
            }
            var lodMesh = lo.Bake($"Animal_{name}_LOD1");

            var root = new GameObject(name);
            var model = new GameObject("Model").transform;
            model.SetParent(root.transform, false);
            Transform Part(string partName, Transform parent, Vector3 pos, Mesh mesh, List<Renderer> into)
            {
                var go = new GameObject(partName);
                go.transform.SetParent(parent, false);
                go.transform.localPosition = pos;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = mat;
                into?.Add(r);
                return go.transform;
            }
            var lod0 = new List<Renderer>();
            var lod1 = new List<Renderer>();
            Part("Body", model, Vector3.zero, bodyMesh, lod0);
            var headT = Part("Head", model, q.headPivot, headMesh, lod0);
            string[] legNames = { "Leg_LF", "Leg_RF", "Leg_LH", "Leg_RH" };
            var legs = new Transform[4];
            for (int i = 0; i < 4; i++) legs[i] = Part(legNames[i], model, q.hips[i], legMesh, lod0);
            Transform tailT = tailMesh != null ? Part("Tail", model, q.tailPivot, tailMesh, lod0) : null;
            Part("LOD1", model, Vector3.zero, lodMesh, lod1);

            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(q.lod1Height, lod0.ToArray()), new LOD(q.cullHeight, lod1.ToArray()) });
            group.RecalculateBounds();

            var body = root.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            var capsule = root.AddComponent<CapsuleCollider>();
            capsule.direction = 2;
            capsule.center = q.capsuleCenter;
            capsule.radius = q.capsuleRadius;
            capsule.height = q.capsuleHeight;

            var rig = root.AddComponent<QuadrupedRig>();
            rig.model = model;
            rig.head = headT;
            rig.legs = legs;
            rig.tail = tailT;
            rig.legLength = q.legLength;
            rig.stride = q.stride;
            rig.bob = q.bob;
            rig.grazePitch = q.grazePitch;
            rig.lieDrop = q.lieDrop;
            rig.sitPitch = q.sitPitch;
            return root;
        }

        /// <summary>Окрасы КРС: 0 — чёрно-пёстрая, 1 — красная степная, 2 — бурая, 3 — бык (тёмно-бурый, крупные рога).</summary>
        public static readonly string[] CattleVariantNames = { "Cow_Holstein", "Cow_Red", "Cow_Brown", "Bull" };

        public static GameObject CattlePrefab(int variant)
        {
            int coat = variant switch { 0 => Black, 1 => RedBrown, 2 => Brown, _ => DarkBrown };
            int belly = variant switch { 0 => White, 1 => White, 2 => Cream, _ => DarkBrown };
            int face = variant switch { 0 => White, 1 => RedBrown, 2 => Brown, _ => DarkBrown };
            bool bull = variant == 3;
            var q = new QuadSpec
            {
                headPivot = new Vector3(0f, 1.05f, 0.82f),
                hips = Hips(0.24f, 0.72f, 0.62f, 0.62f),
                legLength = 0.72f, stride = 1.4f, bob = 0.025f, grazePitch = 80f, lieDrop = 0.5f, sitPitch = 0f,
                lod1Height = 0.07f, cullHeight = 0.01f,
                capsuleCenter = new Vector3(0f, 0.95f, 0.1f), capsuleRadius = 0.5f, capsuleHeight = 2.4f,
                tailPivot = new Vector3(0f, 1.3f, -0.92f),
                body = s =>
                {
                    s.Ell(coat, new Vector3(0f, 1.0f, 0f), new Vector3(0.4f, 0.42f, 0.95f));
                    s.Ell(belly, new Vector3(0f, 0.86f, 0.05f), new Vector3(0.36f, 0.31f, 0.78f));
                    if (variant == 0)
                    {
                        s.Ell(White, new Vector3(0.02f, 1.06f, 0.35f), new Vector3(0.405f, 0.26f, 0.22f));
                        s.Ell(White, new Vector3(-0.03f, 1.12f, -0.45f), new Vector3(0.39f, 0.25f, 0.2f));
                    }
                    s.Ell(coat, new Vector3(0f, 1.14f, 0.55f), new Vector3(0.36f, 0.36f, 0.4f));
                    if (!bull) s.Ell(Pink, new Vector3(0f, 0.6f, -0.45f), new Vector3(0.15f, 0.12f, 0.17f));
                },
                head = s =>
                {
                    s.Ell(coat, new Vector3(0f, 0f, 0.2f), new Vector3(0.2f, 0.27f, 0.3f), new Vector3(15f, 0f, 0f));
                    s.Ell(face, new Vector3(0f, -0.05f, 0.55f), new Vector3(0.15f, 0.18f, 0.26f), new Vector3(20f, 0f, 0f));
                    s.Ell(Nose, new Vector3(0f, -0.14f, 0.78f), new Vector3(0.12f, 0.1f, 0.09f));
                    s.Ell(coat, new Vector3(0.21f, 0.06f, 0.42f), new Vector3(0.1f, 0.035f, 0.06f), new Vector3(0f, 0f, -15f));
                    s.Ell(coat, new Vector3(-0.21f, 0.06f, 0.42f), new Vector3(0.1f, 0.035f, 0.06f), new Vector3(0f, 0f, 15f));
                    float horn = bull ? 0.2f : 0.11f;
                    s.Cyl(Horn, new Vector3(0.09f, 0.1f, 0.45f), new Vector3(0.09f + horn, 0.1f + horn * 0.6f, 0.45f), bull ? 0.04f : 0.025f, 0.005f, 5);
                    s.Cyl(Horn, new Vector3(-0.09f, 0.1f, 0.45f), new Vector3(-0.09f - horn, 0.1f + horn * 0.6f, 0.45f), bull ? 0.04f : 0.025f, 0.005f, 5);
                    s.Box(Eye, new Vector3(0.13f, 0.02f, 0.55f), new Vector3(0.02f, 0.025f, 0.025f));
                    s.Box(Eye, new Vector3(-0.13f, 0.02f, 0.55f), new Vector3(0.02f, 0.025f, 0.025f));
                },
                leg = s =>
                {
                    s.Cyl(coat, new Vector3(0f, 0.05f, 0f), new Vector3(0f, -0.38f, 0f), 0.1f, 0.075f, 6);
                    s.Cyl(variant == 0 ? White : coat, new Vector3(0f, -0.38f, 0f), new Vector3(0f, -0.66f, 0f), 0.065f, 0.06f, 6);
                    s.Cyl(Hoof, new Vector3(0f, -0.72f, 0f), new Vector3(0f, -0.64f, 0f), 0.075f, 0.068f, 6);
                },
                tail = s =>
                {
                    s.Cyl(coat, Vector3.zero, new Vector3(0f, -0.75f, -0.12f), 0.03f, 0.02f, 4);
                    s.Ell(Mane, new Vector3(0f, -0.8f, -0.13f), new Vector3(0.04f, 0.09f, 0.04f));
                },
            };
            var go = Quadruped(CattleVariantNames[variant], q);
            var cattle = go.AddComponent<Cattle>();
            cattle.kind = bull ? CattleKind.Bull : CattleKind.Cow;
            cattle.rig = go.GetComponent<QuadrupedRig>();
            cattle.walkSpeed = bull ? 1.0f : 1.6f;     // стадо на прогоне идёт бодро, 1 игровая минута = 1 с
            cattle.runSpeed = bull ? 2.4f : 2.6f;
            return M.SavePrefab(go, $"Animal_{CattleVariantNames[variant]}");
        }

        /// <summary>Собаки: 0 — рыжая, 1 — чёрная с подпалом, 2 — серая.</summary>
        public static GameObject DogPrefab(int variant)
        {
            int coat = variant switch { 0 => Ginger, 1 => Black, _ => Grey };
            int muzzle = variant switch { 0 => Cream, 1 => Tan, _ => White };
            var q = new QuadSpec
            {
                headPivot = new Vector3(0f, 0.5f, 0.27f),
                hips = Hips(0.08f, 0.33f, 0.2f, 0.2f),
                legLength = 0.33f, stride = 0.55f, bob = 0.02f, grazePitch = 30f, lieDrop = 0.24f, sitPitch = 28f,
                lod1Height = 0.1f, cullHeight = 0.02f,
                capsuleCenter = new Vector3(0f, 0.42f, 0.05f), capsuleRadius = 0.17f, capsuleHeight = 0.8f,
                tailPivot = new Vector3(0f, 0.5f, -0.3f),
                body = s =>
                {
                    s.Ell(coat, new Vector3(0f, 0.43f, 0f), new Vector3(0.12f, 0.14f, 0.3f));
                    s.Ell(muzzle, new Vector3(0f, 0.38f, 0.12f), new Vector3(0.1f, 0.1f, 0.14f));
                },
                head = s =>
                {
                    s.Ell(coat, new Vector3(0f, 0.04f, 0.04f), new Vector3(0.08f, 0.1f, 0.09f));
                    s.Ell(coat, new Vector3(0f, 0.11f, 0.13f), new Vector3(0.085f, 0.085f, 0.1f));
                    s.Ell(muzzle, new Vector3(0f, 0.08f, 0.25f), new Vector3(0.05f, 0.045f, 0.08f));
                    s.Ell(Black, new Vector3(0f, 0.1f, 0.32f), new Vector3(0.02f, 0.017f, 0.015f));
                    s.Ell(coat, new Vector3(0.06f, 0.18f, 0.1f), new Vector3(0.025f, 0.06f, 0.035f), new Vector3(0f, 0f, -20f));
                    s.Ell(coat, new Vector3(-0.06f, 0.18f, 0.1f), new Vector3(0.025f, 0.06f, 0.035f), new Vector3(0f, 0f, 20f));
                    s.Box(Eye, new Vector3(0.05f, 0.13f, 0.21f), new Vector3(0.012f, 0.012f, 0.012f));
                    s.Box(Eye, new Vector3(-0.05f, 0.13f, 0.21f), new Vector3(0.012f, 0.012f, 0.012f));
                },
                leg = s =>
                {
                    s.Cyl(coat, new Vector3(0f, 0.03f, 0f), new Vector3(0f, -0.3f, 0f), 0.035f, 0.025f, 5);
                    s.Ell(muzzle, new Vector3(0f, -0.31f, 0.02f), new Vector3(0.03f, 0.02f, 0.04f));
                },
                tail = s => s.Cyl(coat, Vector3.zero, new Vector3(0f, 0.18f, -0.18f), 0.025f, 0.012f, 4),
            };
            var go = Quadruped($"Dog_{variant}", q);
            var dog = go.AddComponent<YardDog>();
            dog.rig = go.GetComponent<QuadrupedRig>();
            return M.SavePrefab(go, $"Animal_Dog_{variant}");
        }

        /// <summary>Кошки: 0 — серая, 1 — рыжая, 2 — чёрно-белая.</summary>
        public static GameObject CatPrefab(int variant)
        {
            int coat = variant switch { 0 => Grey, 1 => Ginger, _ => Black };
            int chest = variant switch { 0 => White, 1 => Cream, _ => White };
            var q = new QuadSpec
            {
                headPivot = new Vector3(0f, 0.25f, 0.15f),
                hips = Hips(0.04f, 0.15f, 0.11f, 0.11f),
                legLength = 0.15f, stride = 0.28f, bob = 0.01f, grazePitch = 20f, lieDrop = 0.11f, sitPitch = 32f,
                lod1Height = 0.12f, cullHeight = 0.03f,
                capsuleCenter = new Vector3(0f, 0.2f, 0f), capsuleRadius = 0.08f, capsuleHeight = 0.45f,
                tailPivot = new Vector3(0f, 0.22f, -0.16f),
                body = s =>
                {
                    s.Ell(coat, new Vector3(0f, 0.2f, 0f), new Vector3(0.065f, 0.075f, 0.17f));
                    s.Ell(chest, new Vector3(0f, 0.18f, 0.09f), new Vector3(0.055f, 0.06f, 0.07f));
                },
                head = s =>
                {
                    s.Ell(coat, new Vector3(0f, 0.04f, 0.03f), new Vector3(0.06f, 0.055f, 0.055f));
                    s.Ell(chest, new Vector3(0f, 0.025f, 0.075f), new Vector3(0.03f, 0.025f, 0.02f));
                    s.Cyl(coat, new Vector3(0.033f, 0.08f, 0.02f), new Vector3(0.04f, 0.12f, 0.02f), 0.02f, 0f, 4);
                    s.Cyl(coat, new Vector3(-0.033f, 0.08f, 0.02f), new Vector3(-0.04f, 0.12f, 0.02f), 0.02f, 0f, 4);
                    s.Box(Yellow, new Vector3(0.025f, 0.05f, 0.075f), new Vector3(0.012f, 0.01f, 0.006f));
                    s.Box(Yellow, new Vector3(-0.025f, 0.05f, 0.075f), new Vector3(0.012f, 0.01f, 0.006f));
                },
                leg = s =>
                {
                    s.Cyl(coat, new Vector3(0f, 0.02f, 0f), new Vector3(0f, -0.14f, 0f), 0.018f, 0.014f, 4);
                    s.Ell(chest, new Vector3(0f, -0.145f, 0.01f), new Vector3(0.016f, 0.01f, 0.022f));
                },
                tail = s => s.Cyl(coat, Vector3.zero, new Vector3(0f, 0.22f, -0.12f), 0.016f, 0.01f, 4),
            };
            var go = Quadruped($"Cat_{variant}", q);
            var cat = go.AddComponent<YardCat>();
            cat.rig = go.GetComponent<QuadrupedRig>();
            return M.SavePrefab(go, $"Animal_Cat_{variant}");
        }

        // ---------- Предметы: зерно, яйцо, корыто, лужа, загон быка ----------

        /// <summary>Кучка зерна (элемент пула): несколько приплюснутых эллипсоидов на земле.</summary>
        public static Transform GrainPrefab()
        {
            var mesh = Bake("Animal_GrainPile", s =>
            {
                var rnd = new System.Random(7);
                s.Ell(Grain, new Vector3(0f, 0.005f, 0f), new Vector3(0.09f, 0.012f, 0.08f));
                for (int i = 0; i < 6; i++)
                {
                    float a = (float)rnd.NextDouble() * Mathf.PI * 2f, r = 0.06f + 0.08f * (float)rnd.NextDouble();
                    s.Ell(Feed, new Vector3(Mathf.Cos(a) * r, 0.004f, Mathf.Sin(a) * r), new Vector3(0.035f, 0.008f, 0.03f));
                }
            }, true);
            var go = new GameObject("Зерно");
            go.layer = VillageBuilder.PropsLayer;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = Material;
            return M.SavePrefab(go, "Animal_Grain").transform;
        }

        /// <summary>Яйцо (элемент пула) — предмет, его можно взять: маленький SphereCollider.</summary>
        public static Transform EggPrefab()
        {
            var mesh = Bake("Animal_Egg", s => s.Ell(EggBrown, Vector3.zero, new Vector3(0.022f, 0.03f, 0.022f)));
            var go = new GameObject("Яйцо");
            go.layer = VillageBuilder.PropsLayer;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = Material;
            var c = go.AddComponent<SphereCollider>();
            c.radius = 0.028f;
            return M.SavePrefab(go, "Animal_Egg").transform;
        }

        /// <summary>Корыто для свиней: доски и корм внутри; Box-коллайдер.</summary>
        public static GameObject Trough(Transform parent, Vector3 position, float yaw)
        {
            var mesh = Bake("Animal_Trough", s =>
            {
                s.Box(Wood, new Vector3(0f, 0.04f, 0f), new Vector3(2.4f, 0.08f, 0.6f));
                s.Box(Wood, new Vector3(0f, 0.2f, 0.28f), new Vector3(2.4f, 0.32f, 0.05f));
                s.Box(Wood, new Vector3(0f, 0.2f, -0.28f), new Vector3(2.4f, 0.32f, 0.05f));
                s.Box(Wood, new Vector3(1.18f, 0.2f, 0f), new Vector3(0.05f, 0.32f, 0.6f));
                s.Box(Wood, new Vector3(-1.18f, 0.2f, 0f), new Vector3(0.05f, 0.32f, 0.6f));
                s.Box(Feed, new Vector3(0f, 0.2f, 0f), new Vector3(2.3f, 0.04f, 0.5f));
            });
            var go = new GameObject("Корыто");
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            go.layer = VillageBuilder.PropsLayer;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = Material;
            BuildingFactory.AddBox(go, new Vector3(0f, 0.2f, 0f), new Vector3(2.4f, 0.4f, 0.6f));
            return go;
        }

        /// <summary>Лужа грязи для свиней — плоский тёмный эллипс (без коллайдера).</summary>
        public static GameObject MudPuddle(Transform parent, Vector3 position)
        {
            var mesh = Bake("Animal_Mud", s =>
            {
                s.Ell(Mud, new Vector3(0f, 0.01f, 0f), new Vector3(2.4f, 0.03f, 1.8f));
                s.Ell(Mud, new Vector3(1.4f, 0.01f, 0.8f), new Vector3(1.2f, 0.025f, 1f));
            });
            var go = new GameObject("Лужа");
            go.transform.SetParent(parent, false);
            go.transform.position = position;
            go.layer = VillageBuilder.PropsLayer;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = Material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go;
        }

        /// <summary>
        /// Загон быка: жердевая ограда по прямоугольнику (мир; min/max — по x и z) с Box-коллайдерами сторон и
        /// NavMeshObstacle с вырезанием — запечённый до него NavMesh жители обходят.
        /// </summary>
        public static GameObject BullPen(Transform parent, Vector2 min, Vector2 max, Func<Vector2, float> height)
        {
            var go = new GameObject("Загон быка");
            go.transform.SetParent(parent, false);
            Vector2 c = (min + max) * 0.5f;
            float baseY = height(c);
            go.transform.position = new Vector3(c.x, baseY, c.y);
            Vector2 half = (max - min) * 0.5f;
            var mesh = Bake("Animal_BullPen", s =>
            {
                Vector3[] corners =
                {
                    new(-half.x, 0f, -half.y), new(half.x, 0f, -half.y), new(half.x, 0f, half.y), new(-half.x, 0f, half.y),
                };
                for (int side = 0; side < 4; side++)
                {
                    Vector3 a = corners[side], b = corners[(side + 1) % 4];
                    int posts = Mathf.CeilToInt((b - a).magnitude / 3f);
                    for (int i = 0; i <= posts; i++)
                    {
                        Vector3 p = Vector3.Lerp(a, b, i / (float)posts);
                        s.Cyl(Wood, p + Vector3.down * 0.3f, p + Vector3.up * 1.5f, 0.08f, 0.07f, 6);
                    }
                    foreach (float h in new[] { 0.45f, 0.9f, 1.35f })
                        s.Cyl(Wood, a + Vector3.up * h, b + Vector3.up * h, 0.05f, 0.05f, 5);
                }
            });
            go.layer = VillageBuilder.PropsLayer;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = Material;
            BuildingFactory.AddBox(go, new Vector3(0f, 0.75f, -half.y), new Vector3(half.x * 2f, 1.5f, 0.2f));
            BuildingFactory.AddBox(go, new Vector3(0f, 0.75f, half.y), new Vector3(half.x * 2f, 1.5f, 0.2f));
            BuildingFactory.AddBox(go, new Vector3(-half.x, 0.75f, 0f), new Vector3(0.2f, 1.5f, half.y * 2f));
            BuildingFactory.AddBox(go, new Vector3(half.x, 0.75f, 0f), new Vector3(0.2f, 1.5f, half.y * 2f));
            var obstacle = go.AddComponent<UnityEngine.AI.NavMeshObstacle>();
            obstacle.shape = UnityEngine.AI.NavMeshObstacleShape.Box;
            obstacle.center = new Vector3(0f, 1f, 0f);
            obstacle.size = new Vector3(half.x * 2f + 0.6f, 2f, half.y * 2f + 0.6f);
            obstacle.carving = true;
            obstacle.carveOnlyStationary = true;
            return go;
        }
    }
}
