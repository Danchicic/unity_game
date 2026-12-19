using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using Village.Transforms;
using M = Village.EditorTools.World.VillageAssets;
using Random = System.Random;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Постройки и реквизит деревни из модульных деталей (раздел PRD «Ассеты»: модульный набор + тайловые
    /// материалы вместо тяжёлых моделей). У каждой постройки LOD0 с деталями и LOD1 «коробка + крыша».
    /// Коллайдеры — Box на стены, выпуклый Mesh на крышу (Mesh Collider только на упрощённых мешах).
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class BuildingFactory
    {
        public const int HouseVariants = 10;

        // ---------- Общая сборка ----------

        /// <summary>Создаёт объект с LODGroup: LOD0 (детальный), LOD1 (упрощённый, если есть) и отсечение.</summary>
        public static GameObject Assemble(string name, Material[] palette, MeshBuilder lod0, MeshBuilder lod1 = null,
            float lod1Height = 0.12f, float cullHeight = 0.012f)
        {
            var root = new GameObject(name);
            var levels = new System.Collections.Generic.List<LOD>();
            levels.Add(new LOD(lod1 != null ? lod1Height : cullHeight, new Renderer[] { Part(root, name + "_LOD0", palette, lod0) }));
            if (lod1 != null)
                levels.Add(new LOD(cullHeight, new Renderer[] { Part(root, name + "_LOD1", palette, lod1) }));
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(levels.ToArray());
            group.RecalculateBounds();
            return root;
        }

        static Renderer Part(GameObject root, string meshName, Material[] palette, MeshBuilder builder)
        {
            var mesh = M.SaveMesh(builder.BuildCompact(meshName, palette, out var materials), meshName);
            var go = new GameObject(meshName.Substring(meshName.LastIndexOf('_') + 1));
            go.transform.SetParent(root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            return renderer;
        }

        public static BoxCollider AddBox(GameObject go, Vector3 center, Vector3 size)
        {
            var box = go.AddComponent<BoxCollider>();
            box.center = center;
            box.size = size;
            return box;
        }

        /// <summary>Выпуклый Mesh Collider по упрощённой призме крыши.</summary>
        static void AddRoofCollider(GameObject go, string name, Vector3 baseCenter, float span, float length, float rise)
        {
            var mb = new MeshBuilder();
            mb.GableRoof(0, 0, baseCenter, span, length, rise, 0f);
            var mesh = M.SaveMesh(mb.Build(name), name);
            var collider = go.AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            collider.convex = true;
        }

        // ---------- Окна ----------

        /// <summary>Окно с рамой и наличником на стене. normal — наружу от стены, right — вдоль стены.</summary>
        static void Window(MeshBuilder mb, int glass, int trim, Vector3 center, Vector3 normal, Vector3 right, float w = 0.85f, float h = 1.2f, bool fancy = true)
        {
            var rot = Quaternion.LookRotation(-normal, Vector3.up);
            mb.Box(glass, center + normal * 0.015f, new Vector3(w, h, 0.03f), rot);
            if (trim < 0) return;
            float t = 0.1f;
            Vector3 o = normal * 0.04f;
            mb.Box(trim, center + o - right * (w + t) * 0.5f, new Vector3(t, h + 2 * t, 0.05f), rot);
            mb.Box(trim, center + o + right * (w + t) * 0.5f, new Vector3(t, h + 2 * t, 0.05f), rot);
            mb.Box(trim, center + o + Vector3.up * (h + t) * 0.5f, new Vector3(w, t, 0.05f), rot);
            mb.Box(trim, center + o - Vector3.up * (h * 0.5f + 0.05f) + normal * 0.04f, new Vector3(w + 0.3f, 0.07f, 0.14f), rot);
            mb.Box(trim, center + o + Vector3.up * (h * 0.5f), new Vector3(w * 0.5f, 0.05f, 0.03f), rot); // переплёт
            if (fancy) mb.Box(trim, center + o + Vector3.up * (h * 0.5f + 0.25f), new Vector3(w + 0.45f, 0.24f, 0.07f), rot);
        }

        // ---------- Жилой дом ----------

        /// <summary>Префаб дома-варианта: фасад с окнами смотрит на -Z (на улицу), крыльцо и дверь на +X.</summary>
        public static GameObject HousePrefab(int variant)
        {
            var rnd = new Random(1000 + variant);
            float w = Lerp(rnd, 6.5f, 9f), d = Lerp(rnd, 7.5f, 10.5f);
            const float found = 0.5f, wallH = 2.8f;
            float rise = w * Lerp(rnd, 0.36f, 0.48f);
            int frontWindows = w < 7.6f ? 3 : 4;
            var palette = new[]
            {
                M.WallPlanks(variant % 5), M.Roof((variant * 3) % 4), variant % 3 == 0 ? M.TrimBlue : M.Trim, M.Glass,
                M.Concrete, M.Brick, M.Door,
            };
            const int Wall = 0, RoofS = 1, TrimS = 2, GlassS = 3, Found = 4, BrickS = 5, DoorS = 6;
            float eave = found + wallH;

            var lod0 = new MeshBuilder();
            lod0.Box(Found, new Vector3(0, found * 0.5f, 0), new Vector3(w + 0.12f, found, d + 0.12f));
            lod0.Box(Wall, new Vector3(0, found + wallH * 0.5f, 0), new Vector3(w, wallH, d));
            lod0.GableRoof(RoofS, Wall, new Vector3(0, eave, 0), w, d, rise, 0.55f);

            float wy = found + 1.55f;
            for (int i = 0; i < frontWindows; i++)
            {
                float x = -w * 0.5f + w * (i + 0.5f) / frontWindows;
                Window(lod0, GlassS, TrimS, new Vector3(x, wy, -d * 0.5f), Vector3.back, Vector3.right);
            }
            Window(lod0, GlassS, TrimS, new Vector3(0, eave + rise * 0.38f, -d * 0.5f), Vector3.back, Vector3.right, 0.5f, 0.6f, false);
            int sideWindows = d > 9f ? 3 : 2;
            for (int i = 0; i < sideWindows; i++)
            {
                float z = -d * 0.5f + d * (i + 0.5f) / sideWindows;
                Window(lod0, GlassS, TrimS, new Vector3(-w * 0.5f, wy, z), Vector3.left, Vector3.forward);
            }
            Window(lod0, GlassS, TrimS, new Vector3(w * 0.5f, wy, -d * 0.2f), Vector3.right, Vector3.back);

            // Углы, дверь, крыльцо с навесом, труба.
            foreach (var c in new[] { new Vector2(-1, -1), new Vector2(1, -1), new Vector2(-1, 1), new Vector2(1, 1) })
                lod0.Box(TrimS, new Vector3(c.x * w * 0.5f, found + wallH * 0.5f, c.y * d * 0.5f), new Vector3(0.16f, wallH, 0.16f));
            float doorZ = d * 0.5f - 1.4f;
            lod0.Box(DoorS, new Vector3(w * 0.5f + 0.02f, found + 1.05f, doorZ), new Vector3(0.05f, 2.0f, 0.95f));
            lod0.Box(DoorS, new Vector3(w * 0.5f + 0.85f, found * 0.5f + 0.1f, doorZ), new Vector3(1.7f, found + 0.2f, 1.9f));
            lod0.Box(DoorS, new Vector3(w * 0.5f + 1.95f, 0.15f, doorZ), new Vector3(0.5f, 0.3f, 1.5f));
            lod0.Box(TrimS, new Vector3(w * 0.5f + 1.55f, found + 1.25f, doorZ - 0.85f), new Vector3(0.1f, 2.1f, 0.1f));
            lod0.Box(TrimS, new Vector3(w * 0.5f + 1.55f, found + 1.25f, doorZ + 0.85f), new Vector3(0.1f, 2.1f, 0.1f));
            lod0.Box(RoofS, new Vector3(w * 0.5f + 0.9f, found + 2.45f, doorZ), new Vector3(2.0f, 0.06f, 2.2f), Quaternion.Euler(0, 0, -12f));
            lod0.Box(BrickS, new Vector3(w * 0.16f, eave + rise * 0.55f, d * 0.12f), new Vector3(0.55f, rise + 0.9f, 0.55f));

            var lod1 = new MeshBuilder();
            lod1.Box(Wall, new Vector3(0, (found + wallH) * 0.5f, 0), new Vector3(w, found + wallH, d));
            lod1.GableRoof(RoofS, Wall, new Vector3(0, eave, 0), w, d, rise, 0.55f);
            for (int i = 0; i < frontWindows; i++)
            {
                float x = -w * 0.5f + w * (i + 0.5f) / frontWindows;
                Window(lod1, GlassS, -1, new Vector3(x, wy, -d * 0.5f), Vector3.back, Vector3.right);
            }

            var go = Assemble($"House_{variant}", palette, lod0, lod1, 0.1f, 0.01f);
            AddBox(go, new Vector3(0, eave * 0.5f, 0), new Vector3(w, eave, d));
            AddBox(go, new Vector3(w * 0.5f + 0.85f, (found + 0.2f) * 0.5f, doorZ), new Vector3(1.7f, found + 0.2f, 1.9f));
            AddRoofCollider(go, $"House_{variant}_RoofCollider", new Vector3(0, eave, 0), w, d, rise);
            Selectable(go, "Жилой дом");
            return M.SavePrefab(go, $"House_{variant}");
        }

        // ---------- Хозпостройки (префабы) ----------

        public static GameObject ShedPrefab()
        {
            var palette = new[] { M.DarkPlanks, M.Roof(3), M.Door };
            var mb = new MeshBuilder();
            mb.Box(0, new Vector3(0, 1.2f, 0), new Vector3(5f, 2.4f, 4f));
            mb.ShedRoof(1, new Vector3(0, 2.4f, 0), 5f, 4f, 0.7f, 0.3f);
            mb.Box(2, new Vector3(0.8f, 1f, -2.02f), new Vector3(1.4f, 2f, 0.05f));
            var go = Assemble("Shed", palette, mb, null, 0.1f, 0.012f);
            AddBox(go, new Vector3(0, 1.3f, 0), new Vector3(5f, 2.6f, 4f));
            return M.SavePrefab(go, "Shed");
        }

        public static GameObject BanyaPrefab()
        {
            var palette = new[] { M.WallPlanks(4), M.Roof(0), M.Door, M.Metal, M.Glass, M.Concrete };
            var mb = new MeshBuilder();
            mb.Box(5, new Vector3(0, 0.15f, 0), new Vector3(3.7f, 0.3f, 3.7f));
            mb.Box(0, new Vector3(0, 1.3f, 0), new Vector3(3.5f, 2.2f, 3.5f));
            mb.GableRoof(1, 0, new Vector3(0, 2.4f, 0), 3.5f, 3.5f, 1.3f, 0.35f);
            mb.Box(2, new Vector3(0, 1.1f, -1.77f), new Vector3(0.8f, 1.7f, 0.05f));
            mb.Box(4, new Vector3(1.77f, 1.6f, 0.3f), new Vector3(0.04f, 0.4f, 0.5f));
            mb.Cylinder(3, new Vector3(-0.8f, 2.6f, 0.6f), 0.12f, 1.6f, 8);
            var go = Assemble("Banya", palette, mb, null, 0.1f, 0.012f);
            AddBox(go, new Vector3(0, 1.2f, 0), new Vector3(3.5f, 2.4f, 3.5f));
            return M.SavePrefab(go, "Banya");
        }

        public static GameObject WellPrefab()
        {
            var palette = new[] { M.DarkPlanks, M.Roof(0), M.Metal };
            var mb = new MeshBuilder();
            mb.Box(0, new Vector3(0, 0.45f, 0), new Vector3(1.2f, 0.9f, 1.2f));
            mb.Box(0, new Vector3(-0.55f, 1.1f, 0), new Vector3(0.12f, 2.2f, 0.12f));
            mb.Box(0, new Vector3(0.55f, 1.1f, 0), new Vector3(0.12f, 2.2f, 0.12f));
            mb.GableRoof(1, 0, new Vector3(0, 2.15f, 0), 1.3f, 1.5f, 0.6f, 0.15f);
            mb.Cylinder(0, new Vector3(-0.55f, 1.45f, 0), 0.09f, 1.1f, 8, Quaternion.Euler(0, 0, -90f));
            mb.Cylinder(2, new Vector3(0.1f, 0.95f, 0), 0.16f, 0.3f, 8);
            var go = Assemble("Well", palette, mb, null, 0.1f, 0.01f);
            AddBox(go, new Vector3(0, 0.45f, 0), new Vector3(1.2f, 0.9f, 1.2f));
            Selectable(go, "Колодец");
            return M.SavePrefab(go, "Well");
        }

        public static GameObject CoopPrefab()
        {
            var palette = new[] { M.DarkPlanks, M.Roof(3), M.Door };
            var mb = new MeshBuilder();
            mb.Box(0, new Vector3(0, 0.9f, 0), new Vector3(2.4f, 1.8f, 2f));
            mb.ShedRoof(1, new Vector3(0, 1.8f, 0), 2.4f, 2f, 0.4f, 0.2f);
            mb.Box(2, new Vector3(0.6f, 0.35f, -1.01f), new Vector3(0.35f, 0.4f, 0.03f));
            mb.Box(0, new Vector3(0.6f, 0.15f, -1.45f), new Vector3(0.3f, 0.04f, 0.9f), Quaternion.Euler(-20f, 0, 0));
            var go = Assemble("Coop", palette, mb, null, 0.1f, 0.012f);
            AddBox(go, new Vector3(0, 0.9f, 0), new Vector3(2.4f, 1.8f, 2f));
            return M.SavePrefab(go, "Coop");
        }

        public static GameObject DogHousePrefab()
        {
            var palette = new[] { M.WallPlanks(0), M.Roof(0), M.Rubber };
            var mb = new MeshBuilder();
            mb.Box(0, new Vector3(0, 0.4f, 0), new Vector3(1f, 0.8f, 1.2f));
            mb.GableRoof(1, 0, new Vector3(0, 0.8f, 0), 1f, 1.2f, 0.45f, 0.1f);
            mb.Box(2, new Vector3(0, 0.3f, -0.61f), new Vector3(0.4f, 0.45f, 0.02f));
            var go = Assemble("DogHouse", palette, mb, null, 0.1f, 0.02f);
            AddBox(go, new Vector3(0, 0.55f, 0), new Vector3(1f, 1.1f, 1.2f));
            return M.SavePrefab(go, "DogHouse");
        }

        public static GameObject WoodpilePrefab()
        {
            var palette = new[] { M.Bark, M.DarkPlanks };
            var mb = new MeshBuilder();
            mb.Box(0, new Vector3(0, 0.7f, 0), new Vector3(4f, 1.4f, 0.8f));
            mb.ShedRoof(1, new Vector3(0, 1.45f, 0), 4f, 0.9f, 0.15f, 0.1f);
            var go = Assemble("Woodpile", palette, mb, null, 0.1f, 0.02f);
            AddBox(go, new Vector3(0, 0.75f, 0), new Vector3(4f, 1.5f, 0.8f));
            Selectable(go, "Поленница");
            return M.SavePrefab(go, "Woodpile");
        }

        /// <summary>Фонарный столб вдоль улицы (Capsule Collider). Свет фонарей включится с циклом дня и ночи.</summary>
        public static GameObject StreetLampPrefab()
        {
            var palette = new[] { M.DarkPlanks, M.Metal, M.Lamp };
            var mb = new MeshBuilder();
            mb.Cylinder(0, Vector3.zero, 0.13f, 7f, 8, default, false);
            mb.Box(1, new Vector3(0, 6.6f, -0.6f), new Vector3(0.06f, 0.06f, 1.2f));
            mb.Box(1, new Vector3(0, 6.5f, -1.2f), new Vector3(0.35f, 0.15f, 0.45f));
            mb.Box(2, new Vector3(0, 6.4f, -1.2f), new Vector3(0.25f, 0.05f, 0.35f));
            var go = Assemble("StreetLamp", palette, mb, null, 0.1f, 0.008f);
            var capsule = go.AddComponent<CapsuleCollider>();
            capsule.center = new Vector3(0, 3.5f, 0);
            capsule.radius = 0.15f;
            capsule.height = 7f;
            return M.SavePrefab(go, "StreetLamp");
        }

        /// <summary>Валун у дороги — статический Sphere Collider.</summary>
        public static GameObject BoulderPrefab()
        {
            var mb = new MeshBuilder();
            mb.Ellipsoid(0, new Vector3(0, 0.35f, 0), new Vector3(0.9f, 0.6f, 0.75f), 6, 9);
            var go = Assemble("Boulder", new[] { M.Gravel }, mb, null, 0.1f, 0.01f);
            var sphere = go.AddComponent<SphereCollider>();
            sphere.center = new Vector3(0, 0.35f, 0);
            sphere.radius = 0.75f;
            return M.SavePrefab(go, "Boulder");
        }

        // ---------- Динамический реквизит ----------

        public static GameObject BarrelPrefab()
        {
            var mb = new MeshBuilder();
            mb.Cylinder(0, Vector3.zero, 0.3f, 0.9f, 12);
            mb.Cylinder(1, new Vector3(0, 0.18f, 0), 0.31f, 0.05f, 12, default, false);
            mb.Cylinder(1, new Vector3(0, 0.68f, 0), 0.31f, 0.05f, 12, default, false);
            var go = Assemble("Barrel", new[] { M.PaintedBlue, M.Metal }, mb, null, 0.1f, 0.015f);
            var capsule = go.AddComponent<CapsuleCollider>();
            capsule.center = new Vector3(0, 0.45f, 0);
            capsule.radius = 0.3f;
            capsule.height = 0.9f;
            Dynamic(go, 40f);
            Selectable(go, "Бочка (Dynamic)");
            return M.SavePrefab(go, "Barrel");
        }

        /// <summary>Рулон сена: выпуклый Mesh Collider по упрощённому 10-гранному цилиндру.</summary>
        public static GameObject HayBalePrefab()
        {
            var rot = Quaternion.Euler(0, 0, 90f);
            var mb = new MeshBuilder();
            mb.Cylinder(0, new Vector3(0.6f, 0.75f, 0), 0.75f, 1.2f, 16, rot);
            var go = Assemble("HayBale", new[] { M.Hay }, mb, null, 0.1f, 0.015f);
            var simple = new MeshBuilder();
            simple.Cylinder(0, new Vector3(0.6f, 0.75f, 0), 0.75f, 1.2f, 10, rot);
            var collider = go.AddComponent<MeshCollider>();
            collider.sharedMesh = M.SaveMesh(simple.Build("HayBale_Collider"), "HayBale_Collider");
            collider.convex = true;
            Dynamic(go, 90f);
            Selectable(go, "Рулон сена (Dynamic, Mesh)");
            return M.SavePrefab(go, "HayBale");
        }

        public static GameObject CratePrefab()
        {
            var mb = new MeshBuilder();
            mb.Box(0, new Vector3(0, 0.3f, 0), new Vector3(0.6f, 0.6f, 0.6f), default, 1f, true);
            var go = Assemble("Crate", new[] { M.FenceWood }, mb, null, 0.1f, 0.015f);
            AddBox(go, new Vector3(0, 0.3f, 0), new Vector3(0.6f, 0.6f, 0.6f));
            Dynamic(go, 12f);
            Selectable(go, "Ящик (Dynamic)");
            return M.SavePrefab(go, "Crate");
        }

        /// <summary>Калитка из штакетника на HingeJoint (Dynamic): открывается, если толкнуть.</summary>
        public static GameObject GatePrefab()
        {
            const float width = 1.2f, height = 1.3f;
            var mb = new MeshBuilder();
            mb.Box(0, new Vector3(width * 0.5f, 0.35f, 0), new Vector3(width, 0.08f, 0.04f));
            mb.Box(0, new Vector3(width * 0.5f, 1.0f, 0), new Vector3(width, 0.08f, 0.04f));
            for (float x = 0.06f; x < width; x += 0.14f)
                mb.Box(0, new Vector3(x, height * 0.5f + 0.05f, 0.03f), new Vector3(0.09f, height, 0.02f));
            var go = Assemble("Gate", new[] { M.FenceWood }, mb, null, 0.1f, 0.02f);
            AddBox(go, new Vector3(width * 0.5f, height * 0.5f + 0.05f, 0.02f), new Vector3(width, height, 0.08f));
            var body = Dynamic(go, 20f);
            body.angularDamping = 2f;
            var hinge = go.AddComponent<HingeJoint>();
            hinge.anchor = Vector3.zero;
            hinge.axis = Vector3.up;
            hinge.useLimits = true;
            hinge.limits = new JointLimits { min = -100f, max = 100f };
            hinge.useSpring = true;
            hinge.spring = new JointSpring { spring = 4f, damper = 2f, targetPosition = 0f };
            Selectable(go, "Калитка (HingeJoint)");
            return M.SavePrefab(go, "Gate");
        }

        static Rigidbody Dynamic(GameObject go, float mass)
        {
            var body = go.AddComponent<Rigidbody>();
            body.mass = mass;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            return body;
        }

        static void Selectable(GameObject go, string name) => go.AddComponent<SelectableObject>().displayName = name;

        static float Lerp(Random rnd, float a, float b) => a + (b - a) * (float)rnd.NextDouble();

        // ---------- Большие постройки (в сцену, без префабов) ----------

        /// <summary>Длинное здание фермы: стены, двускатная крыша, ленточные окна, ворота в торцах.</summary>
        public static GameObject Barn(string name, string label, float width, float length, float wallH, float rise,
            Material wall, Material roof, int windowsPerSide, bool endDoors = true)
        {
            var palette = new[] { wall, roof, M.Glass, M.Door, M.Concrete };
            var lod0 = new MeshBuilder();
            lod0.Box(4, new Vector3(0, 0.15f, 0), new Vector3(width + 0.2f, 0.3f, length + 0.2f));
            lod0.Box(0, new Vector3(0, wallH * 0.5f + 0.3f, 0), new Vector3(width, wallH, length));
            lod0.GableRoof(1, 0, new Vector3(0, wallH + 0.3f, 0), width, length, rise, 0.6f);
            for (int i = 0; i < windowsPerSide; i++)
            {
                float z = -length * 0.5f + length * (i + 0.5f) / windowsPerSide;
                Window(lod0, 2, -1, new Vector3(-width * 0.5f, wallH * 0.62f + 0.3f, z), Vector3.left, Vector3.forward, 1.6f, 0.8f, false);
                Window(lod0, 2, -1, new Vector3(width * 0.5f, wallH * 0.62f + 0.3f, z), Vector3.right, Vector3.back, 1.6f, 0.8f, false);
            }
            if (endDoors)
            {
                float dw = Mathf.Min(4f, width * 0.35f), dh = Mathf.Min(3.6f, wallH * 0.9f);
                lod0.Box(3, new Vector3(0, dh * 0.5f + 0.3f, -length * 0.5f - 0.03f), new Vector3(dw, dh, 0.06f));
                lod0.Box(3, new Vector3(0, dh * 0.5f + 0.3f, length * 0.5f + 0.03f), new Vector3(dw, dh, 0.06f));
            }
            var lod1 = new MeshBuilder();
            lod1.Box(0, new Vector3(0, (wallH + 0.3f) * 0.5f, 0), new Vector3(width, wallH + 0.3f, length));
            lod1.GableRoof(1, 0, new Vector3(0, wallH + 0.3f, 0), width, length, rise, 0.6f);

            var go = Assemble(name, palette, lod0, lod1, 0.06f, 0.006f);
            AddBox(go, new Vector3(0, (wallH + 0.3f) * 0.5f, 0), new Vector3(width, wallH + 0.3f, length));
            AddRoofCollider(go, name + "_RoofCollider", new Vector3(0, wallH + 0.3f, 0), width, length, rise);
            Selectable(go, label);
            return go;
        }

        /// <summary>Навес на столбах (сенник, навес для техники, ток).</summary>
        public static GameObject Canopy(string name, string label, float width, float length, float height, Material roof, bool floor)
        {
            var palette = new[] { M.Metal, roof, M.Concrete };
            var mb = new MeshBuilder();
            if (floor) mb.Box(2, new Vector3(0, 0.1f, 0), new Vector3(width, 0.2f, length));
            var go = new GameObject(name);
            int nx = Mathf.Max(2, Mathf.RoundToInt(width / 6f) + 1), nz = Mathf.Max(2, Mathf.RoundToInt(length / 6f) + 1);
            for (int ix = 0; ix < nx; ix++)
            for (int iz = 0; iz < nz; iz++)
            {
                if (ix > 0 && ix < nx - 1 && iz > 0 && iz < nz - 1) continue;
                var p = new Vector3(-width * 0.5f + width * ix / (nx - 1), height * 0.5f, -length * 0.5f + length * iz / (nz - 1));
                mb.Box(0, p, new Vector3(0.25f, height, 0.25f));
            }
            mb.ShedRoof(1, new Vector3(0, height, 0), width, length, 1.2f, 0.5f);
            var visual = Assemble(name + "_Visual", palette, mb, null, 0.1f, 0.006f);
            visual.transform.SetParent(go.transform, false);
            for (int ix = 0; ix < nx; ix++)
            for (int iz = 0; iz < nz; iz++)
            {
                if (ix > 0 && ix < nx - 1 && iz > 0 && iz < nz - 1) continue;
                AddBox(go, new Vector3(-width * 0.5f + width * ix / (nx - 1), height * 0.5f, -length * 0.5f + length * iz / (nz - 1)), new Vector3(0.25f, height, 0.25f));
            }
            AddBox(go, new Vector3(0, height + 0.6f, 0), new Vector3(width + 1f, 0.3f, length + 1f));
            if (floor) AddBox(go, new Vector3(0, 0.1f, 0), new Vector3(width, 0.2f, length));
            Selectable(go, label);
            return go;
        }

        /// <summary>Простое здание центра (магазин, клуб, ФАП, почта) с вывеской на фасаде (-Z).</summary>
        public static GameObject PublicBuilding(string name, string sign, float width, float depth, Material wall, Material roof, Color signColor)
        {
            var palette = new[] { wall, roof, M.Glass, M.Door, M.Concrete, M.Trim };
            const float wallH = 3.4f;
            float rise = width * 0.3f;
            var lod0 = new MeshBuilder();
            lod0.Box(4, new Vector3(0, 0.2f, 0), new Vector3(width + 0.2f, 0.4f, depth + 0.2f));
            lod0.Box(0, new Vector3(0, wallH * 0.5f + 0.4f, 0), new Vector3(width, wallH, depth));
            lod0.GableRoof(1, 0, new Vector3(0, wallH + 0.4f, 0), width, depth, rise, 0.5f);
            int windows = Mathf.Max(2, Mathf.RoundToInt(width / 3f));
            for (int i = 0; i < windows; i++)
            {
                float x = -width * 0.5f + width * (i + 0.5f) / windows;
                if (Mathf.Abs(x) < 0.9f) continue;
                Window(lod0, 2, 5, new Vector3(x, 2.1f, -depth * 0.5f), Vector3.back, Vector3.right, 1.1f, 1.4f, false);
            }
            lod0.Box(3, new Vector3(0, 1.45f, -depth * 0.5f - 0.03f), new Vector3(1.2f, 2.1f, 0.06f));
            lod0.Box(4, new Vector3(0, 0.15f, -depth * 0.5f - 0.8f), new Vector3(2.4f, 0.3f, 1.4f));
            var lod1 = new MeshBuilder();
            lod1.Box(0, new Vector3(0, (wallH + 0.4f) * 0.5f, 0), new Vector3(width, wallH + 0.4f, depth));
            lod1.GableRoof(1, 0, new Vector3(0, wallH + 0.4f, 0), width, depth, rise, 0.5f);
            var go = Assemble(name, palette, lod0, lod1, 0.08f, 0.008f);
            AddBox(go, new Vector3(0, (wallH + 0.4f) * 0.5f, 0), new Vector3(width, wallH + 0.4f, depth));
            AddRoofCollider(go, name + "_RoofCollider", new Vector3(0, wallH + 0.4f, 0), width, depth, rise);
            AddSign(go.transform, sign, new Vector3(0, wallH + 0.05f, -depth * 0.5f - 0.08f), Mathf.Min(width - 1f, sign.Length * 0.55f + 1f), signColor);
            Selectable(go, sign.Length > 0 ? char.ToUpper(sign[0]) + sign.Substring(1).ToLower() : name);
            return go;
        }

        /// <summary>Вывеска: доска и надпись TextMesh (встроенный динамический шрифт с кириллицей из системы).</summary>
        public static void AddSign(Transform parent, string text, Vector3 localPos, float width, Color board)
        {
            var boardGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            boardGo.name = "Вывеска";
            UnityEngine.Object.DestroyImmediate(boardGo.GetComponent<Collider>());
            boardGo.transform.SetParent(parent, false);
            boardGo.transform.localPosition = localPos;
            boardGo.transform.localScale = new Vector3(width, 0.7f, 0.06f);
            boardGo.GetComponent<MeshRenderer>().sharedMaterial = M.Plain($"Sign_{ColorUtility.ToHtmlStringRGB(board)}", board, 0.4f);

            // TextMesh Pro: SDF-шейдер с нормальным depth test (встроенный TextMesh в URP просвечивает сквозь крышу).
            // Кириллицу добавляет динамический fallback-шрифт из TMP Essentials.
            var textGo = new GameObject("Надпись");
            textGo.transform.SetParent(parent, false);
            textGo.transform.localPosition = localPos + new Vector3(0, 0, -0.035f);
            var tmp = textGo.AddComponent<TMPro.TextMeshPro>();
            tmp.rectTransform.sizeDelta = new Vector2(width - 0.15f, 0.6f);
            tmp.text = text;
            tmp.enableAutoSizing = true;
            tmp.fontSizeMin = 1f;
            tmp.fontSizeMax = 4.5f;
            tmp.fontStyle = TMPro.FontStyles.Bold;
            tmp.alignment = TMPro.TextAlignmentOptions.Center;
            tmp.color = Color.white;
            tmp.ForceMeshUpdate();
        }

        public static void MarkStatic(GameObject go)
        {
            // Без BatchingStatic: static batching выключен ради GPU Resident Drawer.
            const StaticEditorFlags flags = StaticEditorFlags.ReflectionProbeStatic;
            foreach (var t in go.GetComponentsInChildren<Transform>(true))
                GameObjectUtility.SetStaticEditorFlags(t.gameObject, flags);
        }
    }
}
