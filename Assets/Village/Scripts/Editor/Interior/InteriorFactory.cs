using System.Collections.Generic;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Village.EditorTools.World;
using Village.Interior;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.Interior
{
    /// <summary>
    /// Мебель, предметы, физматериалы и рама портала для горницы (сцена 02_House) и крыльца деревни.
    /// Все размеры в метрах, начало координат детали — на полу (низ), «лицо» шкафов и рамы — +Z.
    /// Массы и материалы — по PRD: мебель 4–70 кг, мелочь 5 г – 3 кг, мелочь — Continuous Dynamic.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class InteriorFactory
    {
        public const string PhysicsFolder = M.Generated + "/Physics";
        public const string PortalMaterialPath = M.MaterialsFolder + "/Portal_View.mat";

        static readonly Dictionary<string, (Mesh mesh, Material[] materials)> meshes = new();

        /// <summary>Сбросить кэш мешей перед новой сборкой.</summary>
        public static void Begin()
        {
            meshes.Clear();
            Directory.CreateDirectory(PhysicsFolder);
            AssetDatabase.Refresh();
        }

        // ---------- Материалы ----------

        public static Material Logs => M.Textured("Interior_Logs", "brown_planks_07", 1.0f, new Color(0.86f, 0.7f, 0.54f));
        public static Material Floor => M.Textured("Interior_Floor", "dark_wooden_planks", 1.6f, new Color(0.78f, 0.64f, 0.5f));
        public static Material Ceiling => M.Textured("Interior_Ceiling", "brown_planks_05", 1.4f, new Color(0.92f, 0.84f, 0.72f));
        public static Material Wood => M.Textured("Interior_Wood", "brown_planks_05", 0.8f, new Color(0.82f, 0.62f, 0.44f));
        public static Material WoodDark => M.Textured("Interior_WoodDark", "dark_wooden_planks", 0.8f, new Color(0.62f, 0.46f, 0.36f));
        public static Material Whitewash => M.PlasterWhite;
        public static Material Soot => M.Plain("Interior_Soot", new Color(0.06f, 0.05f, 0.05f), 0.1f);
        public static Material Flame => M.Plain("Interior_Flame", new Color(1f, 0.5f, 0.15f), 0f, 0f, new Color(1f, 0.45f, 0.1f) * 3f);
        public static Material Bulb => M.Plain("Interior_Bulb", new Color(1f, 0.96f, 0.88f), 0.5f, 0f, new Color(1f, 0.8f, 0.55f) * 2f);
        public static Material Ceramic => M.Plain("Interior_Ceramic", new Color(0.93f, 0.93f, 0.9f), 0.75f);
        public static Material CeramicBlue => M.Plain("Interior_CeramicBlue", new Color(0.3f, 0.45f, 0.8f), 0.75f);
        public static Material Paper => M.Plain("Interior_Paper", new Color(0.96f, 0.95f, 0.9f), 0.1f);
        public static Material Newspaper => M.Plain("Interior_Newspaper", new Color(0.78f, 0.78f, 0.74f), 0.1f);
        public static Material CastIron => M.Plain("Interior_CastIron", new Color(0.11f, 0.11f, 0.11f), 0.35f, 0.6f);
        public static Material AppleRed => M.Plain("Interior_AppleRed", new Color(0.75f, 0.12f, 0.1f), 0.6f);
        public static Material AppleGreen => M.Plain("Interior_AppleGreen", new Color(0.55f, 0.75f, 0.2f), 0.6f);
        public static Material Yarn => M.Plain("Interior_Yarn", new Color(0.78f, 0.22f, 0.3f), 0.05f);
        public static Material Jam => M.Plain("Interior_Jam", new Color(0.45f, 0.04f, 0.08f), 0.85f);
        public static Material Lid => M.Plain("Interior_Lid", new Color(0.8f, 0.7f, 0.2f), 0.6f, 0.8f);
        public static Material Fabric => M.Plain("Interior_Blanket", new Color(0.62f, 0.16f, 0.16f), 0.1f);
        public static Material Linen => M.Plain("Interior_Linen", new Color(0.95f, 0.94f, 0.9f), 0.1f);
        public static Material Rug => M.Plain("Interior_Rug", new Color(0.5f, 0.28f, 0.2f), 0.05f);
        public static Material Plastic => M.Plain("Interior_Plastic", new Color(0.92f, 0.92f, 0.88f), 0.5f);
        public static Material Blade => M.Plain("Interior_FanBlade", new Color(0.55f, 0.75f, 0.9f), 0.6f);
        public static Material Chrome => M.Plain("Interior_Chrome", new Color(0.8f, 0.8f, 0.82f), 0.85f, 1f);
        public static Material BlindsSlat => M.Plain("Interior_Blinds", new Color(0.93f, 0.93f, 0.9f), 0.55f, 0.3f);
        public static Material SwitchKey => M.Plain("Interior_SwitchKey", new Color(0.98f, 0.97f, 0.94f), 0.6f);
        public static Material Grass => M.Textured("Interior_Grass", "leafy_grass", 2f, Color.white);
        public static Material BookRed => M.Plain("Interior_BookRed", new Color(0.55f, 0.12f, 0.1f), 0.3f);
        public static Material BookGreen => M.Plain("Interior_BookGreen", new Color(0.15f, 0.38f, 0.22f), 0.3f);
        public static Material BookBlue => M.Plain("Interior_BookBlue", new Color(0.14f, 0.22f, 0.45f), 0.3f);

        /// <summary>Двусторонний материал (абажур, ленточки) — видна и изнанка.</summary>
        public static Material TwoSided(string name, Color color)
        {
            var mat = M.Plain(name, color, 0.2f);
            mat.SetFloat("_Cull", (float)CullMode.Off);
            mat.doubleSidedGI = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        public static Material Shade => TwoSided("Interior_Shade", new Color(0.88f, 0.48f, 0.22f));
        public static Material Ribbon => TwoSided("Interior_Ribbon", new Color(0.95f, 0.28f, 0.22f));

        /// <summary>Прозрачное стекло URP Lit (тени не отбрасывает — свет из окна проходит).</summary>
        public static Material ClearGlass
        {
            get
            {
                var mat = M.Plain("Interior_GlassClear", new Color(0.75f, 0.85f, 0.9f, 0.16f), 0.95f);
                mat.SetFloat("_Surface", 1f);
                mat.SetFloat("_Blend", 0f);
                mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                mat.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
                mat.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
                mat.SetFloat("_ZWrite", 0f);
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = (int)RenderQueue.Transparent;
                EditorUtility.SetDirty(mat);
                return mat;
            }
        }

        public static Material PortalMaterial()
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(PortalMaterialPath);
            if (mat == null)
            {
                mat = new Material(Shader.Find("Village/PortalView"));
                AssetDatabase.CreateAsset(mat, PortalMaterialPath);
            }
            mat.SetColor("_EdgeColor", new Color(1f, 0.72f, 0.38f));
            EditorUtility.SetDirty(mat);
            return mat;
        }

        // ---------- Физматериалы ----------

        public static PhysicsMaterial PhysWood => Phys("Phys_Wood", 0.45f, 0.55f, 0.05f);
        public static PhysicsMaterial PhysFloor => Phys("Phys_Floor", 0.5f, 0.6f, 0f);
        public static PhysicsMaterial PhysCeramic => Phys("Phys_Ceramic", 0.3f, 0.35f, 0.2f);
        public static PhysicsMaterial PhysPaper => Phys("Phys_Paper", 0.55f, 0.7f, 0f);
        public static PhysicsMaterial PhysApple => Phys("Phys_Apple", 0.5f, 0.6f, 0.35f);
        public static PhysicsMaterial PhysIron => Phys("Phys_CastIron", 0.35f, 0.4f, 0.05f);
        public static PhysicsMaterial PhysYarn => Phys("Phys_Yarn", 0.8f, 0.9f, 0.1f);
        public static PhysicsMaterial PhysGlass => Phys("Phys_Glass", 0.25f, 0.3f, 0.15f);

        static PhysicsMaterial Phys(string name, float dynamic, float stat, float bounce)
        {
            string path = $"{PhysicsFolder}/{name}.asset";
            var mat = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(path);
            if (mat == null)
            {
                mat = new PhysicsMaterial(name);
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.dynamicFriction = dynamic;
            mat.staticFriction = stat;
            mat.bounciness = bounce;
            mat.frictionCombine = PhysicsMaterialCombine.Average;
            mat.bounceCombine = PhysicsMaterialCombine.Maximum;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        // ---------- Общие помощники ----------

        /// <summary>Видимая часть: меш из MeshBuilder (кэшируется по имени) на дочернем объекте.</summary>
        public static GameObject Visual(string name, Transform parent, string meshName, Material[] palette, System.Action<MeshBuilder> build,
            bool castShadows = true)
        {
            if (!meshes.TryGetValue(meshName, out var cached))
            {
                var mb = new MeshBuilder();
                build(mb);
                var mesh = M.SaveMesh(mb.BuildCompact(meshName, palette, out var materials), meshName);
                cached = (mesh, materials);
                meshes[meshName] = cached;
            }
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = cached.mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterials = cached.materials;
            if (!castShadows) r.shadowCastingMode = ShadowCastingMode.Off;
            return go;
        }

        public static BoxCollider Box(GameObject go, Vector3 center, Vector3 size, PhysicsMaterial pm = null)
        {
            var c = go.AddComponent<BoxCollider>();
            c.center = center;
            c.size = size;
            c.sharedMaterial = pm;
            return c;
        }

        public static Rigidbody Body(GameObject go, float mass, bool small, float linearDamping = 0.05f, float angularDamping = 0.1f)
        {
            var rb = go.AddComponent<Rigidbody>();
            rb.mass = mass;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = small ? CollisionDetectionMode.ContinuousDynamic : CollisionDetectionMode.Discrete;
            rb.linearDamping = linearDamping;
            rb.angularDamping = angularDamping;
            // Житель толкает тела импульсом 2,5 Н·с (VillagerController): листу в 5 г это дало бы Δv = 500 м/с.
            if (small) rb.maxLinearVelocity = 12f;
            return rb;
        }

        static Grabbable Grab(GameObject go, string id, string title, float sail, Cabinet container = null)
        {
            var g = go.AddComponent<Grabbable>();
            g.id = id;
            g.title = title;
            g.sail = sail;
            g.container = container;
            return g;
        }

        static GameObject Root(string name, Transform parent, Vector3 localPos, float yaw)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.SetLocalPositionAndRotation(localPos, Quaternion.Euler(0f, yaw, 0f));
            return go;
        }

        // ---------- Мебель ----------

        /// <summary>Обеденный стол 1,4×0,8 м, 22 кг: столешница + две пары ножек = 3 Box-коллайдера.</summary>
        public static Grabbable Table(Transform parent, Vector3 pos, float yaw)
        {
            var go = Root("Стол (22 кг)", parent, pos, yaw);
            Visual("Вид", go.transform, "House_Table", new[] { Wood }, mb =>
            {
                mb.Box(0, new Vector3(0f, 0.735f, 0f), new Vector3(1.4f, 0.05f, 0.8f), default, 1f, true);
                mb.Box(0, new Vector3(0f, 0.66f, 0.33f), new Vector3(1.2f, 0.1f, 0.03f));
                mb.Box(0, new Vector3(0f, 0.66f, -0.33f), new Vector3(1.2f, 0.1f, 0.03f));
                foreach (var c in Corners(0.62f, 0.32f))
                    mb.Box(0, new Vector3(c.x, 0.355f, c.y), new Vector3(0.06f, 0.71f, 0.06f));
            });
            Box(go, new Vector3(0f, 0.735f, 0f), new Vector3(1.4f, 0.05f, 0.8f), PhysWood);
            Box(go, new Vector3(0.62f, 0.355f, 0f), new Vector3(0.06f, 0.71f, 0.7f), PhysWood);
            Box(go, new Vector3(-0.62f, 0.355f, 0f), new Vector3(0.06f, 0.71f, 0.7f), PhysWood);
            Body(go, 22f, false, 0.2f, 0.5f);
            return Grab(go, "table", "стол", 0.3f);
        }

        /// <summary>Лавка 1,6 м, 14 кг.</summary>
        public static Grabbable Bench(Transform parent, string id, Vector3 pos, float yaw)
        {
            var go = Root("Лавка (14 кг)", parent, pos, yaw);
            Visual("Вид", go.transform, "House_Bench", new[] { Wood }, mb =>
            {
                mb.Box(0, new Vector3(0f, 0.43f, 0f), new Vector3(1.6f, 0.05f, 0.3f), default, 1f, true);
                mb.Box(0, new Vector3(0.65f, 0.2f, 0f), new Vector3(0.05f, 0.4f, 0.26f));
                mb.Box(0, new Vector3(-0.65f, 0.2f, 0f), new Vector3(0.05f, 0.4f, 0.26f));
                mb.Box(0, new Vector3(0f, 0.12f, 0f), new Vector3(1.25f, 0.06f, 0.03f));
            });
            Box(go, new Vector3(0f, 0.43f, 0f), new Vector3(1.6f, 0.05f, 0.3f), PhysWood);
            Box(go, new Vector3(0.65f, 0.2f, 0f), new Vector3(0.05f, 0.4f, 0.26f), PhysWood);
            Box(go, new Vector3(-0.65f, 0.2f, 0f), new Vector3(0.05f, 0.4f, 0.26f), PhysWood);
            Body(go, 14f, false, 0.2f, 0.5f);
            return Grab(go, id, "лавка", 0.1f);
        }

        /// <summary>Табуретка 5 кг: сиденье + «ножки» одним боксом.</summary>
        public static Grabbable Stool(Transform parent, string id, Vector3 pos, float yaw)
        {
            var go = Root("Табуретка (5 кг)", parent, pos, yaw);
            Visual("Вид", go.transform, "House_Stool", new[] { Wood }, mb =>
            {
                mb.Box(0, new Vector3(0f, 0.45f, 0f), new Vector3(0.32f, 0.04f, 0.32f), default, 1f, true);
                foreach (var c in Corners(0.12f, 0.12f))
                    mb.Box(0, new Vector3(c.x, 0.215f, c.y), new Vector3(0.04f, 0.43f, 0.04f));
                mb.Box(0, new Vector3(0f, 0.12f, 0.12f), new Vector3(0.24f, 0.03f, 0.02f));
                mb.Box(0, new Vector3(0f, 0.12f, -0.12f), new Vector3(0.24f, 0.03f, 0.02f));
            });
            Box(go, new Vector3(0f, 0.45f, 0f), new Vector3(0.32f, 0.04f, 0.32f), PhysWood);
            Box(go, new Vector3(0f, 0.215f, 0f), new Vector3(0.28f, 0.43f, 0.28f), PhysWood);
            Body(go, 5f, false, 0.1f, 0.3f);
            return Grab(go, id, "табуретка", 0.04f);
        }

        /// <summary>Кровать (статика): рама, матрас, подушка, покрывало.</summary>
        public static GameObject Bed(Transform parent, Vector3 pos, float yaw)
        {
            var go = Root("Кровать", parent, pos, yaw);
            Visual("Вид", go.transform, "House_Bed", new[] { WoodDark, Linen, Fabric }, mb =>
            {
                mb.Box(0, new Vector3(0f, 0.25f, 0f), new Vector3(1.95f, 0.12f, 0.9f));
                foreach (var c in Corners(0.94f, 0.42f)) mb.Box(0, new Vector3(c.x, 0.2f, c.y), new Vector3(0.06f, 0.4f, 0.06f));
                mb.Box(0, new Vector3(-0.96f, 0.5f, 0f), new Vector3(0.05f, 0.6f, 0.9f));
                mb.Box(0, new Vector3(0.96f, 0.4f, 0f), new Vector3(0.05f, 0.4f, 0.9f));
                mb.Box(1, new Vector3(0f, 0.38f, 0f), new Vector3(1.86f, 0.14f, 0.84f));
                mb.Box(1, new Vector3(-0.72f, 0.5f, 0f), new Vector3(0.36f, 0.1f, 0.6f));
                mb.Box(2, new Vector3(0.15f, 0.47f, 0f), new Vector3(1.4f, 0.04f, 0.88f));
            });
            Box(go, new Vector3(0f, 0.27f, 0f), new Vector3(1.95f, 0.55f, 0.9f), PhysWood);
            return go;
        }

        /// <summary>
        /// Шкаф или буфет: корпус (Rigidbody, коллайдеры стенок и полок — внутри можно хранить предметы)
        /// и две дверцы на HingeJoint, прикреплённые к корпусу. Лицо — +Z.
        /// Левая дверца открывается углом −100° (поворот вокруг +Y уводит её край к +Z), правая — +100°.
        /// </summary>
        public static Cabinet MakeCabinet(Transform parent, string id, string name, string title, Vector3 pos, float yaw,
            float width, float depth, float height, float[] shelves, bool glass, float mass)
        {
            var group = Root(name, parent, pos, yaw);
            var cabinet = group.AddComponent<Cabinet>();
            cabinet.title = title;

            var body = new GameObject("Корпус (" + mass.ToString("0") + " кг)");
            body.transform.SetParent(group.transform, false);
            float t = 0.02f, w = width, d = depth, h = height;
            string meshName = $"House_{id}_Body";
            Visual("Вид", body.transform, meshName, new[] { WoodDark, Wood }, mb =>
            {
                mb.Box(0, new Vector3(0f, h * 0.5f, -d * 0.5f + t * 0.5f), new Vector3(w, h, t));
                mb.Box(0, new Vector3(-w * 0.5f + t * 0.5f, h * 0.5f, 0f), new Vector3(t, h, d));
                mb.Box(0, new Vector3(w * 0.5f - t * 0.5f, h * 0.5f, 0f), new Vector3(t, h, d));
                mb.Box(0, new Vector3(0f, h - t * 0.5f, 0f), new Vector3(w, t, d));
                mb.Box(0, new Vector3(0f, h + 0.03f, 0.01f), new Vector3(w + 0.06f, 0.06f, d + 0.04f));   // карниз
                mb.Box(0, new Vector3(0f, 0.04f, 0f), new Vector3(w, 0.08f, d));                          // цоколь
                foreach (float y in shelves) mb.Box(1, new Vector3(0f, y, 0f), new Vector3(w - 2f * t, t, d - t));
            });
            Box(body, new Vector3(0f, h * 0.5f, -d * 0.5f + t * 0.5f), new Vector3(w, h, t), PhysWood);
            Box(body, new Vector3(-w * 0.5f + t * 0.5f, h * 0.5f, 0f), new Vector3(t, h, d), PhysWood);
            Box(body, new Vector3(w * 0.5f - t * 0.5f, h * 0.5f, 0f), new Vector3(t, h, d), PhysWood);
            Box(body, new Vector3(0f, h - t * 0.5f, 0f), new Vector3(w, t, d), PhysWood);
            Box(body, new Vector3(0f, 0.04f, 0f), new Vector3(w, 0.08f, d), PhysWood);
            foreach (float y in shelves) Box(body, new Vector3(0f, y, 0f), new Vector3(w - 2f * t, t, d - t), PhysWood);
            var rb = Body(body, mass, false, 0.3f, 1f);
            rb.centerOfMass = new Vector3(0f, h * 0.3f, -d * 0.1f);       // низкий центр масс — шкаф не валится
            Grab(body, id, title, 0.5f);

            cabinet.body = body.transform;
            cabinet.innerCenter = new Vector3(0f, h * 0.5f, 0f);
            cabinet.innerSize = new Vector3(w - 2f * t, h - 0.1f, d - t);

            float dw = w * 0.5f - 0.006f, dh = h - 0.12f, dt = 0.022f;
            var doors = new HingedDoor[2];
            for (int side = 0; side < 2; side++)
            {
                float sign = side == 0 ? -1f : 1f;     // 0 — левая (петли на −x), 1 — правая
                var door = new GameObject(side == 0 ? "Дверца левая (HingeJoint)" : "Дверца правая (HingeJoint)");
                door.transform.SetParent(group.transform, false);
                door.transform.localPosition = new Vector3(sign * (w * 0.25f), 0.08f + dh * 0.5f, d * 0.5f + dt * 0.5f + 0.003f);
                string doorMesh = $"House_{id}_Door{side}";
                if (glass)
                {
                    Visual("Рамка", door.transform, doorMesh, new[] { WoodDark, Chrome }, mb =>
                    {
                        mb.Box(0, new Vector3(0f, dh * 0.5f - 0.03f, 0f), new Vector3(dw, 0.06f, dt));
                        mb.Box(0, new Vector3(0f, -dh * 0.5f + 0.03f, 0f), new Vector3(dw, 0.06f, dt));
                        mb.Box(0, new Vector3(-dw * 0.5f + 0.03f, 0f, 0f), new Vector3(0.06f, dh, dt));
                        mb.Box(0, new Vector3(dw * 0.5f - 0.03f, 0f, 0f), new Vector3(0.06f, dh, dt));
                        mb.Box(1, new Vector3(-sign * (dw * 0.5f - 0.07f), 0f, dt * 0.5f + 0.015f), new Vector3(0.02f, 0.08f, 0.03f));
                    });
                    var pane = Visual("Стекло", door.transform, $"House_{id}_Pane", new[] { ClearGlass }, mb =>
                        mb.Box(0, Vector3.zero, new Vector3(dw - 0.1f, dh - 0.1f, 0.004f)), false);
                    pane.GetComponent<MeshRenderer>().receiveShadows = false;
                }
                else
                {
                    Visual("Вид", door.transform, doorMesh, new[] { Wood, Chrome }, mb =>
                    {
                        mb.Box(0, Vector3.zero, new Vector3(dw, dh, dt));
                        mb.Box(0, new Vector3(0f, dh * 0.22f, dt * 0.5f + 0.006f), new Vector3(dw - 0.12f, dh * 0.4f, 0.012f));
                        mb.Box(0, new Vector3(0f, -dh * 0.22f, dt * 0.5f + 0.006f), new Vector3(dw - 0.12f, dh * 0.4f, 0.012f));
                        mb.Box(1, new Vector3(-sign * (dw * 0.5f - 0.07f), 0f, dt * 0.5f + 0.015f), new Vector3(0.02f, 0.08f, 0.03f));
                    });
                }
                Box(door, Vector3.zero, new Vector3(dw, dh, dt), PhysWood);
                var doorBody = Body(door, glass ? 2.5f : 4f, false, 0.1f, 1.2f);
                doorBody.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                var hinge = door.AddComponent<HingeJoint>();
                hinge.connectedBody = rb;
                hinge.anchor = new Vector3(sign * dw * 0.5f, 0f, 0f);
                hinge.axis = Vector3.up;
                float open = side == 0 ? -100f : 100f;
                hinge.useLimits = true;
                hinge.limits = new JointLimits { min = Mathf.Min(0f, open), max = Mathf.Max(0f, open) };
                var hd = door.AddComponent<HingedDoor>();
                hd.title = (glass ? "дверца буфета" : "дверца шкафа");
                hd.openAngle = open;
                hd.spring = 6f;
                hd.damper = 1.2f;
                hd.creaks = !glass;
                var audio = door.AddComponent<AudioSource>();
                audio.playOnAwake = false;
                audio.spatialBlend = 1f;
                audio.maxDistance = 15f;
                doors[side] = hd;
            }
            cabinet.doors = doors;
            return cabinet;
        }

        // ---------- Мелкие предметы (начало — у дна предмета) ----------

        static Grabbable Small(string name, Transform parent, string id, string title, Vector3 pos, Quaternion rot,
            float mass, float sail, Cabinet container, float linearDamping = 0.05f, float angularDamping = 0.1f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.SetLocalPositionAndRotation(pos, rot);
            Body(go, mass, true, linearDamping, angularDamping);
            return Grab(go, id, title, sail, container);
        }

        public static Grabbable Mug(Transform parent, string id, Vector3 pos, float yaw, bool blue, Cabinet container = null)
        {
            var g = Small("Кружка (300 г)", parent, id, "кружка", pos, Quaternion.Euler(0f, yaw, 0f), 0.3f, 0.004f, container);
            Visual("Вид", g.transform, blue ? "House_MugBlue" : "House_Mug", new[] { blue ? CeramicBlue : Ceramic }, mb =>
            {
                mb.Cylinder(0, Vector3.zero, 0.042f, 0.1f, 12);
                mb.Box(0, new Vector3(0.055f, 0.05f, 0f), new Vector3(0.016f, 0.06f, 0.012f));
            });
            Box(g.gameObject, new Vector3(0f, 0.05f, 0f), new Vector3(0.085f, 0.1f, 0.085f), PhysCeramic);
            return g;
        }

        public static Grabbable Cup(Transform parent, string id, Vector3 pos, Cabinet container)
        {
            var g = Small("Чашка (200 г)", parent, id, "чашка", pos, Quaternion.identity, 0.2f, 0.004f, container);
            Visual("Вид", g.transform, "House_Cup", new[] { Ceramic, CeramicBlue }, mb =>
            {
                mb.Cylinder(0, Vector3.zero, 0.04f, 0.07f, 12, default, true, 1f, 0.048f);
                mb.Cylinder(1, new Vector3(0f, 0.055f, 0f), 0.047f, 0.008f, 12);
            });
            Box(g.gameObject, new Vector3(0f, 0.035f, 0f), new Vector3(0.09f, 0.07f, 0.09f), PhysCeramic);
            return g;
        }

        public static Grabbable PaperCup(Transform parent, string id, Vector3 pos)
        {
            var g = Small("Бумажный стаканчик (10 г)", parent, id, "бумажный стаканчик", pos, Quaternion.identity, 0.01f, 0.006f, null, 0.6f, 0.3f);
            Visual("Вид", g.transform, "House_PaperCup", new[] { Paper }, mb =>
                mb.Cylinder(0, Vector3.zero, 0.028f, 0.09f, 10, default, true, 1f, 0.038f));
            Box(g.gameObject, new Vector3(0f, 0.045f, 0f), new Vector3(0.068f, 0.09f, 0.068f), PhysPaper);
            return g;
        }

        /// <summary>Лист бумаги А4 5 г: большая парусность и сопротивление — планирует.</summary>
        public static Grabbable Sheet(Transform parent, string id, Vector3 pos, float yaw)
        {
            var g = Small("Лист бумаги (5 г)", parent, id, "лист бумаги", pos, Quaternion.Euler(0f, yaw, 0f), 0.005f, 0.02f, null, 2.2f, 1.5f);
            g.Body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            Visual("Вид", g.transform, "House_Sheet", new[] { Paper }, mb =>
                mb.Box(0, new Vector3(0f, 0.001f, 0f), new Vector3(0.21f, 0.002f, 0.297f), default, 1f, true), false);
            Box(g.gameObject, new Vector3(0f, 0.002f, 0f), new Vector3(0.21f, 0.004f, 0.297f), PhysPaper);
            return g;
        }

        public static Grabbable NewspaperItem(Transform parent, string id, Vector3 pos, float yaw)
        {
            var g = Small("Газета (80 г)", parent, id, "газета", pos, Quaternion.Euler(0f, yaw, 0f), 0.08f, 0.09f, null, 1.4f, 1f);
            Visual("Вид", g.transform, "House_Newspaper", new[] { Newspaper }, mb =>
                mb.Box(0, new Vector3(0f, 0.004f, 0f), new Vector3(0.3f, 0.008f, 0.42f), default, 1f, true));
            Box(g.gameObject, new Vector3(0f, 0.004f, 0f), new Vector3(0.3f, 0.008f, 0.42f), PhysPaper);
            return g;
        }

        public static Grabbable YarnBall(Transform parent, string id, Vector3 pos)
        {
            var g = Small("Клубок (80 г)", parent, id, "клубок", pos, Quaternion.identity, 0.08f, 0.008f, null, 0.1f, 0.4f);
            Visual("Вид", g.transform, "House_Yarn", new[] { Yarn }, mb => mb.Ellipsoid(0, Vector3.zero, Vector3.one * 0.05f, 6, 10));
            var c = g.gameObject.AddComponent<SphereCollider>();
            c.radius = 0.05f;
            c.sharedMaterial = PhysYarn;
            return g;
        }

        /// <summary>Банка варенья 0,9 кг: ветер её лишь подталкивает — трение μ·m·g больше силы потока.</summary>
        public static Grabbable JamJar(Transform parent, string id, Vector3 pos, Cabinet container = null)
        {
            var g = Small("Банка варенья (900 г)", parent, id, "банка варенья", pos, Quaternion.identity, 0.9f, 0.012f, container);
            Visual("Вид", g.transform, "House_JamJar", new[] { Jam, Lid }, mb =>
            {
                mb.Cylinder(0, Vector3.zero, 0.05f, 0.12f, 12);
                mb.Cylinder(1, new Vector3(0f, 0.12f, 0f), 0.046f, 0.015f, 12);
            });
            Box(g.gameObject, new Vector3(0f, 0.067f, 0f), new Vector3(0.1f, 0.135f, 0.1f), PhysGlass);
            return g;
        }

        public static Grabbable Apple(Transform parent, string id, Vector3 pos, bool green)
        {
            var g = Small("Яблоко (150 г)", parent, id, "яблоко", pos, Quaternion.Euler(0f, pos.x * 900f, 0f), 0.15f, 0.005f, null, 0.05f, 0.3f);
            Visual("Вид", g.transform, green ? "House_AppleGreen" : "House_AppleRed", new[] { green ? AppleGreen : AppleRed, Wood }, mb =>
            {
                mb.Ellipsoid(0, Vector3.zero, new Vector3(0.04f, 0.036f, 0.04f), 6, 10);
                mb.Box(1, new Vector3(0f, 0.04f, 0f), new Vector3(0.006f, 0.018f, 0.006f));
            });
            var c = g.gameObject.AddComponent<SphereCollider>();
            c.radius = 0.039f;
            c.sharedMaterial = PhysApple;
            return g;
        }

        public static Grabbable Plate(Transform parent, string id, Vector3 pos, Cabinet container)
        {
            var g = Small("Тарелка (350 г)", parent, id, "тарелка", pos, Quaternion.identity, 0.35f, 0.01f, container);
            Visual("Вид", g.transform, "House_Plate", new[] { Ceramic }, mb =>
                mb.Cylinder(0, Vector3.zero, 0.09f, 0.02f, 16, default, true, 1f, 0.11f));
            Box(g.gameObject, new Vector3(0f, 0.01f, 0f), new Vector3(0.2f, 0.02f, 0.2f), PhysCeramic);
            return g;
        }

        public static Grabbable Book(Transform parent, string id, Vector3 pos, Material cover, Cabinet container)
        {
            var g = Small("Книга (600 г)", parent, id, "книга", pos, Quaternion.identity, 0.6f, 0.02f, container);
            Visual("Вид", g.transform, "House_Book_" + cover.name, new[] { cover, Paper }, mb =>
            {
                mb.Box(0, new Vector3(0f, 0.11f, 0f), new Vector3(0.04f, 0.22f, 0.15f), default, 1f, true);
                mb.Box(1, new Vector3(0f, 0.11f, 0.004f), new Vector3(0.034f, 0.21f, 0.15f));
            });
            Box(g.gameObject, new Vector3(0f, 0.11f, 0f), new Vector3(0.04f, 0.22f, 0.15f), PhysWood);
            return g;
        }

        /// <summary>Чугунок 3 кг на шестке печи.</summary>
        public static Grabbable Pot(Transform parent, string id, Vector3 pos)
        {
            var g = Small("Чугунок (3 кг)", parent, id, "чугунок", pos, Quaternion.identity, 3f, 0.02f, null, 0.05f, 0.2f);
            Visual("Вид", g.transform, "House_Pot", new[] { CastIron }, mb =>
            {
                mb.Cylinder(0, Vector3.zero, 0.08f, 0.09f, 14, default, true, 1f, 0.13f);
                mb.Cylinder(0, new Vector3(0f, 0.09f, 0f), 0.13f, 0.07f, 14, default, true, 1f, 0.11f);
            });
            Box(g.gameObject, new Vector3(0f, 0.08f, 0f), new Vector3(0.24f, 0.16f, 0.24f), PhysIron);
            return g;
        }

        public static Grabbable Bucket(Transform parent, string id, Vector3 pos)
        {
            var g = Small("Ведро (1,5 кг)", parent, id, "ведро", pos, Quaternion.identity, 1.5f, 0.04f, null);
            Visual("Вид", g.transform, "House_Bucket", new[] { Chrome }, mb =>
                mb.Cylinder(0, Vector3.zero, 0.1f, 0.28f, 14, default, true, 1f, 0.14f));
            Box(g.gameObject, new Vector3(0f, 0.14f, 0f), new Vector3(0.25f, 0.28f, 0.25f), PhysIron);
            return g;
        }

        /// <summary>Настольная лампа (1,2 кг) со своим Point-светом — её можно взять и унести вместе со светом.</summary>
        public static Grabbable TableLamp(Transform parent, string id, Vector3 pos, out Light light, out Renderer bulb)
        {
            var g = Small("Настольная лампа (1,2 кг)", parent, id, "настольная лампа", pos, Quaternion.identity, 1.2f, 0.03f, null);
            Visual("Вид", g.transform, "House_TableLamp", new[] { WoodDark, Shade }, mb =>
            {
                mb.Cylinder(0, Vector3.zero, 0.08f, 0.025f, 14);
                mb.Cylinder(0, new Vector3(0f, 0.025f, 0f), 0.012f, 0.3f, 8);
                mb.Cylinder(1, new Vector3(0f, 0.25f, 0f), 0.13f, 0.16f, 16, default, false, 1f, 0.06f);
            });
            bulb = Visual("Лампочка", g.transform, "House_LampBulb", new[] { Bulb }, mb =>
                mb.Ellipsoid(0, new Vector3(0f, 0.31f, 0f), Vector3.one * 0.03f, 5, 8), false).GetComponent<Renderer>();
            Box(g.gameObject, new Vector3(0f, 0.2f, 0f), new Vector3(0.2f, 0.4f, 0.2f), PhysWood);
            var lightGo = new GameObject("Свет лампы (Point)");
            lightGo.transform.SetParent(g.transform, false);
            lightGo.transform.localPosition = new Vector3(0f, 0.28f, 0f);
            light = lightGo.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 3.2f;
            light.intensity = 1.5f;
            light.shadows = LightShadows.None;
            light.enabled = false;
            return g;
        }

        // ---------- Рама портала ----------

        /// <summary>
        /// Резная рама-наличник с порталом: начало — середина порога, +Z — лицо. Поверхность — Quad с UV в метрах
        /// (кромку шейдер считает по _Size), триггер прохода — на корне (там же ViewPortal).
        /// </summary>
        public static ViewPortal Portal(string name, Transform parent, float w, float h, string meshPrefix)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            Visual("Резная рама", root.transform, meshPrefix + "_PortalFrame", new[] { M.TrimBlue, M.Trim, WoodDark }, mb =>
            {
                float px = w * 0.5f + 0.07f;
                mb.Box(0, new Vector3(-px, (h + 0.1f) * 0.5f, 0.04f), new Vector3(0.14f, h + 0.1f, 0.08f));
                mb.Box(0, new Vector3(px, (h + 0.1f) * 0.5f, 0.04f), new Vector3(0.14f, h + 0.1f, 0.08f));
                mb.Box(0, new Vector3(0f, h + 0.1f, 0.05f), new Vector3(w + 0.44f, 0.16f, 0.1f));
                // Кокошник: треугольный щипец над перемычкой и «зубчики» резьбы.
                float a = w * 0.5f + 0.22f, top = h + 0.18f;
                mb.Tri(1, new Vector3(a, top, 0.06f), new Vector3(0f, top + 0.38f, 0.06f), new Vector3(-a, top, 0.06f));
                mb.Tri(1, new Vector3(-a, top, 0.02f), new Vector3(0f, top + 0.38f, 0.02f), new Vector3(a, top, 0.02f));
                for (int i = -3; i <= 3; i++)
                    mb.Box(1, new Vector3(i * (w + 0.3f) / 7f, h + 0.005f, 0.09f), new Vector3(0.06f, 0.05f, 0.02f));
                for (int i = 0; i < 4; i++)
                    mb.Box(1, new Vector3(0f, top + 0.06f + i * 0.07f, 0.075f), new Vector3(0.5f - i * 0.11f, 0.025f, 0.02f));
                mb.Box(2, new Vector3(0f, 0.015f, 0.08f), new Vector3(w + 0.3f, 0.03f, 0.18f));      // порог
            });
            var surface = Visual("Поверхность портала", root.transform, meshPrefix + "_PortalSurface", new[] { PortalMaterial() }, mb =>
                mb.Quad(0, new Vector3(w * 0.5f, 0.03f, 0.01f), new Vector3(w * 0.5f, h, 0.01f),
                    new Vector3(-w * 0.5f, h, 0.01f), new Vector3(-w * 0.5f, 0.03f, 0.01f)), false);
            var sr = surface.GetComponent<MeshRenderer>();
            sr.receiveShadows = false;
            sr.lightProbeUsage = LightProbeUsage.Off;
            sr.reflectionProbeUsage = ReflectionProbeUsage.Off;

            var trigger = Box(root, new Vector3(0f, h * 0.5f, 0.35f), new Vector3(w + 0.1f, h, 0.7f));
            trigger.isTrigger = true;
            var portal = root.AddComponent<ViewPortal>();
            portal.title = name;
            portal.surface = sr;
            portal.size = new Vector2(w, h);
            return portal;
        }

        static IEnumerable<Vector2> Corners(float x, float z)
        {
            yield return new Vector2(-x, -z);
            yield return new Vector2(x, -z);
            yield return new Vector2(-x, z);
            yield return new Vector2(x, z);
        }
    }
}
