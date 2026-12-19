using System.Diagnostics;
using System.IO;
using Unity.AI.Navigation;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using Village.Life;
using L = Village.EditorTools.World.VillageLayout;
using M = Village.EditorTools.World.VillageAssets;
using Debug = UnityEngine.Debug;

namespace Village.EditorTools.World
{
    /// <summary>
    /// NavMesh деревни (этап «Жизнь»): области со стоимостью (дорога 1, трава 2, пашня 5, грядки 10),
    /// агент Humanoid под калитку 1,2 м, NavMeshSurface по физическим коллайдерам (террейн, деревья, здания,
    /// заборы) в объёме «деревня + ферма + луг + мост + дорога на юг до навеса Ан-2». Динамические объекты
    /// (калитки, бочки) в запекание не попадают — калитку житель распахивает капсулой, проём остаётся в NavMesh.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static partial class NavMeshBaker
    {
        public const string DataPath = M.Generated + "/NavMesh/01_Village_NavMesh.asset";

        /// <summary>Объём запекания в локальных координатах карты (x, z): вся жилая часть и юг до взлётки.</summary>
        public static readonly Rect Region = L.MinMax(-335f, -430f, 335f, 300f);

        public const float AgentRadius = 0.3f, AgentHeight = 1.8f, AgentClimb = 0.4f, AgentSlope = 40f;
        /// <summary>Вокcель 0,15 м: эрозия радиусом 0,3 м — ровно 2 вокселя, проём калитки 1,2 м остаётся проходимым.</summary>
        public const float VoxelSize = 0.15f;
        public const int TileSize = 256;

        public static void Bake(LifeContext ctx)
        {
            var timer = Stopwatch.StartNew();
            ConfigureProjectSettings();

            // Реквизит, который должен попасть в NavMesh (лавочки, площадка, мостки, пандусы моста).
            PeopleBuilder.CreateProps(ctx);

            var root = ctx.Group("Навигация");
            AddAreaVolumes(ctx, root);

            // Динамика не запекается: калитки на HingeJoint, бочки, шлагбаумы двигаются.
            var ignore = ctx.dynamics.GetComponent<NavMeshModifier>();
            if (ignore == null) ignore = ctx.dynamics.AddComponent<NavMeshModifier>();
            ignore.ignoreFromBuild = true;
            ignore.applyToChildren = true;

            var surfaceGo = new GameObject("NavMesh деревни");
            surfaceGo.transform.SetParent(root, false);
            Vector2 c = Region.center;
            surfaceGo.transform.position = L.ToWorld(c, 0f);
            var surface = surfaceGo.AddComponent<NavMeshSurface>();
            surface.agentTypeID = 0;
            surface.collectObjects = CollectObjects.Volume;
            surface.center = new Vector3(0f, 40f, 0f);
            surface.size = new Vector3(Region.width, 80f, Region.height);
            surface.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
            surface.layerMask = ~0;
            surface.defaultArea = NavAreas.Walkable;
            surface.ignoreNavMeshAgent = true;
            surface.ignoreNavMeshObstacle = true;
            surface.overrideVoxelSize = true;
            surface.voxelSize = VoxelSize;
            surface.overrideTileSize = true;
            surface.tileSize = TileSize;
            surface.minRegionArea = 2f;
            surface.buildHeightMesh = false;

            Physics.SyncTransforms();
            surface.BuildNavMesh();
            SaveData(surface);

            var tri = NavMesh.CalculateTriangulation();
            Debug.Log($"[Village] NavMesh запечён за {timer.Elapsed.TotalSeconds:0.0} с: {tri.indices.Length / 3} треугольников, " +
                      $"область {Region.width:0}×{Region.height:0} м, воксель {VoxelSize} м");
        }

        /// <summary>
        /// ProjectSettings/NavMeshAreas.asset: имена и стоимости областей 3–5, стоимость травы (Walkable) 2,
        /// параметры агента Humanoid. Стоимость пути = Σ длина участка × стоимость области, поэтому житель
        /// сделает крюк по дороге, если он короче удвоенного пути по траве.
        /// </summary>
        public static void ConfigureProjectSettings()
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/NavMeshAreas.asset");
            if (assets == null || assets.Length == 0)
            {
                Debug.LogWarning("[Village] Не найден ProjectSettings/NavMeshAreas.asset");
                return;
            }
            var so = new SerializedObject(assets[0]);
            var areas = so.FindProperty("areas");
            void Area(int index, string name, float cost)
            {
                var a = areas.GetArrayElementAtIndex(index);
                if (!string.IsNullOrEmpty(name)) a.FindPropertyRelative("name").stringValue = name;
                a.FindPropertyRelative("cost").floatValue = cost;
            }
            Area(NavAreas.Walkable, null, 2f);
            Area(NavAreas.Road, "Дорога", 1f);
            Area(NavAreas.Plough, "Пашня", 5f);
            Area(NavAreas.Garden, "Грядки", 10f);

            var settings = so.FindProperty("m_Settings");
            for (int i = 0; i < settings.arraySize; i++)
            {
                var s = settings.GetArrayElementAtIndex(i);
                if (s.FindPropertyRelative("agentTypeID").intValue != 0) continue;
                s.FindPropertyRelative("agentRadius").floatValue = AgentRadius;
                s.FindPropertyRelative("agentHeight").floatValue = AgentHeight;
                s.FindPropertyRelative("agentClimb").floatValue = AgentClimb;
                s.FindPropertyRelative("agentSlope").floatValue = AgentSlope;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        // ---------- Области ----------

        static void AddAreaVolumes(LifeContext ctx, Transform root)
        {
            var group = new GameObject("Области NavMesh").transform;
            group.SetParent(root, false);

            // Дороги: повёрнутый прямоугольник на каждый отрезок полилинии (длина + ширина, чтобы стыки перекрылись).
            foreach (var road in L.Roads)
            {
                for (int i = 0; i < road.points.Length - 1; i++)
                {
                    Vector2 a = road.points[i], b = road.points[i + 1];
                    Vector2 mid = (a + b) * 0.5f, d = b - a;
                    float yaw = Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg;
                    Volume(group, "Дорога", ctx.World(mid), yaw, new Vector3(road.width, 10f, d.magnitude + road.width), NavAreas.Road);
                }
            }

            foreach (var field in L.Fields)
                Volume(group, "Пашня", ctx.World(field.center), 0f, new Vector3(field.width, 24f, field.height), NavAreas.Plough);

            foreach (var y in ctx.yards)
            {
                var g = L.GardenRect(y);
                Volume(group, $"Грядки двора {y.index + 1}", ctx.World(g.center), 0f, new Vector3(g.width, 6f, g.height), NavAreas.Garden);
            }

            // Река: отрезки по 10 м вдоль русла z = RiverZ(x), повёрнутые по касательной (dz/dx — разностью),
            // ширина ±14,5 м (там дно ниже уровня воды). Верх объёма 19,2 м — ниже настила моста (20,5 м).
            const float bottom = L.WaterLevel - 6.5f, top = L.WaterLevel + 0.7f, step = 10f;
            for (float x = Region.xMin - step; x < Region.xMax + step; x += step)
            {
                float x0 = x, x1 = x + step;
                var a = new Vector2(x0, L.RiverZ(x0));
                var b = new Vector2(x1, L.RiverZ(x1));
                Vector2 mid = (a + b) * 0.5f, d = b - a;
                float yaw = Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg;
                Volume(group, "Река", L.ToWorld(mid, (bottom + top) * 0.5f), yaw, new Vector3(29f, top - bottom, d.magnitude + 1f), NavAreas.NotWalkable);
            }

            // Пруд: три квадрата, повёрнутые на 0°, 30°, 60°, — двенадцатиугольник радиусом 16–16,6 м
            // (вода стоит до r ≈ 17,7 м; полоска мелководья у берега остаётся для рыбаков).
            for (int k = 0; k < 3; k++)
                Volume(group, "Пруд", L.ToWorld(L.Pond, (bottom + top) * 0.5f), k * 30f, new Vector3(32.4f, top - bottom, 32.4f), NavAreas.NotWalkable);
        }

        static void Volume(Transform parent, string name, Vector3 center, float yaw, Vector3 size, int area)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(center, Quaternion.Euler(0f, yaw, 0f));
            var v = go.AddComponent<NavMeshModifierVolume>();
            v.center = Vector3.zero;
            v.size = size;
            v.area = area;
        }

        static void SaveData(NavMeshSurface surface)
        {
            if (surface.navMeshData == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(DataPath));
            AssetDatabase.Refresh();
            AssetDatabase.DeleteAsset(DataPath);
            surface.navMeshData.name = "01_Village_NavMesh";
            AssetDatabase.CreateAsset(surface.navMeshData, DataPath);
            EditorUtility.SetDirty(surface);
        }
    }
}
