using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Village.CameraRig;
using Village.Characters;
using Village.Debugging;
using Village.Transforms;
using Village.World;
using B = Village.EditorTools.World.BuildingFactory;
using L = Village.EditorTools.World.VillageLayout;
using M = Village.EditorTools.World.VillageAssets;
using Debug = UnityEngine.Debug;
using Random = System.Random;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Собирает сцену 01_Village (практики 4–7) по плану из <see cref="VillageLayout"/>. Повторный запуск
    /// пересобирает сцену и сгенерированные ассеты с нуля.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class VillageBuilder
    {
        public const string ScenePath = "Assets/Village/Scenes/01_Village.unity";
        public const int PropsLayer = 8;
        const string PropsLayerName = "Props";

        enum FenceType { Picket, Rail, ChainLink }

        static Terrain terrain;
        static GameObject[] houses;
        static GameObject shed, banya, well, coop, dogHouse, woodpile, lamp, boulder, barrel, hayBale, crate, gate, villagerPrefab;
        static GameObject[] trees;

        [MenuItem("Деревня/3. Собрать сцену 01_Village", priority = 3)]
        public static void Build()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var timer = Stopwatch.StartNew();

            M.ResetCache();
            M.EnsureFolders();
            EnsurePropsLayer();
            EnsurePolyHavenImport();
            BuildPrefabs();

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SetupLighting();

            var yards = L.Yards();
            var gardens = yards.Select(L.GardenRect).ToList();
            terrain = TerrainBuilder.Build(gardens);

            var statics = new GameObject("Деревня (статика)");
            var dynamics = new GameObject("Физические объекты");

            BuildWater(Group(statics, "Река и пруд"));
            BuildBridge(Group(statics, "Мост"));
            BuildRail(Group(statics, "Железная дорога"), Group(dynamics, "Переезд (Kinematic)"));
            var yardTrees = BuildYards(yards, Group(statics, "Дворы"), Group(dynamics, "Калитки (HingeJoint)"));
            BuildCenter(Group(statics, "Центр"), Group(dynamics, "Флюгер (Kinematic)"));
            BuildFarm(Group(statics, "Молочная ферма"));
            BuildLivestock(Group(statics, "Скотный двор"));
            BuildMachineYard(Group(statics, "Машинный двор"));
            BuildGrain(Group(statics, "Ток и элеватор"));
            BuildConstruction(Group(statics, "Стройка"));
            BuildAirstrip(Group(statics, "Взлётка"), Group(dynamics, "Ветроуказатель (Kinematic)"));
            BuildStreetLamps(Group(statics, "Фонари"));
            BuildBoulders(Group(statics, "Валуны"));
            BuildDynamicProps(Group(dynamics, "Реквизит (Dynamic)"));
            TerrainBuilder.PlaceTrees(terrain, trees, yardTrees);

            B.MarkStatic(statics);
            var (camera, player, controls) = SetupCameraAndPlayer(yards.First(y => y.isPlayer));

            // Этап 3 «Жизнь».
            var life = new LifeContext
            {
                terrain = terrain, yards = yards, statics = statics, dynamics = dynamics,
                life = new GameObject("Жизнь"), controls = controls, playerVillager = player, camera = camera,
                villagerPrefab = villagerPrefab,
            };
            // Портал и пандус крыльца — до запекания: пандус (36° < 40°) входит в NavMesh, жители у двери дома
            // игрока стоят на нём, а не внутри невидимого коллайдера.
            InteriorHook.Build(life);
            NavMeshBaker.Bake(life);
            PeopleBuilder.Build(life);
            AnimalBuilder.Build(life);
            RailBuilder.Build(life);
            RoadAirBuilder.Build(life);

            // Этапы 4–7 (InteriorHook — выше, до NavMesh).
            FieldBuilder.Build(life);
            ConstructionBuilder.Build(life);
            TwinBuilder.Build(life);
            AmbienceBuilder.Build(life);

            EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), ScenePath);
            MenuSceneBuilder.SyncBuildScenes();
            AssetDatabase.SaveAssets();
            Debug.Log($"[Village] Сцена 01_Village собрана за {timer.Elapsed.TotalSeconds:0.0} с");
        }

        // ---------- Подготовка ----------

        static void EnsurePropsLayer()
        {
            var tagManager = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            var layer = tagManager.FindProperty("layers").GetArrayElementAtIndex(PropsLayer);
            if (layer.stringValue != PropsLayerName)
            {
                layer.stringValue = PropsLayerName;
                tagManager.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        static void EnsurePolyHavenImport()
        {
            var probe = AssetImporter.GetAtPath($"{PolyHavenImportRules.Root}/farm_soil/farm_soil_nor_gl_1k.jpg") as TextureImporter;
            var sky = AssetImporter.GetAtPath($"{PolyHavenImportRules.Root}/farm_field_puresky/farm_field_puresky_2k.hdr") as TextureImporter;
            if (probe == null || probe.textureType != TextureImporterType.NormalMap || sky == null || sky.textureShape != TextureImporterShape.TextureCube)
                AssetDatabase.ImportAsset(PolyHavenImportRules.Root, ImportAssetOptions.ImportRecursive | ImportAssetOptions.ForceUpdate);
        }

        static void BuildPrefabs()
        {
            houses = Enumerable.Range(0, B.HouseVariants).Select(B.HousePrefab).ToArray();
            shed = B.ShedPrefab();
            banya = B.BanyaPrefab();
            well = B.WellPrefab();
            coop = B.CoopPrefab();
            dogHouse = B.DogHousePrefab();
            woodpile = B.WoodpilePrefab();
            lamp = B.StreetLampPrefab();
            boulder = B.BoulderPrefab();
            barrel = B.BarrelPrefab();
            hayBale = B.HayBalePrefab();
            crate = B.CratePrefab();
            gate = B.GatePrefab();
            trees = new[]
            {
                NatureFactory.TreePrefab(NatureFactory.TreeKind.Birch), NatureFactory.TreePrefab(NatureFactory.TreeKind.Spruce),
                NatureFactory.TreePrefab(NatureFactory.TreeKind.Pine), NatureFactory.TreePrefab(NatureFactory.TreeKind.Apple),
            };
            villagerPrefab = NatureFactory.VillagerPrefab();
        }

        static void SetupLighting()
        {
            var sun = new GameObject("Солнце").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = new Color(1f, 0.95f, 0.88f);
            sun.intensity = 1.6f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.85f;
            sun.transform.rotation = Quaternion.Euler(38f, 45f, 0f);

            RenderSettings.skybox = M.Skybox();
            RenderSettings.sun = sun;
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogStartDistance = 260f;
            RenderSettings.fogEndDistance = 720f;
            RenderSettings.fogColor = new Color(0.74f, 0.8f, 0.86f);
            DynamicGI.UpdateEnvironment();

            string path = M.Generated + "/Village_PostProcess.asset";
            AssetDatabase.DeleteAsset(path);
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, path);
            var tonemap = profile.Add<Tonemapping>(true);
            tonemap.mode.Override(TonemappingMode.ACES);
            var color = profile.Add<ColorAdjustments>(true);
            color.postExposure.Override(0.15f);
            color.contrast.Override(12f);
            color.saturation.Override(6f);
            var bloom = profile.Add<Bloom>(true);
            bloom.threshold.Override(1.05f);
            bloom.intensity.Override(0.25f);
            // 4 уровня пирамиды вместо 6: каждый уровень — 3 прохода (2 размытия вниз + 1 вверх), т. е. −6 SetPass
            // и draw calls; два самых широких уровня при intensity 0,25 почти не видны.
            bloom.maxIterations.Override(4);
            var vignette = profile.Add<Vignette>(true);
            vignette.intensity.Override(0.16f);
            foreach (var component in profile.components) AssetDatabase.AddObjectToAsset(component, profile);
            EditorUtility.SetDirty(profile);

            var volume = new GameObject("Пост-обработка").AddComponent<Volume>();
            volume.isGlobal = true;
            volume.sharedProfile = profile;
        }

        // ---------- Помощники размещения ----------

        static Transform Group(GameObject parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform, false);
            return go.transform;
        }

        static float H(Vector2 local) => terrain.SampleHeight(L.ToWorld(local));

        static GameObject Place(GameObject prefab, Transform parent, Vector2 local, float yaw, float yOffset = -0.05f)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            go.transform.SetPositionAndRotation(L.ToWorld(local, H(local) + yOffset), Quaternion.Euler(0, yaw, 0));
            return go;
        }

        static GameObject PlaceObject(GameObject go, Transform parent, Vector2 local, float yaw, float yOffset = -0.05f)
        {
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(L.ToWorld(local, H(local) + yOffset), Quaternion.Euler(0, yaw, 0));
            return go;
        }

        static GameObject MeshObject(string name, Transform parent, Mesh mesh, Material[] materials, int layer = 0)
        {
            var go = new GameObject(name) { layer = layer };
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = materials;
            return go;
        }

        static void SetLayer(GameObject go, int layer)
        {
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
        }

        // ---------- Заборы ----------

        /// <summary>Пролёт забора от a до b (в локальных координатах хозяина) + Box Collider на весь пролёт.</summary>
        static void Fence(MeshBuilder mb, Vector2 a2, Vector2 b2, FenceType type, GameObject colliderHost)
        {
            var a = new Vector3(a2.x, 0, a2.y);
            var b = new Vector3(b2.x, 0, b2.y);
            Vector3 dir = (b - a).normalized;
            float len = Vector3.Distance(a, b);
            if (len < 0.2f) return;
            var rot = Quaternion.FromToRotation(Vector3.right, dir);
            var side = Vector3.Cross(dir, Vector3.up);
            Vector3 mid = (a + b) * 0.5f;

            switch (type)
            {
                case FenceType.Picket:
                    for (float t = 0; t <= len + 0.01f; t += len / Mathf.Max(1, Mathf.CeilToInt(len / 2.5f)))
                        mb.Box(0, a + dir * t + Vector3.up * 0.55f, new Vector3(0.1f, 1.5f, 0.1f), rot);
                    mb.Box(0, mid + Vector3.up * 0.35f + side * 0.06f, new Vector3(len, 0.07f, 0.035f), rot);
                    mb.Box(0, mid + Vector3.up * 1.0f + side * 0.06f, new Vector3(len, 0.07f, 0.035f), rot);
                    for (float t = 0.08f; t < len; t += 0.15f)
                        mb.Box(0, a + dir * t + Vector3.up * 0.68f + side * 0.09f, new Vector3(0.09f, 1.25f, 0.02f), rot);
                    break;
                case FenceType.Rail:
                    for (float t = 0; t <= len + 0.01f; t += len / Mathf.Max(1, Mathf.CeilToInt(len / 3f)))
                        mb.Cylinder(0, a + dir * t - Vector3.up * 0.2f, 0.07f, 1.6f, 6);
                    var along = Quaternion.FromToRotation(Vector3.up, dir);
                    foreach (float h in new[] { 0.4f, 0.8f, 1.2f })
                        mb.Cylinder(0, a + Vector3.up * h + side * 0.09f, 0.045f, len, 5, along, false);
                    break;
                case FenceType.ChainLink:
                    for (float t = 0; t <= len + 0.01f; t += len / Mathf.Max(1, Mathf.CeilToInt(len / 2.5f)))
                        mb.Cylinder(2, a + dir * t - Vector3.up * 0.2f, 0.04f, 1.8f, 6);
                    mb.DoubleQuad(1, a + Vector3.up * 0.05f, a + Vector3.up * 1.55f, b + Vector3.up * 1.55f, b + Vector3.up * 0.05f, 1f / 0.12f);
                    mb.Cylinder(2, a + Vector3.up * 1.55f, 0.015f, len, 4, Quaternion.FromToRotation(Vector3.up, dir), false);
                    break;
            }

            var box = colliderHost.AddComponent<BoxCollider>();
            box.center = mid + Vector3.up * 0.75f;
            box.size = Mathf.Abs(dir.x) > 0.5f ? new Vector3(len, 1.5f, 0.2f) : new Vector3(0.2f, 1.5f, len);
        }

        static Material[] FencePalette => new[] { M.FenceWood, M.ChainLink, M.Metal, M.Vegetables(0), M.Vegetables(1) };

        /// <summary>Загон прямоугольником с проходом шириной gap посередине стороны gapSide (0 юг, 1 восток, 2 север, 3 запад).</summary>
        static GameObject Pen(string name, Transform parent, Rect r, FenceType type, int gapSide, float gap = 4f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = L.ToWorld(r.min, H(r.center) - 0.05f);
            var mb = new MeshBuilder();
            float w = r.width, h = r.height;
            var corners = new[] { new Vector2(0, 0), new Vector2(w, 0), new Vector2(w, h), new Vector2(0, h) };
            for (int s = 0; s < 4; s++)
            {
                Vector2 a = corners[s], b = corners[(s + 1) % 4];
                if (s == gapSide)
                {
                    Vector2 m = (a + b) * 0.5f, d = (b - a).normalized * (gap * 0.5f);
                    Fence(mb, a, m - d, type, go);
                    Fence(mb, m + d, b, type, go);
                }
                else Fence(mb, a, b, type, go);
            }
            var mesh = M.SaveMesh(mb.BuildCompact(name.Replace(' ', '_') + "_Fence", FencePalette, out var mats), "Pen_" + Mathf.Abs(name.GetHashCode()));
            MeshObject("Забор", go.transform, mesh, mats, PropsLayer);
            go.AddComponent<SelectableObject>().displayName = name;
            return go;
        }

        // ---------- Дворы ----------

        /// <summary>
        /// Заборы и огороды соседних дворов одного ряда — общий меш на <see cref="YardsPerChunk"/> двора.
        /// Отдельный меш на двор давал 35 уникальных объектов × 2–4 сабмеша × (глубина + цвет + 3 каскада теней)
        /// ≈ 350 draw calls на улице; блок из трёх дворов — втрое меньше объектов при тех же треугольниках
        /// (штакетник и грядки невелики, а отсечение по камере остаётся достаточно мелким: 72 × 40 м).
        /// Огороды — отдельным рендерером без теней (тень капусты не видна, а это ~5 тыс. треугольников на двор в каждом каскаде).
        /// </summary>
        const int YardsPerChunk = 3;

        sealed class YardChunk
        {
            public GameObject go;
            public readonly MeshBuilder fence = new(), garden = new();
            public readonly List<int> yards = new();
        }

        static List<Vector2> BuildYards(List<L.Yard> yards, Transform parent, Transform gatesParent)
        {
            var yardTrees = new List<Vector2>();
            var chunks = new List<YardChunk>();
            var chunkByKey = new Dictionary<string, YardChunk>();
            var inRow = new Dictionary<string, int>();
            foreach (var y in yards)
            {
                var rnd = new Random(500 + y.index);
                string title = $"Двор {y.index + 1}" + (y.isPlayer ? " (двор игрока)" : "");
                var yardGo = new GameObject(title);
                yardGo.transform.SetParent(parent, false);
                yardGo.transform.SetPositionAndRotation(L.ToWorld(y.front, H(y.front) - 0.05f), y.Rotation);

                // Блок дворов: ряд = общая линия фасадов и направление; в ряду — по YardsPerChunk подряд.
                string row = $"{Mathf.RoundToInt(y.front.y)}_{Mathf.RoundToInt(y.yaw)}";
                inRow.TryGetValue(row, out int n);
                inRow[row] = n + 1;
                string key = $"{row}_{n / YardsPerChunk}";
                if (!chunkByKey.TryGetValue(key, out var chunk))
                {
                    chunk = new YardChunk { go = new GameObject { layer = PropsLayer } };
                    chunk.go.transform.SetParent(parent, false);
                    chunk.go.transform.SetPositionAndRotation(yardGo.transform.position, yardGo.transform.rotation);
                    chunkByKey[key] = chunk;
                    chunks.Add(chunk);
                }
                chunk.yards.Add(y.index + 1);
                // Геометрия строится в координатах двора и переводится в координаты блока: M = блок⁻¹ · двор.
                var toChunk = chunk.go.transform.worldToLocalMatrix * yardGo.transform.localToWorldMatrix;
                chunk.fence.Matrix = toChunk;
                chunk.garden.Matrix = toChunk;

                // Забор: спереди штакетник с калиткой, по бокам и сзади — жердь, рабица или штакетник.
                var mb = chunk.fence;
                var colliders = new GameObject("Коллайдеры забора");
                colliders.transform.SetParent(yardGo.transform, false);
                float hw = L.YardWidth * 0.5f - 0.2f, depth = L.YardDepth;
                double roll = rnd.NextDouble();
                var sideType = roll < 0.2 ? FenceType.Picket : roll < 0.6 ? FenceType.Rail : FenceType.ChainLink;
                Fence(mb, new Vector2(-hw, 0), new Vector2(6f, 0), FenceType.Picket, colliders);
                Fence(mb, new Vector2(7.2f, 0), new Vector2(hw, 0), FenceType.Picket, colliders);
                Fence(mb, new Vector2(-hw, 0), new Vector2(-hw, depth), sideType, colliders);
                if (y.lastInRow) Fence(mb, new Vector2(hw, 0), new Vector2(hw, depth), sideType, colliders);
                Fence(mb, new Vector2(-hw, depth), new Vector2(hw, depth), sideType, colliders);

                // Огород: капуста или картошка.
                bool cabbage = y.index % 2 == 0;
                for (float z = 26.6f; z < 34f; z += cabbage ? 1f : 0.9f)
                {
                    if (cabbage)
                        for (float x = -6.6f; x < 5f; x += 0.8f)
                            chunk.garden.Ellipsoid(3, new Vector3(x, 0.12f, z), new Vector3(0.28f, 0.22f, 0.28f), 3, 5);
                    else
                        chunk.garden.Box(4, new Vector3(-1f, 0.1f, z), new Vector3(11.6f, 0.26f, 0.42f));
                }

                // Дом и хозпостройки.
                var house = houses[(y.index * 7 + 3) % houses.Length];
                float houseDepth = house.GetComponent<BoxCollider>().size.z;
                Place(house, yardGo.transform, y.Point(-2f, 8f + houseDepth * 0.5f), y.yaw);
                Place(shed, yardGo.transform, y.Point(-7f, 37f), y.yaw);
                Place(banya, yardGo.transform, y.Point(7.5f, 36f), y.yaw);
                // Мелкие постройки — на слое Props: дальше 160 м камера их не рисует (см. SimsCamera.propsCullDistance).
                SetLayer(Place(woodpile, yardGo.transform, y.Point(11f, 20f), y.yaw + 90f), PropsLayer);
                if (rnd.NextDouble() < 0.5) SetLayer(Place(well, yardGo.transform, y.Point(6f, 13f), y.yaw), PropsLayer);
                if (rnd.NextDouble() < 0.6) SetLayer(Place(coop, yardGo.transform, y.Point(-9.5f, 18f), y.yaw + 90f), PropsLayer);
                if (y.index % 4 == 1) SetLayer(Place(dogHouse, yardGo.transform, y.Point(3.5f, 5.5f), y.yaw), PropsLayer);

                var g = Place(gate, gatesParent, y.Point(6f, 0f), y.yaw, 0f);
                g.name = $"Калитка двора {y.index + 1}";
                // Шарнир «к миру»: точку крепления задаём явно и записываем как переопределение экземпляра префаба.
                // С autoConfigure она в сцену не сохранялась (в префабе 0,0,0) — в Play Mode все калитки улетали
                // к началу координат мира, сбивались в кучу и съедали физику.
                var hinge = g.GetComponent<HingeJoint>();
                hinge.autoConfigureConnectedAnchor = false;
                hinge.connectedAnchor = g.transform.TransformPoint(hinge.anchor);
                PrefabUtility.RecordPrefabInstancePropertyModifications(hinge);

                yardTrees.Add(y.Point(-8.8f, 24f));
                if (rnd.NextDouble() < 0.7) yardTrees.Add(y.Point(8.5f, 28f));
            }

            for (int i = 0; i < chunks.Count; i++)
            {
                var chunk = chunks[i];
                chunk.go.name = $"Заборы и огороды (дворы {chunk.yards[0]}–{chunk.yards[^1]})";
                var fence = M.SaveMesh(chunk.fence.BuildCompact($"YardFences_{i}", FencePalette, out var fenceMats), $"YardFences_{i}");
                MeshObject("Заборы", chunk.go.transform, fence, fenceMats, PropsLayer);
                var garden = M.SaveMesh(chunk.garden.BuildCompact($"YardGardens_{i}", FencePalette, out var gardenMats), $"YardGardens_{i}");
                MeshObject("Огороды", chunk.go.transform, garden, gardenMats, PropsLayer)
                    .GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
            }
            DeleteLegacyYardMeshes();
            return yardTrees;
        }

        /// <summary>Меши Yard_N прежней схемы «один меш на двор» больше не используются.</summary>
        static void DeleteLegacyYardMeshes()
        {
            foreach (string guid in AssetDatabase.FindAssets("Yard_ t:Mesh", new[] { M.MeshesFolder }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (System.Text.RegularExpressions.Regex.IsMatch(System.IO.Path.GetFileNameWithoutExtension(path), @"^Yard_\d+$"))
                    AssetDatabase.DeleteAsset(path);
            }
        }

        // ---------- Центр ----------

        static void BuildCenter(Transform parent, Transform kinematic)
        {
            PlaceObject(B.PublicBuilding("Магазин", "МАГАЗИН", 10f, 14f, M.Brick, M.Roof(0), new Color(0.15f, 0.35f, 0.7f)), parent, new Vector2(80, 14), 0);
            var club = PlaceObject(B.PublicBuilding("Клуб", "КЛУБ", 14f, 22f, M.PlasterYellow, M.Roof(1), new Color(0.65f, 0.15f, 0.12f)), parent, new Vector2(122, 20), 0);
            PlaceObject(B.PublicBuilding("ФАП", "ФАП", 8f, 12f, M.PlasterWhite, M.Roof(2), new Color(0.75f, 0.12f, 0.12f)), parent, new Vector2(80, -13), 180);
            PlaceObject(B.PublicBuilding("Почта", "ПОЧТА", 9f, 10f, M.WallPlanks(2), M.Roof(0), new Color(0.15f, 0.35f, 0.7f)), parent, new Vector2(110, -12), 180);

            // Флюгер на коньке клуба — Kinematic Rigidbody, вращается кодом.
            float clubRidge = 0.4f + 3.4f + 14f * 0.3f;
            var vanePivot = new GameObject("Флюгер");
            vanePivot.transform.SetParent(kinematic, false);
            vanePivot.transform.position = club.transform.position + new Vector3(0, clubRidge + 0.6f, 6f);
            var vmb = new MeshBuilder();
            vmb.Box(0, new Vector3(0, 0, 0.3f), new Vector3(0.04f, 0.25f, 1.2f));
            vmb.Box(0, new Vector3(0, 0, -0.45f), new Vector3(0.04f, 0.45f, 0.3f));
            vmb.Cylinder(0, new Vector3(0, -0.6f, 0), 0.03f, 0.7f, 5);
            MeshObject("Стрелка", vanePivot.transform, vmb.Build("Weathervane"), new[] { M.Metal });
            vanePivot.AddComponent<Rigidbody>();
            var vane = vanePivot.AddComponent<KinematicMotion>();
            vane.mode = KinematicMotion.Mode.Swing;
            vane.localAxis = Vector3.up;
            vane.openAngle = 120f;
            vane.phaseSeconds = new Vector4(4f, 6f, 4f, 6f);
            var vaneCollider = vanePivot.AddComponent<BoxCollider>();
            vaneCollider.size = new Vector3(0.1f, 0.4f, 1.6f);

            // Остановка, колонка, доска объявлений.
            var stop = new MeshBuilder();
            stop.Box(0, new Vector3(0, 1.2f, 0.9f), new Vector3(4f, 2.4f, 0.08f));
            stop.Box(0, new Vector3(-2f, 1.2f, 0.3f), new Vector3(0.08f, 2.4f, 1.2f));
            stop.Box(0, new Vector3(2f, 1.2f, 0.3f), new Vector3(0.08f, 2.4f, 1.2f));
            stop.ShedRoof(1, new Vector3(0, 2.45f, 0.3f), 1.4f, 4.4f, 0.2f, 0.1f);
            stop.Box(2, new Vector3(0, 0.45f, 0.6f), new Vector3(3.4f, 0.06f, 0.4f));
            var stopGo = B.Assemble("Остановка", new[] { M.PaintedBlue, M.Roof(0), M.FenceWood }, stop, null, 0.1f, 0.01f);
            B.AddBox(stopGo, new Vector3(0, 1.2f, 0.9f), new Vector3(4f, 2.4f, 0.1f));
            B.AddBox(stopGo, new Vector3(-2f, 1.2f, 0.3f), new Vector3(0.1f, 2.4f, 1.2f));
            B.AddBox(stopGo, new Vector3(2f, 1.2f, 0.3f), new Vector3(0.1f, 2.4f, 1.2f));
            stopGo.AddComponent<SelectableObject>().displayName = "Автобусная остановка";
            PlaceObject(stopGo, parent, new Vector2(150, 7), 0);

            var pump = new MeshBuilder();
            pump.Cylinder(0, Vector3.zero, 0.13f, 1.2f, 10);
            pump.Box(0, new Vector3(0.25f, 1.05f, 0), new Vector3(0.5f, 0.06f, 0.06f), Quaternion.Euler(0, 0, 15f));
            pump.Cylinder(0, new Vector3(0, 0.75f, -0.1f), 0.04f, 0.25f, 6, Quaternion.Euler(-90f, 0, 0));
            var pumpGo = B.Assemble("Колонка", new[] { M.PaintedBlue }, pump, null, 0.1f, 0.02f);
            var pumpCollider = pumpGo.AddComponent<CapsuleCollider>();
            pumpCollider.center = new Vector3(0, 0.6f, 0);
            pumpCollider.radius = 0.15f;
            pumpCollider.height = 1.2f;
            pumpGo.AddComponent<SelectableObject>().displayName = "Водоразборная колонка";
            PlaceObject(pumpGo, parent, new Vector2(100, 5.5f), 0);

            var board = new MeshBuilder();
            board.Box(0, new Vector3(-0.9f, 1f, 0), new Vector3(0.1f, 2f, 0.1f));
            board.Box(0, new Vector3(0.9f, 1f, 0), new Vector3(0.1f, 2f, 0.1f));
            board.Box(0, new Vector3(0, 1.4f, 0), new Vector3(2f, 1f, 0.05f));
            board.Box(1, new Vector3(0, 1.45f, -0.03f), new Vector3(1.7f, 0.75f, 0.01f));
            board.ShedRoof(0, new Vector3(0, 2.0f, 0), 0.5f, 2.3f, 0.1f, 0.05f);
            var boardGo = B.Assemble("Доска объявлений", new[] { M.FenceWood, M.PaintedWhite }, board, null, 0.1f, 0.02f);
            B.AddBox(boardGo, new Vector3(0, 1f, 0), new Vector3(2f, 2f, 0.2f));
            boardGo.AddComponent<SelectableObject>().displayName = "Доска объявлений";
            PlaceObject(boardGo, parent, new Vector2(62, 6.5f), 0);
        }

        // ---------- Ферма и скотный двор ----------

        static void BuildFarm(Transform parent)
        {
            PlaceObject(B.Barn("Коровник", "Коровник на 40 голов", 18f, 72f, 4.2f, 4.5f, M.PlasterWhite, M.Roof(0), 12), parent, new Vector2(-200, 180), 90);
            PlaceObject(B.Barn("Доильный блок", "Доильный блок", 10f, 14f, 3.6f, 2.5f, M.PlasterWhite, M.Roof(1), 2), parent, new Vector2(-152, 180), 90);
            PlaceObject(B.Barn("Телятник", "Телятник", 12f, 30f, 3.2f, 3f, M.Brick, M.Roof(3), 5), parent, new Vector2(-200, 216), 90);
            var hay = B.Canopy("Сенник", "Сенник", 15f, 30f, 6f, M.Roof(3), false);
            var stacks = new MeshBuilder();
            for (int i = 0; i < 10; i++)
            for (int level = 0; level < 3; level++)
                stacks.Box(0, new Vector3(-5f + (i % 5) * 2.5f, 0.45f + level * 0.9f, -8f + (i / 5) * 6f + level * 0.2f), new Vector3(2.3f, 0.9f, 5f));
            var stackGo = B.Assemble("Скирды", new[] { M.Hay }, stacks, null, 0.1f, 0.01f);
            stackGo.transform.SetParent(hay.transform, false);
            B.AddBox(stackGo, new Vector3(0, 1.35f, -4.6f), new Vector3(12.3f, 2.7f, 11.4f));
            PlaceObject(hay, parent, new Vector2(-130, 216), 90);

            // Силосная траншея и навозохранилище — бетонные стенки.
            var silo = new MeshBuilder();
            silo.Box(0, new Vector3(-6f, 1.5f, 0), new Vector3(0.4f, 3f, 35f));
            silo.Box(0, new Vector3(6f, 1.5f, 0), new Vector3(0.4f, 3f, 35f));
            silo.Box(0, new Vector3(0, 0.1f, 0), new Vector3(12f, 0.2f, 35f));
            silo.GableRoof(1, 1, new Vector3(0, 0.2f, 2f), 11.4f, 28f, 2.2f, 0f);
            var siloGo = B.Assemble("Силосная траншея", new[] { M.Concrete, M.Silage }, silo, null, 0.1f, 0.01f);
            B.AddBox(siloGo, new Vector3(-6f, 1.5f, 0), new Vector3(0.4f, 3f, 35f));
            B.AddBox(siloGo, new Vector3(6f, 1.5f, 0), new Vector3(0.4f, 3f, 35f));
            B.AddBox(siloGo, new Vector3(0, 1.1f, 2f), new Vector3(11.4f, 2.2f, 28f));
            siloGo.AddComponent<SelectableObject>().displayName = "Силосная траншея";
            PlaceObject(siloGo, parent, new Vector2(-255, 214), 0);

            var manure = new MeshBuilder();
            foreach (var (c, s) in new[] { (new Vector3(0, 0.75f, -10f), new Vector3(20f, 1.5f, 0.3f)), (new Vector3(0, 0.75f, 10f), new Vector3(20f, 1.5f, 0.3f)),
                         (new Vector3(-10f, 0.75f, 0), new Vector3(0.3f, 1.5f, 20f)), (new Vector3(10f, 0.75f, 0), new Vector3(0.3f, 1.5f, 20f)) })
                manure.Box(0, c, s);
            manure.Box(1, new Vector3(0, 0.6f, 0), new Vector3(19.6f, 0.2f, 19.6f));
            var manureGo = B.Assemble("Навозохранилище", new[] { M.Concrete, M.Manure }, manure, null, 0.1f, 0.01f);
            B.AddBox(manureGo, new Vector3(0, 0.75f, 0), new Vector3(20f, 1.5f, 20f));
            manureGo.AddComponent<SelectableObject>().displayName = "Навозохранилище";
            PlaceObject(manureGo, parent, new Vector2(-120, 135), 0);

            Pen("Выгульный загон", parent, L.MinMax(-250, 120, -170, 162), FenceType.Rail, 2);
        }

        static void BuildLivestock(Transform parent)
        {
            PlaceObject(B.Barn("Свинарник", "Свинарник", 10f, 24f, 3f, 2.6f, M.PlasterYellow, M.Roof(3), 4), parent, new Vector2(-60, 152), 90);
            Pen("Загон свинарника", parent, L.MinMax(-75, 122, -45, 142), FenceType.Picket, 2);
            PlaceObject(B.Barn("Овчарня", "Овчарня", 10f, 20f, 3f, 2.6f, M.DarkPlanks, M.Roof(3), 3), parent, new Vector2(-60, 195), 90);
            Pen("Загон овчарни", parent, L.MinMax(-75, 205, -45, 230), FenceType.Rail, 0);
            PlaceObject(B.Barn("Конюшня", "Конюшня", 10f, 20f, 3.4f, 2.8f, M.WallPlanks(4), M.Roof(0), 3), parent, new Vector2(0, 128), 90);
            Pen("Левада", parent, L.MinMax(-20, 140, 25, 182), FenceType.Rail, 0);
            PlaceObject(B.Barn("Птичник", "Птичник", 10f, 30f, 3f, 2.6f, M.PlasterWhite, M.Roof(1), 6), parent, new Vector2(5, 210), 90);
            Pen("Выгул птичника", parent, L.MinMax(-10, 218, 20, 236), FenceType.ChainLink, 0);
        }

        // ---------- Машинный двор, ток, элеватор ----------

        static void BuildMachineYard(Transform parent)
        {
            PlaceObject(B.Canopy("Навес для техники", "Навес для техники", 12f, 36f, 5f, M.Roof(0), true), parent, new Vector2(105, 185), 90);
            PlaceObject(B.Barn("Мастерская", "Мастерская с ямой", 12f, 18f, 5f, 2.5f, M.Brick, M.Roof(0), 3), parent, new Vector2(75, 140), 0);

            var fuel = new MeshBuilder();
            fuel.Box(0, new Vector3(0, 0.1f, 0), new Vector3(10f, 0.2f, 8f));
            var side = Quaternion.Euler(0, 0, 90f);
            fuel.Cylinder(1, new Vector3(2.5f, 1.6f, -1.8f), 1.2f, 5f, 14, side);
            fuel.Cylinder(1, new Vector3(2.5f, 1.6f, 1.8f), 1.2f, 5f, 14, side);
            fuel.Box(0, new Vector3(0, 0.6f, -1.8f), new Vector3(4.6f, 0.8f, 0.4f));
            fuel.Box(0, new Vector3(0, 0.6f, 1.8f), new Vector3(4.6f, 0.8f, 0.4f));
            fuel.Box(2, new Vector3(-3.5f, 0.9f, 0), new Vector3(0.8f, 1.6f, 0.6f));
            var fuelGo = B.Assemble("Заправка", new[] { M.Concrete, M.PaintedWhite, M.PaintedRed }, fuel, null, 0.1f, 0.01f);
            B.AddBox(fuelGo, new Vector3(0, 1.6f, -1.8f), new Vector3(5f, 2.4f, 2.4f));
            B.AddBox(fuelGo, new Vector3(0, 1.6f, 1.8f), new Vector3(5f, 2.4f, 2.4f));
            B.AddBox(fuelGo, new Vector3(-3.5f, 0.9f, 0), new Vector3(0.8f, 1.6f, 0.6f));
            fuelGo.AddComponent<SelectableObject>().displayName = "Заправка";
            PlaceObject(fuelGo, parent, new Vector2(130, 135), 0);
        }

        static void BuildGrain(Transform parent)
        {
            PlaceObject(B.Canopy("Крытый ток", "Крытый ток", 20f, 50f, 7f, M.Roof(0), true), parent, new Vector2(230, 175), 90);
            PlaceObject(B.Barn("Весовая", "Весовая", 4f, 6f, 2.8f, 1.2f, M.PlasterWhite, M.Roof(1), 1, false), parent, new Vector2(182, 215), 0);
            var scale = new MeshBuilder();
            scale.Box(0, new Vector3(0, 0.15f, 0), new Vector3(3.2f, 0.3f, 16f));
            var scaleGo = B.Assemble("Автовесы", new[] { M.Concrete }, scale, null, 0.1f, 0.01f);
            B.AddBox(scaleGo, new Vector3(0, 0.15f, 0), new Vector3(3.2f, 0.3f, 16f));
            PlaceObject(scaleGo, parent, new Vector2(192, 215), 0);

            // Элеватор: 4 силоса (выпуклые Mesh Collider), башня, галерея над путями и загрузочная труба.
            var elevator = new GameObject("Элеватор");
            var silo = new MeshBuilder();
            silo.Cylinder(0, Vector3.zero, 3.5f, 22f, 16, default, false);
            silo.Cone(0, new Vector3(0, 22f, 0), 3.6f, 1.6f, 16);
            var siloCollider = new MeshBuilder();
            siloCollider.Cylinder(0, Vector3.zero, 3.5f, 23.6f, 10);
            var siloColliderMesh = M.SaveMesh(siloCollider.Build("Silo_Collider"), "Silo_Collider");
            for (int i = 0; i < 4; i++)
            {
                var s = B.Assemble($"Силос {i + 1}", new[] { M.Concrete }, silo, null, 0.1f, 0.004f);
                s.transform.SetParent(elevator.transform, false);
                s.transform.localPosition = new Vector3(-6f + (i % 2) * 7.5f, 0, -3.75f + (i / 2) * 7.5f);
                var mc = s.AddComponent<MeshCollider>();
                mc.sharedMesh = siloColliderMesh;
                mc.convex = true;
            }
            var tower = new MeshBuilder();
            tower.Box(0, new Vector3(6f, 16f, 0), new Vector3(6f, 32f, 6f));
            tower.Box(1, new Vector3(6f, 26f, 15f), new Vector3(2.2f, 2.4f, 30f));
            tower.Cylinder(1, new Vector3(6f, 5f, 30f), 0.25f, 20f, 8);
            for (int i = 0; i < 6; i++) tower.Box(2, new Vector3(2.98f, 6f + i * 4.5f, 0), new Vector3(0.04f, 1.4f, 2.5f));
            var towerGo = B.Assemble("Башня элеватора", new[] { M.Concrete, M.Metal, M.Glass }, tower, null, 0.1f, 0.004f);
            towerGo.transform.SetParent(elevator.transform, false);
            B.AddBox(towerGo, new Vector3(6f, 16f, 0), new Vector3(6f, 32f, 6f));
            B.AddBox(towerGo, new Vector3(6f, 26f, 15f), new Vector3(2.2f, 2.4f, 30f));
            elevator.AddComponent<SelectableObject>().displayName = "Элеватор";
            PlaceObject(elevator, parent, new Vector2(240, 232), 0);

            var platform = new MeshBuilder();
            platform.Box(0, new Vector3(0, 0.6f, 0), new Vector3(100f, 1.2f, 3f));
            var platformGo = B.Assemble("Погрузочная эстакада", new[] { M.Concrete }, platform, null, 0.1f, 0.004f);
            B.AddBox(platformGo, new Vector3(0, 0.6f, 0), new Vector3(100f, 1.2f, 3f));
            PlaceObject(platformGo, parent, new Vector2(250, L.RailZ - 4.5f), 0);
        }

        // ---------- Стройка, взлётка ----------

        /// <summary>
        /// Площадка стройки коровника (статика). Планировка под технику этапа 5 (ConstructionBuilder): котлован
        /// (-300…-282, -62…-42) — посередине запада; к востоку от него экскаватор и полоса самосвала x = -273;
        /// на севере — отвал, который планирует бульдозер; на юге — склад поддонов, автокран и плита фундамента.
        /// Песок и щебень — к западному забору, вагончик — в северо-западный угол.
        /// </summary>
        static void BuildConstruction(Transform parent)
        {
            Pen("Ограждение стройки", parent, L.Construction, FenceType.ChainLink, 1, 8f);

            var trailer = new MeshBuilder();
            trailer.Box(0, new Vector3(0, 1.6f, 0), new Vector3(6f, 2.6f, 2.5f));
            trailer.Box(1, new Vector3(0, 0.15f, 0), new Vector3(6.2f, 0.3f, 2.4f));
            for (int i = 0; i < 2; i++) trailer.Box(2, new Vector3(-1.5f + i * 3f, 1.9f, -1.27f), new Vector3(1.1f, 0.9f, 0.04f));
            trailer.Box(3, new Vector3(2.4f, 1.3f, -1.27f), new Vector3(0.8f, 1.9f, 0.04f));
            var trailerGo = B.Assemble("Вагончик прорабов", new[] { M.PaintedBlue, M.Metal, M.Glass, M.Door }, trailer, null, 0.1f, 0.01f);
            B.AddBox(trailerGo, new Vector3(0, 1.5f, 0), new Vector3(6f, 2.9f, 2.5f));
            trailerGo.AddComponent<SelectableObject>().displayName = "Вагончик прорабов";
            PlaceObject(trailerGo, parent, new Vector2(-302, -28), 0);

            GameObject Pile(string name, Material mat, float radius, float height)
            {
                var mb = new MeshBuilder();
                mb.Cone(0, Vector3.zero, radius, height, 18);
                var go = B.Assemble(name, new[] { mat }, mb, null, 0.1f, 0.006f);
                var simple = new MeshBuilder();
                simple.Cone(0, Vector3.zero, radius, height, 8);
                var collider = go.AddComponent<MeshCollider>();
                collider.sharedMesh = M.SaveMesh(simple.Build(name + "_Collider"), name.Replace(' ', '_') + "_Collider");
                collider.convex = true;
                go.AddComponent<SelectableObject>().displayName = name;
                return go;
            }
            PlaceObject(Pile("Куча песка", M.Sand, 6f, 3f), parent, new Vector2(-303, -80), 0, -0.2f);
            PlaceObject(Pile("Куча щебня", M.Gravel, 4.5f, 2.4f), parent, new Vector2(-304, -68), 0, -0.2f);

            // Плита фундамента коровника 12 × 10 м (сюда кран ставит поддоны кирпича) с выпусками арматуры по краю.
            const float slabW = 12f, slabL = 10f, slabH = 0.45f;
            var slab = new MeshBuilder();
            slab.Box(0, new Vector3(0, slabH * 0.5f - 0.2f, 0), new Vector3(slabW, slabH + 0.4f, slabL), default, 1f, true);
            for (float x = -slabW * 0.5f + 0.3f; x <= slabW * 0.5f - 0.29f; x += 0.8f)
            for (int side = -1; side <= 1; side += 2)
                slab.Box(1, new Vector3(x, slabH + 0.35f, side * (slabL * 0.5f - 0.25f)), new Vector3(0.025f, 0.7f, 0.025f));
            var slabGo = B.Assemble("Фундамент коровника", new[] { M.Concrete, M.Metal }, slab, null, 0.1f, 0.006f);
            B.AddBox(slabGo, new Vector3(0, slabH * 0.5f - 0.2f, 0), new Vector3(slabW, slabH + 0.4f, slabL));
            slabGo.AddComponent<SelectableObject>().displayName = "Фундамент коровника";
            // Плита горизонтальна: верх на высоте самой высокой точки рельефа под ней + 0,25 м.
            float top = Mathf.Max(H(new Vector2(-292, -92)), H(new Vector2(-280, -92)), H(new Vector2(-292, -82)), H(new Vector2(-280, -82)), H(new Vector2(-286, -87)));
            PlaceObject(slabGo, parent, new Vector2(-286, -87), 0);
            slabGo.transform.position = L.ToWorld(new Vector2(-286, -87), top + 0.25f - slabH);
            // Поддоны кирпича — физические тела, их ставит ConstructionBuilder (склад у восточного забора).
        }

        /// <summary>
        /// Навес Ан-2: у обычного навеса стойки через 5,5 м по всем сторонам, а размах крыла 18,2 м в них не
        /// пройдёт. Здесь передняя (северная) сторона открыта на всю ширину 22 м, над проёмом — балка.
        /// Строится до запекания NavMesh, чтобы сетка видела именно эти стойки.
        /// </summary>
        static GameObject An2Hangar()
        {
            const float width = 22f, length = 20f, height = 6f;
            var palette = new[] { M.Metal, M.Roof(0), M.Concrete };
            var mb = new MeshBuilder();
            mb.Box(2, new Vector3(0, 0.1f, 0), new Vector3(width, 0.2f, length));
            var posts = new List<Vector3>();
            for (int i = 0; i <= 4; i++) posts.Add(new Vector3(-width * 0.5f + width * i / 4f, height * 0.5f, -length * 0.5f));   // задняя стена
            foreach (float z in new[] { -length / 6f, length / 6f, length * 0.5f })
            {
                posts.Add(new Vector3(-width * 0.5f, height * 0.5f, z));
                posts.Add(new Vector3(width * 0.5f, height * 0.5f, z));
            }
            foreach (var p in posts) mb.Box(0, p, new Vector3(0.25f, height, 0.25f));
            mb.Box(0, new Vector3(0, height - 0.25f, length * 0.5f), new Vector3(width, 0.5f, 0.3f));   // балка над проёмом
            mb.ShedRoof(1, new Vector3(0, height, 0), width, length, 1.2f, 0.5f);
            var go = new GameObject("Навес для Ан-2");
            var visual = B.Assemble("Навес для Ан-2_Visual", palette, mb, null, 0.1f, 0.006f);
            visual.transform.SetParent(go.transform, false);
            foreach (var p in posts) B.AddBox(go, p, new Vector3(0.25f, height, 0.25f));
            B.AddBox(go, new Vector3(0, height - 0.25f, length * 0.5f), new Vector3(width, 0.5f, 0.3f));
            B.AddBox(go, new Vector3(0, height + 0.6f, 0), new Vector3(width + 1f, 0.3f, length + 1f));
            B.AddBox(go, new Vector3(0, 0.1f, 0), new Vector3(width, 0.2f, length));
            go.AddComponent<SelectableObject>().displayName = "Навес для Ан-2";
            return go;
        }

        static void BuildAirstrip(Transform parent, Transform kinematic)
        {
            PlaceObject(An2Hangar(), parent, new Vector2(30, -408), 0);
            var tank = new MeshBuilder();
            tank.Cylinder(0, new Vector3(-2.5f, 1.4f, 0), 1.1f, 5f, 14, Quaternion.Euler(0, 0, -90f));
            tank.Box(1, new Vector3(0, 0.15f, 0), new Vector3(6f, 0.3f, 3f));
            var tankGo = B.Assemble("Заправка авиатоплива", new[] { M.PaintedWhite, M.Concrete }, tank, null, 0.1f, 0.01f);
            B.AddBox(tankGo, new Vector3(0, 1.4f, 0), new Vector3(5f, 2.2f, 2.2f));
            PlaceObject(tankGo, parent, new Vector2(52, -415), 90);

            // Ветроуказатель: мачта статическая, «колдун» — Kinematic Rigidbody, поворачивается по ветру.
            var mast = new MeshBuilder();
            mast.Cylinder(0, Vector3.zero, 0.08f, 6f, 8);
            var mastGo = B.Assemble("Мачта ветроуказателя", new[] { M.PaintedWhite }, mast, null, 0.1f, 0.01f);
            var mastCollider = mastGo.AddComponent<CapsuleCollider>();
            mastCollider.center = new Vector3(0, 3f, 0);
            mastCollider.height = 6f;
            mastCollider.radius = 0.1f;
            PlaceObject(mastGo, parent, new Vector2(360, -362), 0);

            var pivot = new GameObject("Ветроуказатель");
            pivot.transform.SetParent(kinematic, false);
            pivot.transform.position = mastGo.transform.position + Vector3.up * 5.8f;
            var sock = new MeshBuilder();
            for (int i = 0; i < 4; i++)
            {
                float r0 = 0.35f - i * 0.06f;
                sock.Cylinder(i % 2, new Vector3(0, 0, 0.1f + i * 0.6f), r0, 0.6f, 10, Quaternion.Euler(90f, 0, 0), false, 1f, r0 - 0.06f);
            }
            MeshObject("Колдун", pivot.transform, sock.Build("Windsock"), new[] { M.PaintedRed, M.PaintedWhite });
            pivot.AddComponent<Rigidbody>();
            var spin = pivot.AddComponent<KinematicMotion>();
            spin.mode = KinematicMotion.Mode.Swing;
            spin.localAxis = Vector3.up;
            spin.openAngle = 70f;
            spin.phaseSeconds = new Vector4(10f, 8f, 10f, 8f);
            var sockCollider = pivot.AddComponent<BoxCollider>();
            sockCollider.center = new Vector3(0, 0, 1.3f);
            sockCollider.size = new Vector3(0.6f, 0.6f, 2.4f);
            pivot.AddComponent<SelectableObject>().displayName = "Ветроуказатель (Kinematic)";
        }

        // ---------- Вода, мост, железная дорога ----------

        static void BuildWater(Transform parent)
        {
            var mb = new MeshBuilder();
            const float halfWidth = 15f, step = 8f;
            for (float x = -L.Half; x < L.Half; x += step)
            {
                float x1 = x + step;
                float z0 = L.RiverZ(x), z1 = L.RiverZ(x1);
                var a = new Vector3(x, 0, z0 - halfWidth);
                var b = new Vector3(x, 0, z0 + halfWidth);
                var c = new Vector3(x1, 0, z1 + halfWidth);
                var d = new Vector3(x1, 0, z1 - halfWidth);
                mb.Quad(0, a, b, c, d, 0.1f);
            }
            var river = MeshObject("Река", parent, M.SaveMesh(mb.Build("River"), "River"), new[] { M.Water });
            river.transform.position = L.ToWorld(Vector2.zero, L.WaterLevel);

            var pond = new MeshBuilder();
            const int segments = 32;
            for (int i = 0; i < segments; i++)
            {
                float a0 = i * Mathf.PI * 2 / segments, a1 = (i + 1) * Mathf.PI * 2 / segments;
                pond.Tri(0, Vector3.zero, new Vector3(Mathf.Cos(a1), 0, Mathf.Sin(a1)) * L.PondRadius, new Vector3(Mathf.Cos(a0), 0, Mathf.Sin(a0)) * L.PondRadius, 0.1f);
            }
            var pondGo = MeshObject("Пруд", parent, M.SaveMesh(pond.Build("Pond"), "Pond"), new[] { M.Water });
            pondGo.transform.position = L.ToWorld(L.Pond, L.WaterLevel);
            foreach (var r in parent.GetComponentsInChildren<MeshRenderer>()) r.shadowCastingMode = ShadowCastingMode.Off;
        }

        static void BuildBridge(Transform parent)
        {
            float z = L.RiverZ(0f);
            const float length = 52f, width = 6f;
            float deckY = L.BaseHeight + 0.35f;
            var mb = new MeshBuilder();
            mb.Box(0, new Vector3(0, 0, 0), new Vector3(width, 0.3f, length));
            for (float t = -length * 0.5f + 1f; t <= length * 0.5f - 1f; t += 2.5f)
            {
                mb.Box(0, new Vector3(-width * 0.5f, 0.6f, t), new Vector3(0.15f, 1.2f, 0.15f));
                mb.Box(0, new Vector3(width * 0.5f, 0.6f, t), new Vector3(0.15f, 1.2f, 0.15f));
            }
            mb.Box(0, new Vector3(-width * 0.5f, 1.15f, 0), new Vector3(0.12f, 0.12f, length));
            mb.Box(0, new Vector3(width * 0.5f, 1.15f, 0), new Vector3(0.12f, 0.12f, length));
            for (float t = -12f; t <= 12f; t += 6f)
            {
                mb.Cylinder(1, new Vector3(-width * 0.35f, -5f, t), 0.22f, 5f, 8);
                mb.Cylinder(1, new Vector3(width * 0.35f, -5f, t), 0.22f, 5f, 8);
            }
            var go = B.Assemble("Деревянный мост", new[] { M.FenceWood, M.Bark }, mb, null, 0.1f, 0.006f);
            B.AddBox(go, Vector3.zero, new Vector3(width, 0.3f, length));
            B.AddBox(go, new Vector3(-width * 0.5f, 0.6f, 0), new Vector3(0.2f, 1.2f, length));
            B.AddBox(go, new Vector3(width * 0.5f, 0.6f, 0), new Vector3(0.2f, 1.2f, length));
            go.AddComponent<SelectableObject>().displayName = "Деревянный мост";
            go.transform.SetParent(parent, false);
            go.transform.position = L.ToWorld(new Vector2(0, z), deckY);
        }

        static void BuildRail(Transform parent, Transform kinematic)
        {
            float startX = L.RailStartX, endX = L.Half;
            const float chunk = 96f;
            float baseY = L.BaseHeight;
            for (float x0 = startX; x0 < endX; x0 += chunk)
            {
                float x1 = Mathf.Min(endX, x0 + chunk), len = x1 - x0;
                var mb = new MeshBuilder();
                mb.Box(0, new Vector3(len * 0.5f, 0.2f, 0), new Vector3(len, 0.4f, 3.4f));
                for (float t = 0.3f; t < len; t += 0.6f)
                    mb.Box(1, new Vector3(t, 0.47f, 0), new Vector3(0.25f, 0.14f, 2.6f));
                mb.Box(2, new Vector3(len * 0.5f, 0.62f, -0.76f), new Vector3(len, 0.15f, 0.08f));
                mb.Box(2, new Vector3(len * 0.5f, 0.62f, 0.76f), new Vector3(len, 0.15f, 0.08f));
                var go = B.Assemble($"Путь {x0:0}", new[] { M.Gravel, M.DarkPlanks, M.Metal }, mb, null, 0.1f, 0.004f);
                B.AddBox(go, new Vector3(len * 0.5f, 0.3f, 0), new Vector3(len, 0.6f, 3.4f));
                go.transform.SetParent(parent, false);
                go.transform.position = L.ToWorld(new Vector2(x0, L.RailZ), baseY - 0.1f);
            }

            var stopper = new MeshBuilder();
            stopper.Box(0, new Vector3(0, 0.9f, 0), new Vector3(0.6f, 1.2f, 2.6f));
            stopper.Box(1, new Vector3(-0.32f, 1.1f, 0), new Vector3(0.05f, 0.3f, 2f));
            var stopperGo = B.Assemble("Тупиковый упор", new[] { M.Metal, M.PaintedRed }, stopper, null, 0.1f, 0.01f);
            B.AddBox(stopperGo, new Vector3(0, 0.9f, 0), new Vector3(0.6f, 1.2f, 2.6f));
            stopperGo.transform.SetParent(parent, false);
            stopperGo.transform.position = L.ToWorld(new Vector2(startX, L.RailZ), baseY);

            // Переезд со шлагбаумами (Kinematic: поднимаются и опускаются по циклу, толкают динамические тела).
            const float crossX = 400f;
            foreach (int s in new[] { -1, 1 })
            {
                var postPos = new Vector2(crossX + s * 5.5f, L.RailZ + s * 6f);
                var post = new MeshBuilder();
                post.Box(0, new Vector3(0, 0.6f, 0), new Vector3(0.3f, 1.2f, 0.3f));
                var postGo = B.Assemble("Стойка шлагбаума", new[] { M.PaintedWhite }, post, null, 0.1f, 0.01f);
                B.AddBox(postGo, new Vector3(0, 0.6f, 0), new Vector3(0.3f, 1.2f, 0.3f));
                PlaceObject(postGo, parent, postPos, 0, 0f);

                var pivot = new GameObject("Шлагбаум");
                pivot.transform.SetParent(kinematic, false);
                pivot.transform.position = postGo.transform.position + Vector3.up * 1.1f;
                pivot.transform.rotation = Quaternion.Euler(0, s < 0 ? 0f : 180f, 0);
                var arm = new MeshBuilder();
                for (int i = 0; i < 7; i++) arm.Box(i % 2, new Vector3(0.5f + i, 0, 0), new Vector3(1f, 0.12f, 0.08f));
                MeshObject("Стрела", pivot.transform, arm.Build("Barrier_Arm"), new[] { M.PaintedWhite, M.PaintedRed });
                var armCollider = pivot.AddComponent<BoxCollider>();
                armCollider.center = new Vector3(3.5f, 0, 0);
                armCollider.size = new Vector3(7f, 0.15f, 0.1f);
                pivot.AddComponent<Rigidbody>();
                var motion = pivot.AddComponent<KinematicMotion>();
                motion.mode = KinematicMotion.Mode.Swing;
                motion.localAxis = Vector3.forward;
                motion.openAngle = 80f;
                pivot.AddComponent<SelectableObject>().displayName = "Шлагбаум переезда (Kinematic)";
            }
        }

        // ---------- Фонари, валуны, реквизит ----------

        static void BuildStreetLamps(Transform parent)
        {
            for (float x = -195f; x <= 380f; x += 40f) Place(lamp, parent, new Vector2(x, 5.2f), 0f);
            for (float x = -195f; x <= 40f; x += 40f) Place(lamp, parent, new Vector2(x, -105.2f), 0f);
            foreach (var t in parent.GetComponentsInChildren<Transform>()) t.gameObject.layer = PropsLayer;
        }

        static void BuildBoulders(Transform parent)
        {
            var rnd = new Random(77);
            int placed = 0;
            for (int attempt = 0; attempt < 400 && placed < 24; attempt++)
            {
                var road = L.Roads[rnd.Next(L.Roads.Length)];
                int seg = rnd.Next(road.points.Length - 1);
                Vector2 a = road.points[seg], b = road.points[seg + 1];
                Vector2 p = Vector2.Lerp(a, b, (float)rnd.NextDouble());
                Vector2 n = Vector2.Perpendicular((b - a).normalized) * (road.width * 0.5f + 2.5f) * (rnd.NextDouble() < 0.5 ? -1 : 1);
                p += n;
                if (L.Core.Contains(p) || !L.IsOpenGround(p.x, p.y, 1.5f)) continue;
                var go = Place(boulder, parent, p, (float)rnd.NextDouble() * 360f, -0.15f);
                go.transform.localScale = Vector3.one * (0.7f + 0.8f * (float)rnd.NextDouble());
                SetLayer(go, PropsLayer);
                placed++;
            }
        }

        static void BuildDynamicProps(Transform parent)
        {
            void Put(GameObject prefab, Vector2 p, float yaw, float y = 0.02f)
            {
                var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
                go.transform.SetPositionAndRotation(L.ToWorld(p, H(p) + y), Quaternion.Euler(0, yaw, 0));
                SetLayer(go, PropsLayer);
            }
            // У двора игрока: бочки, ящики, рулоны.
            Put(barrel, new Vector2(18f, 4.8f), 0); Put(barrel, new Vector2(18.8f, 5.2f), 0); Put(barrel, new Vector2(19.5f, 4.6f), 0);
            Put(crate, new Vector2(24f, 4.9f), 10); Put(crate, new Vector2(24.7f, 4.9f), -5); Put(crate, new Vector2(24.35f, 4.9f), 30, 0.65f);
            // Рулоны — между краем дороги (z 4) и забором (z 6): при z 4.2 они заходили на проезжую часть.
            Put(hayBale, new Vector2(42f, 5.2f), 0); Put(hayBale, new Vector2(44.5f, 5.2f), 15);
            // У сенника, заправки и магазина.
            for (int i = 0; i < 8; i++) Put(hayBale, new Vector2(-112f + (i % 4) * 1.6f, 205f + (i / 4) * 3f), 90);
            for (int i = 0; i < 5; i++) Put(barrel, new Vector2(138f + (i % 3) * 0.7f, 128f + (i / 3) * 0.7f), 0);
            for (int i = 0; i < 4; i++) Put(crate, new Vector2(88f + i * 0.75f, 9f), i * 12f);
        }

        // ---------- Камера и житель ----------

        static (Camera, GameObject, GameObject) SetupCameraAndPlayer(L.Yard playerYard)
        {
            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.3f;
            cam.farClipPlane = 700f;
            var distances = new float[32];
            distances[PropsLayer] = 160f;
            cam.layerCullDistances = distances;
            camGo.AddComponent<AudioListener>();
            var data = camGo.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = true;
            camGo.transform.position = L.ToWorld(playerYard.front + new Vector2(0, -30), L.BaseHeight + 25f);
            camGo.transform.rotation = Quaternion.Euler(45f, 0, 0);
            var sims = camGo.AddComponent<SimsCamera>();
            sims.bounds = new Rect(40f, 40f, L.Size - 80f, L.Size - 80f);

            Vector2 spawn = playerYard.Point(8.5f, -1.8f);
            var villager = (GameObject)PrefabUtility.InstantiatePrefab(villagerPrefab);
            villager.name = "Житель (игрок)";
            villager.transform.SetPositionAndRotation(L.ToWorld(spawn, H(spawn) + 0.05f), Quaternion.Euler(0, playerYard.yaw + 180f, 0));

            var controls = new GameObject("Управление");
            controls.AddComponent<VillageControls>().defaultVillager = villager.GetComponent<VillagerController>();
            var overlay = controls.AddComponent<ColliderOverlay>();
            overlay.lineMaterial = LineMaterial();
            controls.AddComponent<PerfOverlay>().visible = false;
            return (cam, villager, controls);
        }

        static Material LineMaterial()
        {
            string path = M.MaterialsFolder + "/Debug_Lines.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(Shader.Find("Hidden/Internal-Colored"));
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_Cull", (int)CullMode.Off);
            mat.SetInt("_ZWrite", 0);
            mat.SetInt("_ZTest", (int)CompareFunction.LessEqual);
            EditorUtility.SetDirty(mat);
            return mat;
        }
    }
}
