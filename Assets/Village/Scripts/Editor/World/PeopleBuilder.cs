using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using Village.Life;
using Village.Transforms;
using B = Village.EditorTools.World.BuildingFactory;
using L = Village.EditorTools.World.VillageLayout;
using M = Village.EditorTools.World.VillageAssets;
using Debug = UnityEngine.Debug;
using Random = System.Random;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Этап «Жизнь», люди: умные объекты (дом, колодец, огород, ферма, центр, луг, рыбалка, навес Ан-2…) со слотами
    /// на проходимой земле, 60 жителей по ролям PRD с домами по дворам, часы с ночными огнями, HUD и кольцо выбора.
    /// Реквизит, который должен попасть в NavMesh (лавочки, площадка, мостки, пандусы моста), создаёт
    /// <see cref="CreateProps"/> — его вызывает <see cref="NavMeshBaker.Bake"/> до запекания.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static partial class PeopleBuilder
    {
        const int PropsLayer = VillageBuilder.PropsLayer;
        const string PropsGroup = "Реквизит жителей";

        static readonly Color[] TopColors =
        {
            new(0.62f, 0.16f, 0.14f), new(0.2f, 0.36f, 0.62f), new(0.26f, 0.45f, 0.25f), new(0.85f, 0.6f, 0.18f),
            new(0.45f, 0.3f, 0.55f), new(0.9f, 0.9f, 0.86f), new(0.4f, 0.28f, 0.2f), new(0.88f, 0.5f, 0.6f),
        };
        static readonly Color[] LegColors =
        {
            new(0.14f, 0.18f, 0.32f), new(0.1f, 0.1f, 0.11f), new(0.38f, 0.38f, 0.4f), new(0.3f, 0.22f, 0.15f),
        };

        // ===================== Проход 1: реквизит до запекания NavMesh =====================

        public static void CreateProps(LifeContext ctx)
        {
            var props = ctx.Group(PropsGroup);
            var bench = BenchPrefab();

            // Лавочки у каждого второго двора — со стороны улицы, спинкой к забору.
            foreach (var y in ctx.yards)
            {
                if (y.index % 2 != 0) continue;
                var go = PlacePrefab(ctx, bench, props, y.Point(-3f, -1f), y.yaw, $"Лавочка у двора {y.index + 1}");
                Bench(go);
            }
            // В центре и у пруда.
            Bench(PlacePrefab(ctx, bench, props, new Vector2(70f, 8.6f), 0f, "Лавочка у доски объявлений"));
            Bench(PlacePrefab(ctx, bench, props, new Vector2(138f, 8.6f), 0f, "Лавочка у клуба"));
            Bench(PlacePrefab(ctx, bench, props, new Vector2(128f, -170f), 0f, "Лавочка у пруда"));

            Playground(ctx, props, new Vector2(152f, 24f));
            PastureSign(ctx, props, new Vector2(-20f, -166f));
            FishingSpots(ctx, props);
            Gardens(ctx);
            BridgeRamps(ctx, props);
        }

        static GameObject PlacePrefab(LifeContext ctx, GameObject prefab, Transform parent, Vector2 local, float yaw, string name)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            go.name = name;
            go.transform.SetPositionAndRotation(ctx.World(local, -0.03f), Quaternion.Euler(0f, yaw, 0f));
            PrefabUtility.RecordPrefabInstancePropertyModifications(go);
            PrefabUtility.RecordPrefabInstancePropertyModifications(go.transform);
            return go;
        }

        static void SetLayer(GameObject go, int layer)
        {
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
        }

        /// <summary>Лавочка смотрит в −Z: слоты — перед сиденьем.</summary>
        static void Bench(GameObject go)
        {
            SetLayer(go, PropsLayer);
            Smart(go, SmartKind.Bench, "Лавочка", -1, new Vector3(-0.4f, 0f, -0.65f), new Vector3(0.4f, 0f, -0.65f));
        }

        static GameObject BenchPrefab()
        {
            var mb = new MeshBuilder();
            mb.Box(0, new Vector3(0f, 0.45f, 0f), new Vector3(1.6f, 0.06f, 0.42f));
            mb.Box(0, new Vector3(0f, 0.8f, 0.2f), new Vector3(1.6f, 0.3f, 0.05f));
            foreach (float sx in new[] { -0.7f, 0.7f })
            {
                mb.Box(1, new Vector3(sx, 0.225f, 0f), new Vector3(0.07f, 0.45f, 0.38f));
                mb.Box(1, new Vector3(sx, 0.62f, 0.2f), new Vector3(0.07f, 0.5f, 0.06f));
            }
            var go = B.Assemble("Bench", new[] { M.FenceWood, M.DarkPlanks }, mb, null, 0.1f, 0.02f);
            B.AddBox(go, new Vector3(0f, 0.45f, 0.05f), new Vector3(1.6f, 0.9f, 0.5f));
            go.AddComponent<SelectableObject>().displayName = "Лавочка";
            return M.SavePrefab(go, "Bench");
        }

        /// <summary>Детская площадка: песочница, качели, горка. Слоты — между снарядами.</summary>
        static void Playground(LifeContext ctx, Transform parent, Vector2 local)
        {
            var mb = new MeshBuilder();
            const int Red = 0, Blue = 1, SandS = 2, MetalS = 3, Wood = 4;
            // Песочница 3×3 м.
            mb.Box(Wood, new Vector3(-3f, 0.15f, 0.5f), new Vector3(3f, 0.3f, 0.12f));
            mb.Box(Wood, new Vector3(-3f, 0.15f, 3.5f), new Vector3(3f, 0.3f, 0.12f));
            mb.Box(Wood, new Vector3(-4.5f, 0.15f, 2f), new Vector3(0.12f, 0.3f, 3f));
            mb.Box(Wood, new Vector3(-1.5f, 0.15f, 2f), new Vector3(0.12f, 0.3f, 3f));
            mb.Box(SandS, new Vector3(-3f, 0.12f, 2f), new Vector3(2.9f, 0.2f, 2.9f));
            // Качели: две П-стойки, перекладина, верёвки, сиденье.
            foreach (float x in new[] { 1f, 4f })
            {
                mb.Box(MetalS, new Vector3(x, 1.1f, 1.3f), new Vector3(0.08f, 2.2f, 0.08f));
                mb.Box(MetalS, new Vector3(x, 1.1f, 2.7f), new Vector3(0.08f, 2.2f, 0.08f));
                mb.Box(MetalS, new Vector3(x, 2.2f, 2f), new Vector3(0.08f, 0.08f, 1.5f));
            }
            mb.Box(MetalS, new Vector3(2.5f, 2.2f, 2f), new Vector3(3.1f, 0.08f, 0.08f));
            mb.Box(MetalS, new Vector3(2.2f, 1.35f, 2f), new Vector3(0.02f, 1.7f, 0.02f));
            mb.Box(MetalS, new Vector3(2.8f, 1.35f, 2f), new Vector3(0.02f, 1.7f, 0.02f));
            mb.Box(Red, new Vector3(2.5f, 0.5f, 2f), new Vector3(0.7f, 0.05f, 0.3f));
            // Горка: лесенка, площадка, скат под 27°.
            mb.Box(Blue, new Vector3(-1.6f, 0.8f, -2.25f), new Vector3(0.06f, 1.6f, 0.06f));
            mb.Box(Blue, new Vector3(-1.6f, 0.8f, -2.75f), new Vector3(0.06f, 1.6f, 0.06f));
            mb.Box(Blue, new Vector3(-1.4f, 1.5f, -2.5f), new Vector3(0.5f, 0.06f, 0.6f));
            mb.Box(Red, new Vector3(0f, 0.8f, -2.5f), new Vector3(3.3f, 0.05f, 0.6f), Quaternion.Euler(0f, 0f, -27f));

            var go = B.Assemble("Детская площадка", new[] { M.PaintedRed, M.PaintedBlue, M.Sand, M.Metal, M.FenceWood }, mb, null, 0.1f, 0.01f);
            B.AddBox(go, new Vector3(-3f, 0.15f, 2f), new Vector3(3.1f, 0.3f, 3.1f));
            B.AddBox(go, new Vector3(1f, 1.1f, 2f), new Vector3(0.15f, 2.2f, 1.6f));
            B.AddBox(go, new Vector3(4f, 1.1f, 2f), new Vector3(0.15f, 2.2f, 1.6f));
            B.AddBox(go, new Vector3(0f, 0.8f, -2.5f), new Vector3(3.4f, 1.6f, 0.8f));
            go.AddComponent<SelectableObject>().displayName = "Детская площадка";
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(ctx.World(local, -0.03f), Quaternion.identity);
            Smart(go, SmartKind.Playground, "Детская площадка", -1,
                new Vector3(-3f, 0f, -0.4f), new Vector3(-3f, 0f, 4.4f), new Vector3(2.5f, 0f, 2f),
                new Vector3(2.3f, 0f, -2.5f), new Vector3(-2.3f, 0f, -2.5f), new Vector3(0f, 0f, 0.3f));
        }

        /// <summary>Столбик «Пастбище» у северного края луга; слоты пастухов — на самом лугу.</summary>
        static void PastureSign(LifeContext ctx, Transform parent, Vector2 local)
        {
            var mb = new MeshBuilder();
            mb.Box(0, new Vector3(0f, 0.9f, 0f), new Vector3(0.1f, 1.8f, 0.1f));
            var go = B.Assemble("Пастбище", new[] { M.FenceWood }, mb, null, 0.1f, 0.01f);
            B.AddSign(go.transform, "ПАСТБИЩЕ", new Vector3(0f, 1.55f, -0.08f), 1.6f, new Color(0.2f, 0.42f, 0.2f));
            B.AddBox(go, new Vector3(0f, 1.1f, 0f), new Vector3(1.6f, 2.2f, 0.25f));
            go.AddComponent<SelectableObject>().displayName = "Луг-пастбище";
            go.transform.SetParent(parent, false);
            // Табличка смотрит на север, к деревне (yaw 180: локальные (x, z) → мировые (−x, −z)).
            go.transform.SetPositionAndRotation(ctx.World(local), Quaternion.Euler(0f, 180f, 0f));
            Smart(go, SmartKind.Pasture, "Луг-пастбище", -1,
                new Vector3(60f, 0f, 34f), new Vector3(20f, 0f, 39f), new Vector3(-60f, 0f, 34f));
        }

        /// <summary>Мостки для рыбалки: у пруда и на северном берегу реки. Доска уходит к воде (+Z), слот — на берегу.</summary>
        static void FishingSpots(LifeContext ctx, Transform parent)
        {
            var mb = new MeshBuilder();
            mb.Box(0, new Vector3(0f, 0.1f, 1f), new Vector3(0.9f, 0.08f, 2.2f));
            mb.Box(0, new Vector3(-0.4f, -0.2f, 1.9f), new Vector3(0.08f, 0.7f, 0.08f));
            mb.Box(0, new Vector3(0.4f, -0.2f, 1.9f), new Vector3(0.08f, 0.7f, 0.08f));
            int n = 0;
            void Spot(Vector2 shore, Vector2 toWater)
            {
                float yaw = Mathf.Atan2(toWater.x, toWater.y) * Mathf.Rad2Deg;
                var go = B.Assemble($"Мостки {++n}", new[] { M.FenceWood }, mb, null, 0.1f, 0.02f);
                B.AddBox(go, new Vector3(0f, 0.1f, 1f), new Vector3(0.9f, 0.1f, 2.2f));
                go.AddComponent<SelectableObject>().displayName = "Мостки (рыбалка)";
                go.transform.SetParent(parent, false);
                go.transform.SetPositionAndRotation(ctx.World(shore, -0.02f), Quaternion.Euler(0f, yaw, 0f));
                SetLayer(go, PropsLayer);
                Smart(go, SmartKind.Fishing, "Рыбалка", -1, new Vector3(0f, 0f, -0.6f));
            }
            // Пруд: вода до r ≈ 17,7 м, мостки на r = 19,5 м — точка c + r·(cos φ, sin φ), доска к центру.
            foreach (float deg in new[] { 100f, 210f, 330f })
            {
                var dir = new Vector2(Mathf.Cos(deg * Mathf.Deg2Rad), Mathf.Sin(deg * Mathf.Deg2Rad));
                Spot(L.Pond + dir * 19.5f, -dir);
            }
            // Река: северный берег, 16,5 м от оси русла (вода до ≈ 14,5 м).
            foreach (float x in new[] { -60f, 70f, 180f })
                Spot(new Vector2(x, L.RiverZ(x) + 16.5f), Vector2.down);
        }

        /// <summary>Огород двора — тонкий коллайдер 12 × 8 м, чтобы ЛКМ находила его умный объект.</summary>
        static void Gardens(LifeContext ctx)
        {
            foreach (var y in ctx.yards)
            {
                var yard = YardTransform(ctx, y);
                if (yard == null) continue;
                var go = new GameObject("Огород");
                go.transform.SetParent(yard, false);
                go.transform.SetPositionAndRotation(ctx.World(y.Point(-1f, 30f)), y.Rotation);
                var box = go.AddComponent<BoxCollider>();
                box.center = new Vector3(0f, 0.04f, 0f);
                box.size = new Vector3(12f, 0.1f, 8f);
                go.AddComponent<SelectableObject>().displayName = $"Огород двора {y.index + 1}";
                Smart(go, SmartKind.Garden, "Огород", y.index,
                    new Vector3(-3.5f, 0f, -1f), new Vector3(0.5f, 0f, 1f), new Vector3(3.5f, 0f, -1.5f));
            }
        }

        /// <summary>
        /// Пандусы на концах настила моста: настил (верх 20,5 м) выше берега на ~1 м, а агент шагает максимум на 0,4 м.
        /// Длина пандуса L = перепад / tg 10°, наклон θ = atan(перепад / L) — по пандусу проходят и NavMesh, и игрок.
        /// </summary>
        static void BridgeRamps(LifeContext ctx, Transform parent)
        {
            float riverZ = L.RiverZ(0f);
            const float halfLength = 26f, width = 6f, thickness = 0.3f;
            float deckTop = L.BaseHeight + 0.35f + 0.15f;
            float tan = Mathf.Tan(10f * Mathf.Deg2Rad);
            foreach (int side in new[] { 1, -1 })
            {
                float zEnd = riverZ + side * halfLength;
                float length = 6f;
                float drop = 0f;
                for (int it = 0; it < 3; it++)
                {
                    drop = deckTop - ctx.Height(new Vector2(0f, zEnd + side * length));
                    length = Mathf.Clamp(drop / tan, 2f, 14f);
                }
                if (drop < 0.25f) continue;
                float theta = Mathf.Atan2(drop, length) * Mathf.Rad2Deg;
                // Спуск по +Z (северный конец) — поворот на +θ вокруг X, по −Z — на −θ.
                var rot = Quaternion.Euler(side * theta, 0f, 0f);
                var topMid = L.ToWorld(new Vector2(0f, zEnd + side * length * 0.5f), deckTop - drop * 0.5f);
                Vector3 center = topMid - rot * Vector3.up * (thickness * 0.5f);
                float slopeLength = Mathf.Sqrt(length * length + drop * drop) + 0.6f;   // +0,6 м заходит под настил и в грунт

                var mb = new MeshBuilder();
                mb.Box(0, Vector3.zero, new Vector3(width, thickness, slopeLength));
                var go = B.Assemble(side > 0 ? "Пандус моста (север)" : "Пандус моста (юг)", new[] { M.FenceWood }, mb, null, 0.1f, 0.006f);
                B.AddBox(go, Vector3.zero, new Vector3(width, thickness, slopeLength));
                go.transform.SetParent(parent, false);
                go.transform.SetPositionAndRotation(center, rot);
            }
        }

        // ===================== Проход 2: умные объекты, жители, часы, интерфейс =====================

        public static void Build(LifeContext ctx)
        {
            var doors = new Vector3[ctx.yards.Count];
            SetupYards(ctx, doors);
            SetupPublic(ctx);

            var all = ctx.life.GetComponentsInChildren<SmartObject>(true);
            var statics = ctx.statics.GetComponentsInChildren<SmartObject>(true);
            var objects = new List<SmartObject>(all);
            objects.AddRange(statics);
            int fixedSlots = SnapSlots(objects, out int badSlots);

            BuildClock(ctx);
            int people = BuildPopulation(ctx, doors, objects);
            BuildUi(ctx);

            var counts = new SortedDictionary<SmartKind, int>();
            foreach (var o in objects) counts[o.kind] = counts.TryGetValue(o.kind, out int c) ? c + 1 : 1;
            var text = new System.Text.StringBuilder();
            foreach (var kv in counts) text.Append(kv.Key).Append(' ').Append(kv.Value).Append(", ");
            Debug.Log($"[Village] Жители: {people}, умных объектов {objects.Count} ({text}), слотов поправлено {fixedSlots}" +
                      (badSlots > 0 ? $", БЕЗ NavMesh рядом: {badSlots}" : ""));
        }

        static Transform Find(LifeContext ctx, string path)
        {
            var t = ctx.statics.transform.Find(path);
            if (t == null) Debug.LogWarning($"[Village] Не найден объект «{path}» в статике деревни");
            return t;
        }

        static Transform YardTransform(LifeContext ctx, L.Yard y) =>
            Find(ctx, $"Дворы/Двор {y.index + 1}" + (y.isPlayer ? " (двор игрока)" : ""));

        static Transform Child(Transform parent, string prefix)
        {
            foreach (Transform t in parent) if (t.name.StartsWith(prefix)) return t;
            return null;
        }

        static SmartObject Smart(GameObject go, SmartKind kind, string title, int owner, params Vector3[] slots)
        {
            var so = go.GetComponent<SmartObject>();
            if (so == null) so = go.AddComponent<SmartObject>();
            so.kind = kind;
            so.title = title;
            so.ownerYard = owner;
            so.slots = slots;
            return so;
        }

        /// <summary>Дом, колодец, поленница, курятник, баня каждого двора. Дверь дома — справа (+X дома), у крыльца.</summary>
        static void SetupYards(LifeContext ctx, Vector3[] doors)
        {
            foreach (var y in ctx.yards)
            {
                var yard = YardTransform(ctx, y);
                doors[y.index] = ctx.World(y.Point(4f, 4f));
                if (yard == null) continue;
                string n = $" (двор {y.index + 1})";

                var house = Child(yard, "House_");
                if (house != null)
                {
                    // Крыльцо: x = w/2 + 0.85…1.95, дверь на z = d/2 − 1.4 (BuildingFactory.HousePrefab).
                    var size = house.GetComponent<BoxCollider>().size;
                    float sx = size.x * 0.5f + 2.6f, dz = size.z * 0.5f - 1.4f;
                    Smart(house.gameObject, SmartKind.House, "Дом" + n, y.index,
                        new Vector3(sx, 0f, dz), new Vector3(sx, 0f, dz + 0.8f), new Vector3(sx, 0f, dz - 0.8f),
                        new Vector3(sx + 0.7f, 0f, dz + 0.4f), new Vector3(sx + 0.7f, 0f, dz - 0.4f));
                    Vector3 door = house.TransformPoint(new Vector3(sx, 0f, dz));
                    doors[y.index] = NavMesh.SamplePosition(door, out var hit, 3f, NavMesh.AllAreas) ? hit.position : door;
                }
                var well = Child(yard, "Well");
                if (well != null) Smart(well.gameObject, SmartKind.Well, "Колодец" + n, y.index, new Vector3(0f, 0f, -1.05f), new Vector3(-1.05f, 0f, 0f));
                var woodpile = Child(yard, "Woodpile");
                if (woodpile != null) Smart(woodpile.gameObject, SmartKind.Woodpile, "Поленница" + n, y.index, new Vector3(-1f, 0f, -1.15f), new Vector3(1f, 0f, -1.15f));
                var coop = Child(yard, "Coop");
                if (coop != null) Smart(coop.gameObject, SmartKind.Coop, "Курятник" + n, y.index, new Vector3(0f, 0f, 1.6f), new Vector3(0.9f, 0f, 1.6f));
                var banya = Child(yard, "Banya");
                if (banya != null) Smart(banya.gameObject, SmartKind.Banya, "Баня" + n, y.index, new Vector3(0f, 0f, -2.6f), new Vector3(0.8f, 0f, -2.6f));
            }
        }

        /// <summary>Общественные объекты: центр, ферма, скотный и машинный двор, ток, стройка, навес Ан-2.</summary>
        static void SetupPublic(LifeContext ctx)
        {
            void Put(string path, SmartKind kind, string title, params Vector3[] slots)
            {
                var t = Find(ctx, path);
                if (t != null) Smart(t.gameObject, kind, title, -1, slots);
            }
            static Vector3[] Row(float z, float x0, float step, int count, float zStep = 0f)
            {
                var r = new Vector3[count];
                for (int i = 0; i < count; i++) r[i] = new Vector3(x0 + step * i, 0f, z + zStep * (i % 2));
                return r;
            }

            // Центр: фасады с дверью смотрят в −Z здания (ФАП и почта повёрнуты на 180° — к улице).
            Put("Центр/Магазин", SmartKind.Shop, "Магазин", Row(-8.8f, -2.1f, 1.4f, 4));
            Put("Центр/Клуб", SmartKind.Club, "Клуб", Row(-12.8f, -2.5f, 1f, 6));
            Put("Центр/ФАП", SmartKind.Fap, "ФАП", Row(-7.7f, -1.2f, 1.2f, 3));
            Put("Центр/Почта", SmartKind.Post, "Почта", Row(-6.7f, -1.2f, 1.2f, 3));
            Put("Центр/Доска объявлений", SmartKind.NoticeBoard, "Доска объявлений", new Vector3(-0.5f, 0f, -0.9f), new Vector3(0.5f, 0f, -0.9f));
            Put("Центр/Колонка", SmartKind.Pump, "Колонка", new Vector3(0f, 0f, -0.8f), new Vector3(0.8f, 0f, 0f));
            Put("Центр/Остановка", SmartKind.BusStop, "Остановка",
                new Vector3(-1f, 0f, 0.1f), new Vector3(0f, 0f, 0.1f), new Vector3(1f, 0f, 0.1f),
                new Vector3(-1f, 0f, -1f), new Vector3(0f, 0f, -1f), new Vector3(1f, 0f, -1f), new Vector3(0f, 0f, -1.8f));

            // Ферма: у здания на yaw 90 ось длины (локальная Z) идёт на восток, ворота — в торцах ±длина/2.
            Put("Молочная ферма/Доильный блок", SmartKind.MilkingBlock, "Доильный блок", Row(7.9f, -2.4f, 1.6f, 4));
            Put("Молочная ферма/Коровник", SmartKind.Cowshed, "Коровник", new Vector3(-2f, 0f, 36.9f), new Vector3(2f, 0f, 36.9f), new Vector3(0f, 0f, -36.9f));
            Put("Молочная ферма/Телятник", SmartKind.CalfShed, "Телятник", new Vector3(-1.5f, 0f, 15.9f), new Vector3(1.5f, 0f, 15.9f), new Vector3(0f, 0f, -15.9f));
            Put("Молочная ферма/Сенник", SmartKind.HayBarn, "Сенной навес", new Vector3(8.6f, 0f, -4.6f), new Vector3(8.6f, 0f, -1f), new Vector3(8.6f, 0f, -8.2f));
            Put("Молочная ферма/Навозохранилище", SmartKind.Manure, "Навозохранилище", new Vector3(-4f, 0f, 10.9f), new Vector3(0f, 0f, 10.9f), new Vector3(4f, 0f, 10.9f));

            Put("Скотный двор/Свинарник", SmartKind.Pigsty, "Свинарник", new Vector3(-1.5f, 0f, 12.9f), new Vector3(1.5f, 0f, 12.9f));
            Put("Скотный двор/Овчарня", SmartKind.Sheepfold, "Овчарня", new Vector3(-1.5f, 0f, 10.9f), new Vector3(1.5f, 0f, 10.9f));
            Put("Скотный двор/Конюшня", SmartKind.Stable, "Конюшня", new Vector3(-1.5f, 0f, 10.9f), new Vector3(1.5f, 0f, 10.9f));
            Put("Скотный двор/Птичник", SmartKind.PoultryHouse, "Птичник", new Vector3(-1.5f, 0f, 15.9f), new Vector3(1.5f, 0f, 15.9f));

            Put("Машинный двор/Мастерская", SmartKind.Workshop, "Мастерская", Row(-9.9f, -2.4f, 1.6f, 4));
            Put("Машинный двор/Заправка", SmartKind.FuelStation, "Заправка", new Vector3(-4.6f, 0f, 0f), new Vector3(-4.6f, 0f, 1.5f));
            Put("Ток и элеватор/Крытый ток", SmartKind.GrainFloor, "Крытый ток", new Vector3(0f, 0f, 0f), new Vector3(3f, 0f, 8f), new Vector3(-3f, 0f, -8f));
            Put("Ток и элеватор/Весовая", SmartKind.WeighHouse, "Весовая", new Vector3(-1f, 0f, -3.9f), new Vector3(1f, 0f, -3.9f));
            // Стройка: вагончик прорабов в (−302, −28), yaw 0. Слоты — у западного и северного края котлована
            // (−300…−282, −62…−42): (−301.5, −48), (−301.5, −56), (−292, −40). Не в котловане под ковшом
            // экскаватора (−286, −57), не на полосах бульдозера (x −282…−264, z −41,5…−27,5) и не на пути самосвала (x ≈ −273).
            Put("Стройка/Вагончик прорабов", SmartKind.Construction, "Стройка", new Vector3(0.5f, 0f, -20f), new Vector3(0.5f, 0f, -28f), new Vector3(10f, 0f, -12f));
            // Навес Ан-2 (22 × 20 м): слоты у северного края, перед самолётом.
            Put("Взлётка/Навес для Ан-2", SmartKind.Hangar, "Навес Ан-2", new Vector3(-6f, 0f, 11.5f), new Vector3(6f, 0f, 11.5f));
        }

        /// <summary>
        /// Слот ставим на ближайшую точку NavMesh (SamplePosition в радиусе 2,5 м) и проверяем капсулой жителя,
        /// что он не внутри коллайдера. Возвращает число сдвинутых слотов; bad — слоты без NavMesh рядом.
        /// </summary>
        static int SnapSlots(List<SmartObject> objects, out int bad)
        {
            Physics.SyncTransforms();
            int moved = 0;
            bad = 0;
            var overlap = new Collider[8];
            foreach (var o in objects)
            {
                if (o.slots == null) continue;
                for (int i = 0; i < o.slots.Length; i++)
                {
                    Vector3 world = o.transform.TransformPoint(o.slots[i]);
                    if (!NavMesh.SamplePosition(world, out var hit, 2.5f, NavMesh.AllAreas))
                    {
                        bad++;
                        Debug.LogWarning($"[Village] Слот {i} объекта «{o.title}» ({o.name}) без NavMesh рядом: {world}", o);
                        continue;
                    }
                    Vector3 p = hit.position;
                    int count = Physics.OverlapCapsuleNonAlloc(p + Vector3.up * 0.4f, p + Vector3.up * 1.5f, 0.22f, overlap, ~0, QueryTriggerInteraction.Ignore);
                    for (int k = 0; k < count; k++)
                    {
                        if (overlap[k] is TerrainCollider) continue;
                        Debug.LogWarning($"[Village] Слот {i} объекта «{o.title}» задевает коллайдер «{overlap[k].name}»", o);
                        break;
                    }
                    if ((p - world).sqrMagnitude > 0.0025f)
                    {
                        o.slots[i] = o.transform.InverseTransformPoint(p);
                        moved++;
                    }
                }
                EditorUtility.SetDirty(o);
            }
            return moved;
        }

        // ---------- Время и ночные огни ----------

        static void BuildClock(LifeContext ctx)
        {
            var go = new GameObject("Время");
            go.transform.SetParent(ctx.life.transform, false);
            var clock = go.AddComponent<GameClock>();
            var sun = GameObject.Find("Солнце");
            clock.sun = sun != null ? sun.GetComponent<Light>() : RenderSettings.sun;

            // Окна: у стекла включаем эмиссию (чёрная днём); ночью GameClock задаёт тёплое свечение и в OnDestroy
            // возвращает исходный цвет — ассет материала после Play Mode не меняется.
            var glass = M.Glass;
            glass.EnableKeyword("_EMISSION");
            glass.SetColor("_EmissionColor", Color.black);
            glass.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;
            EditorUtility.SetDirty(glass);
            clock.windowMaterials = new[] { glass };

            // Не больше 16 точечных огней без теней: каждый второй фонарь (≤ 12) + витрины центра.
            var lightsRoot = new GameObject("Ночные огни").transform;
            lightsRoot.SetParent(go.transform, false);
            var lights = new List<Light>();
            var lamps = Find(ctx, "Фонари");
            if (lamps != null)
            {
                for (int i = 0; i < lamps.childCount && lights.Count < 12; i += 2)
                {
                    var lamp = lamps.GetChild(i);
                    lights.Add(PointLight(lightsRoot, $"Фонарь {lights.Count + 1}", lamp.TransformPoint(new Vector3(0f, 6.1f, -1.2f)), 16f, 3f));
                }
            }
            foreach (var name in new[] { "Магазин", "Клуб", "ФАП", "Почта" })
            {
                var b = Find(ctx, "Центр/" + name);
                if (b == null) continue;
                float depth = b.GetComponent<BoxCollider>().size.z;
                lights.Add(PointLight(lightsRoot, "Окна: " + name, b.TransformPoint(new Vector3(0f, 2.4f, -(depth * 0.5f + 1.2f))), 9f, 1.6f));
            }
            clock.nightLights = lights.ToArray();
        }

        static Light PointLight(Transform parent, string name, Vector3 position, float range, float intensity)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = position;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.range = range;
            l.intensity = intensity;
            l.color = new Color(1f, 0.78f, 0.5f);
            l.shadows = LightShadows.None;
            l.enabled = false;
            return l;
        }

        // ---------- Жители ----------

        sealed class Person
        {
            public string name;
            public Role role;
            public bool female, family;
            public int yard;
        }

        static readonly string[] MaleNames = { "Иван", "Пётр", "Николай", "Михаил", "Сергей", "Алексей", "Владимир", "Василий", "Фёдор", "Григорий", "Степан", "Андрей", "Виктор", "Юрий", "Анатолий", "Геннадий", "Борис", "Дмитрий", "Константин", "Павел" };
        static readonly string[] FemaleNames = { "Анна", "Мария", "Валентина", "Татьяна", "Нина", "Галина", "Людмила", "Ольга", "Светлана", "Наталья", "Елена", "Зинаида", "Любовь", "Надежда", "Вера", "Тамара", "Раиса", "Клавдия", "Антонина", "Евгения" };
        static readonly string[] Surnames = { "Кузнецов", "Иванов", "Смирнов", "Петров", "Соколов", "Морозов", "Волков", "Лебедев", "Новиков", "Козлов", "Зайцев", "Павлов", "Семёнов", "Голубев", "Виноградов", "Богданов", "Воробьёв", "Фёдоров", "Комаров", "Орлов" };
        static readonly string[] Grannies = { "Баба Нюра", "Баба Шура", "Баба Клава", "Баба Дуся", "Баба Маня", "Баба Тоня" };
        static readonly string[] Grandpas = { "Дед Матвей", "Дед Егор", "Дед Кузьма", "Дед Прохор", "Дед Тимофей", "Дед Афанасий" };
        static readonly string[] Boys = { "Петька", "Васька", "Колька", "Митька" };
        static readonly string[] Girls = { "Машка", "Танька", "Светка", "Олька" };

        /// <summary>
        /// Роли по PRD (60 человек): доярки 4, скотники 3, механизаторы 4, птичницы 2, строители 3, продавщица,
        /// почтальон, фельдшер, весовщик-машинист, пилот, пенсионеры 12, взрослые 20, дети 7. Семья игрока
        /// (двор игрока) — двое взрослых и ребёнок, они входят в эти числа.
        /// </summary>
        static List<Person> Roster(LifeContext ctx, Random rnd)
        {
            var roles = new List<Role>();
            void Add(Role r, int count) { for (int i = 0; i < count; i++) roles.Add(r); }
            Add(Role.Milkmaid, 4); Add(Role.Herder, 3); Add(Role.Mechanic, 4); Add(Role.PoultryKeeper, 2); Add(Role.Builder, 3);
            Add(Role.Shopkeeper, 1); Add(Role.Postman, 1); Add(Role.Medic, 1); Add(Role.TrainDriver, 1); Add(Role.Pilot, 1);
            Add(Role.Pensioner, 12); Add(Role.Adult, 18);

            int playerYard = ctx.yards.Find(y => y.isPlayer).index;
            var people = new List<Person>
            {
                new() { name = "Иван Кузнецов", role = Role.Adult, female = false, family = true, yard = playerYard },
                new() { name = "Мария Кузнецова", role = Role.Adult, female = true, family = true, yard = playerYard },
                new() { name = "Петька Кузнецов", role = Role.Child, female = false, family = true, yard = playerYard },
            };

            // Дворы без двора игрока, перемешанные: сначала по одному взрослому в каждый, потом вторые жильцы.
            var yards = new List<int>();
            foreach (var y in ctx.yards) if (!y.isPlayer) yards.Add(y.index);
            for (int i = yards.Count - 1; i > 0; i--)
            {
                int j = rnd.Next(i + 1);
                (yards[i], yards[j]) = (yards[j], yards[i]);
            }
            int granny = 0, grandpa = 0;
            var used = new HashSet<string>();
            foreach (var p in people) used.Add(p.name);
            for (int i = 0; i < roles.Count; i++)
            {
                var role = roles[i];
                bool female = role switch
                {
                    Role.Milkmaid or Role.PoultryKeeper or Role.Shopkeeper or Role.Medic or Role.Postman => true,
                    Role.Herder or Role.Mechanic or Role.Builder or Role.TrainDriver or Role.Pilot => false,
                    _ => i % 2 == 0,
                };
                int yard = yards[i % yards.Count];
                string name;
                if (role == Role.Pensioner && rnd.NextDouble() < 0.7)
                    name = female ? Grannies[granny++ % Grannies.Length] : Grandpas[grandpa++ % Grandpas.Length];
                else
                {
                    // Фамилия — по двору (семья), имя — случайное, без повторов полного имени.
                    string surname = Surnames[yard % Surnames.Length] + (female ? "а" : "");
                    do name = (female ? FemaleNames[rnd.Next(FemaleNames.Length)] : MaleNames[rnd.Next(MaleNames.Length)]) + " " + surname;
                    while (!used.Add(name));
                }
                people.Add(new Person { name = name, role = role, female = female, yard = yard });
            }
            // Шесть детей — в дворы, где живут двое взрослых (вторые жильцы достались первым дворам списка).
            for (int i = 0; i < 6; i++)
            {
                bool girl = i % 2 == 1;
                int yard = yards[i];
                people.Add(new Person
                {
                    name = (girl ? Girls[i / 2 % Girls.Length] : Boys[i / 2 % Boys.Length]) + " " + Surnames[yard % Surnames.Length] + (girl ? "а" : ""),
                    role = Role.Child, female = girl, yard = yard,
                });
            }
            return people;
        }

        static int BuildPopulation(LifeContext ctx, Vector3[] doors, List<SmartObject> objects)
        {
            var group = ctx.Group("Жители");
            var population = group.gameObject.AddComponent<Population>();
            population.homeDoors = doors;
            population.viewCamera = ctx.camera;

            var tops = new Material[TopColors.Length];
            for (int i = 0; i < tops.Length; i++) tops[i] = M.Plain($"Villager_Top_{i}", TopColors[i], 0.3f);
            var legs = new Material[LegColors.Length];
            for (int i = 0; i < legs.Length; i++) legs[i] = M.Plain($"Villager_Legs_{i}", LegColors[i], 0.25f);

            var byKind = new Dictionary<SmartKind, List<SmartObject>>();
            var byYard = new Dictionary<(int, SmartKind), SmartObject>();
            foreach (var o in objects)
            {
                if (!byKind.TryGetValue(o.kind, out var list)) byKind[o.kind] = list = new List<SmartObject>();
                list.Add(o);
                if (o.ownerYard >= 0) byYard[(o.ownerYard, o.kind)] = o;
            }
            var benchByYard = new Dictionary<int, SmartObject>();
            foreach (var y in ctx.yards)
            {
                var t = ctx.life.transform.Find($"{PropsGroup}/Лавочка у двора {y.index + 1}");
                if (t != null) benchByYard[y.index] = t.GetComponent<SmartObject>();
            }
            var uses = new Dictionary<SmartObject, int>();

            var rnd = new Random(1961);
            var people = Roster(ctx, rnd);
            var family = new List<Villager>();
            int k = 0;
            foreach (var p in people)
            {
                bool player = k == 0 && ctx.playerVillager != null;
                GameObject go;
                if (player)
                {
                    go = ctx.playerVillager;
                    go.transform.SetParent(group, true);
                }
                else go = (GameObject)PrefabUtility.InstantiatePrefab(ctx.villagerPrefab, group);
                go.name = $"Житель {k + 1}: {p.name}";

                var v = go.GetComponent<Villager>();
                v.displayName = p.name;
                v.role = p.role;
                v.homeYard = p.yard;
                v.family = p.family;
                v.walkSpeed = p.role switch
                {
                    Role.Pensioner => 1.15f + 0.15f * (float)rnd.NextDouble(),
                    Role.Child => 1.3f + 0.2f * (float)rnd.NextDouble(),
                    _ => 1.45f + 0.25f * (float)rnd.NextDouble(),
                };
                if (p.role == Role.Child) go.transform.localScale = Vector3.one * 0.68f;

                // Одежда: 8 вариантов «верха» и 4 «низа» — разные материалы (MaterialPropertyBlock ломает GRD).
                int outfit = p.role switch
                {
                    Role.Milkmaid or Role.Medic or Role.PoultryKeeper => 5,
                    Role.Mechanic or Role.TrainDriver => 1,
                    Role.Builder => 3,
                    _ => rnd.Next(TopColors.Length),
                };
                v.outfitColor = TopColors[outfit];
                var smr = go.GetComponentInChildren<SkinnedMeshRenderer>();
                if (smr != null)
                {
                    // Сабмеши меша Villager_Body (NatureFactory): 0 — корпус, голова и руки, последний — ноги.
                    var mats = smr.sharedMaterials;
                    for (int m = 0; m < mats.Length; m++) mats[m] = m == mats.Length - 1 ? legs[(outfit + k) % legs.Length] : tops[outfit];
                    smr.sharedMaterials = mats;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(smr);
                }
                var agent = go.GetComponent<NavMeshAgent>();
                agent.avoidancePriority = 40 + rnd.Next(20);
                agent.speed = v.walkSpeed;
                PrefabUtility.RecordPrefabInstancePropertyModifications(agent);

                var selectable = go.GetComponent<SelectableObject>();
                if (selectable != null)
                {
                    selectable.displayName = $"{p.name} ({ActionCatalog.RoleName(p.role).ToLower()})";
                    PrefabUtility.RecordPrefabInstancePropertyModifications(selectable);
                }

                if (!player) PlaceAtStart(go, p, k, byKind, byYard, benchByYard, uses, doors, rnd);
                PrefabUtility.RecordPrefabInstancePropertyModifications(go);
                PrefabUtility.RecordPrefabInstancePropertyModifications(v);
                PrefabUtility.RecordPrefabInstancePropertyModifications(go.transform);
                if (p.family) family.Add(v);
                k++;
            }
            population.family = family.ToArray();
            EditorUtility.SetDirty(population);
            return k;
        }

        /// <summary>Стартовая расстановка на 9:30 по расписанию: работающие — у мест работы, остальные — дома.</summary>
        static void PlaceAtStart(GameObject go, Person p, int k,
            Dictionary<SmartKind, List<SmartObject>> byKind, Dictionary<(int, SmartKind), SmartObject> byYard,
            Dictionary<int, SmartObject> benchByYard, Dictionary<SmartObject, int> uses, Vector3[] doors, Random rnd)
        {
            SmartObject Public(SmartKind kind) => byKind.TryGetValue(kind, out var list) && list.Count > 0 ? list[k % list.Count] : null;
            SmartObject Own(SmartKind kind) => byYard.TryGetValue((p.yard, kind), out var o) ? o : null;

            SmartObject at = p.family ? Own(p.role == Role.Child ? SmartKind.House : SmartKind.Garden) : p.role switch
            {
                Role.Milkmaid => Public(k % 2 == 0 ? SmartKind.CalfShed : SmartKind.Cowshed),
                Role.Herder => Public(SmartKind.Pasture),
                Role.Mechanic => Public(SmartKind.Workshop),
                Role.PoultryKeeper => Public(SmartKind.PoultryHouse),
                Role.Builder => Public(SmartKind.Construction),
                Role.Shopkeeper => Public(SmartKind.Shop),
                Role.Postman => Public(SmartKind.Post),
                Role.Medic => Public(SmartKind.Fap),
                Role.TrainDriver => Public(SmartKind.WeighHouse),
                Role.Pilot => Public(SmartKind.Hangar),
                Role.Child => k % 3 != 0 ? Public(SmartKind.Playground) : Own(SmartKind.Garden),
                Role.Pensioner => k % 2 == 0 && benchByYard.TryGetValue(p.yard, out var bench) ? bench : Own(SmartKind.Garden),
                _ => (k % 3) switch { 0 => Own(SmartKind.Garden), 1 => Own(SmartKind.Woodpile), _ => Own(SmartKind.House) },
            };

            Vector3 pos;
            Vector3 look;
            if (at != null)
            {
                uses.TryGetValue(at, out int used);
                uses[at] = used + 1;
                pos = at.SlotPosition(used % at.SlotCount);
                if (used >= at.SlotCount)
                    pos += new Vector3((float)rnd.NextDouble() - 0.5f, 0f, (float)rnd.NextDouble() - 0.5f) * 2.4f;
                look = at.LookPoint;
            }
            else
            {
                pos = doors[Mathf.Clamp(p.yard, 0, doors.Length - 1)] + new Vector3((float)rnd.NextDouble() - 0.5f, 0f, (float)rnd.NextDouble() - 0.5f) * 2f;
                look = pos + Vector3.forward;
            }
            if (NavMesh.SamplePosition(pos, out var hit, 4f, NavMesh.AllAreas)) pos = hit.position;
            Vector3 dir = look - pos;
            dir.y = 0f;
            go.transform.SetPositionAndRotation(pos, dir.sqrMagnitude > 0.01f ? Quaternion.LookRotation(dir) : Quaternion.identity);
        }

        // ---------- Интерфейс ----------

        static void BuildUi(LifeContext ctx)
        {
            if (ctx.controls.GetComponent<LifeHud>() == null) ctx.controls.AddComponent<LifeHud>();

            var ring = new GameObject("Кольцо выбора");
            ring.transform.SetParent(ctx.life.transform, false);
            ring.AddComponent<MeshFilter>().sharedMesh = M.SaveMesh(SelectionRing.BuildMesh(0.42f, 0.55f, 48), "SelectionRing");
            var mr = ring.AddComponent<MeshRenderer>();
            mr.sharedMaterial = RingMaterial();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            ring.AddComponent<SelectionRing>();
        }

        static Material RingMaterial()
        {
            string path = M.MaterialsFolder + "/Selection_Ring.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.SetColor("_BaseColor", new Color(1f, 0.93f, 0.55f));
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }
    }
}
