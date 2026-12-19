using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using Village.Life;
using L = Village.EditorTools.World.VillageLayout;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Животные деревни (PRD «Скот и птица»): ~80 кур по дворам с курятниками и у птичника, 30 коров, 10 телят и
    /// бык, 15 свиней, 20 овец, 4 лошади, 15 гусей и уток, 8 собак у будок, 6 кошек. Runtime не знает плана деревни,
    /// поэтому все точки (загоны, двери, прогон, места дойки) передаются мировыми координатами в поля компонентов.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static partial class AnimalBuilder
    {
        static readonly string[] CowNames =
        {
            "Зорька", "Бурёнка", "Пеструшка", "Ночка", "Звёздочка", "Ромашка", "Милка", "Майка", "Красуля", "Белянка",
            "Чернушка", "Малинка", "Вишня", "Ласточка", "Зорянка", "Дуняша", "Марта", "Капля", "Луша", "Нюрка",
            "Рыжуха", "Субботка", "Весна", "Метелица", "Дочка", "Липка", "Галка", "Пурга", "Голубка", "Уголёк",
        };
        static readonly string[] CalfNames = { "Тёпа", "Бантик", "Кузя", "Малыш", "Пятнышко", "Шустрик", "Лапочка", "Ветерок", "Снежок", "Бублик" };
        static readonly string[] DogNames = { "Шарик", "Бобик", "Жучка", "Тузик", "Полкан", "Дружок", "Найда", "Барбос" };
        static readonly string[] CatNames = { "Мурка", "Барсик", "Васька", "Пушок", "Дымка", "Рыжик" };

        public static void Build(LifeContext ctx)
        {
            AnimalFactory.ResetCache();
            var root = ctx.Group("Животные");
            var world = root.GetComponent<AnimalWorld>();
            if (world == null) world = root.gameObject.AddComponent<AnimalWorld>();
            world.terrain = ctx.terrain;

            BuildChickens(ctx, root);
            BuildFarmFlocks(ctx, root);
            BuildCattle(ctx, root);
            BuildPets(ctx, root);
            BuildCounters(ctx, root);
            Debug.Log("[Village] Животные: куры, скотный двор, стадо, собаки и кошки, счётчики загонов");
        }

        // ---------- Помощники координат ----------

        static Vector2 XZ(Vector3 w) => new(w.x, w.z);
        static Vector2 WorldXZ(float x, float z) => XZ(L.ToWorld(new Vector2(x, z)));
        static Vector3 W(LifeContext ctx, float x, float z) => ctx.World(new Vector2(x, z));

        static FlockZone RectZone(float x0, float z0, float x1, float z1, float yaw = 0f) =>
            FlockZone.Rect(WorldXZ((x0 + x1) * 0.5f, (z0 + z1) * 0.5f), new Vector2(Mathf.Abs(x1 - x0), Mathf.Abs(z1 - z0)) * 0.5f, yaw);

        static string YardTitle(L.Yard y) => $"Двор {y.index + 1}" + (y.isPlayer ? " (двор игрока)" : "");

        static Transform YardObject(LifeContext ctx, L.Yard y)
        {
            var yards = ctx.statics != null ? ctx.statics.transform.Find("Дворы") : null;
            return yards != null ? yards.Find(YardTitle(y)) : null;
        }

        static Transform ChildStartingWith(Transform parent, string prefix)
        {
            foreach (Transform t in parent) if (t.name.StartsWith(prefix)) return t;
            return null;
        }

        static GameObject Child(Transform parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go;
        }

        // ---------- Куры ----------

        static void BuildChickens(LifeContext ctx, Transform root)
        {
            var go = Child(root, "Куры (стаи, Burst)");
            var sys = go.AddComponent<ChickenYards>();
            sys.species = new[] { AnimalFactory.Chicken() };
            sys.grainPrefab = AnimalFactory.GrainPrefab();
            sys.eggPrefab = AnimalFactory.EggPrefab();
            sys.roosterVariant = 3;

            var rnd = new System.Random(2024);
            var groups = new List<FlockSystem.Group>();
            int total = 0;
            foreach (var y in ctx.yards)
            {
                var yard = YardObject(ctx, y);
                if (yard == null || yard.Find("Coop") == null) continue;
                // Двор: зона кур — за домом перед огородом (x −11,2…−1, z 19,8…25,6 в координатах двора),
                // курятник у левого забора, лаз смотрит на забор; гнездо — у северной стенки курятника.
                int n = 3 + y.index % 2;
                bool rooster = y.index % 3 == 0;
                var variants = new int[n];
                var scales = new float[n];
                for (int i = 0; i < n; i++)
                {
                    variants[i] = rooster && i == 0 ? 3 : rnd.Next(3);
                    scales[i] = variants[i] == 3 ? 1.15f : 0.9f + 0.15f * (float)rnd.NextDouble();
                }
                var zone = FlockZone.Rect(XZ(L.ToWorld(y.Point(-6.1f, 22.7f))), new Vector2(5.1f, 2.9f), y.yaw);
                zone.obstacle = XZ(L.ToWorld(y.Point(-8.8f, 24f)));      // яблоня во дворе
                zone.obstacleRadius = 0.45f;
                groups.Add(new FlockSystem.Group
                {
                    name = $"Куры двора {y.index + 1}", species = 0, zone = zone, yard = y.index,
                    doorOut = ctx.World(y.Point(-11.0f, 20.2f)), doorIn = ctx.World(y.Point(-10.55f, 17.4f)),
                    spotA = ctx.World(y.Point(-8.0f, 20.5f)), variants = variants, scales = scales,
                });
                total += n;
            }

            // Птичник: остаток до ~80 голов — в сетчатом выгуле, на ночь — в птичник через проход с юга.
            int run = Mathf.Max(10, 80 - total);
            var runVariants = new int[run];
            var runScales = new float[run];
            for (int i = 0; i < run; i++)
            {
                runVariants[i] = i < 2 ? 3 : i % 3 == 0 ? 0 : rnd.Next(3);
                runScales[i] = runVariants[i] == 3 ? 1.15f : 0.9f + 0.15f * (float)rnd.NextDouble();
            }
            groups.Add(new FlockSystem.Group
            {
                name = "Куры у птичника", species = 0, zone = RectZone(-9.6f, 218.6f, 19.6f, 235.6f), yard = -1,
                doorOut = W(ctx, 5f, 219.4f), doorIn = W(ctx, 5f, 215.8f), spotA = W(ctx, 12f, 221f),
                variants = runVariants, scales = runScales,
            });
            sys.groups = groups.ToArray();
        }

        // ---------- Овцы, свиньи, лошади, гуси и утки ----------

        static void BuildFarmFlocks(LifeContext ctx, Transform root)
        {
            var go = Child(root, "Скотный двор и пруд (стаи, Burst)");
            var sys = go.AddComponent<FarmFlocks>();
            sys.species = new[] { AnimalFactory.Sheep(), AnimalFactory.Pig(), AnimalFactory.Horse(), AnimalFactory.Goose(), AnimalFactory.Duck() };
            sys.kinds = new[] { FarmFlocks.Kind.Sheep, FarmFlocks.Kind.Pigs, FarmFlocks.Kind.Horses, FarmFlocks.Kind.Geese, FarmFlocks.Kind.Ducks };
            sys.pondCenter = ctx.World(L.Pond);
            sys.pondSwimRadius = 13f;
            sys.pondShoreRadius = 23.5f;
            var rnd = new System.Random(77);

            int[] Variants(int n, int second)
            {
                var v = new int[n];
                for (int i = 0; i < n; i++) v[i] = i < n - second ? 0 : 1;
                return v;
            }
            float[] Scales(int n, float from, float to)
            {
                var s = new float[n];
                for (int i = 0; i < n; i++) s[i] = from + (to - from) * (float)rnd.NextDouble();
                return s;
            }

            // Корыто и лужа в загоне свинарника; корыто — препятствие для стаи.
            var props = Child(go.transform, "Корыто и лужа");
            AnimalFactory.Trough(props.transform, W(ctx, -52f, 124f), 0f);
            AnimalFactory.MudPuddle(props.transform, W(ctx, -68f, 129f));
            var pigZone = RectZone(-74.3f, 122.7f, -45.7f, 141.3f);
            pigZone.obstacle = WorldXZ(-52f, 124f);
            pigZone.obstacleRadius = 1.35f;

            var pond = FlockZone.Circle(XZ(L.ToWorld(L.Pond)), 29f);
            pond.waterLevel = L.WaterLevel;

            sys.groups = new[]
            {
                new FlockSystem.Group
                {
                    name = "Отара", species = 0, zone = RectZone(-74.3f, 205.7f, -45.7f, 229.3f),
                    doorOut = W(ctx, -60f, 206.6f), doorIn = W(ctx, -60f, 201f),
                    variants = Variants(20, 4), scales = Scales(20, 0.9f, 1.1f),
                },
                new FlockSystem.Group
                {
                    name = "Свиньи", species = 1, zone = pigZone,
                    doorOut = W(ctx, -62f, 139.5f), spotA = W(ctx, -52f, 125.9f), spotB = W(ctx, -68f, 129f),
                    variants = Variants(15, 5), scales = Scales(15, 0.8f, 1.15f),
                },
                new FlockSystem.Group
                {
                    name = "Лошади", species = 2, zone = RectZone(-19.3f, 140.7f, 24.3f, 181.3f),
                    doorOut = W(ctx, 2.5f, 143.5f), variants = new[] { 0, 1, 0, 1 }, scales = Scales(4, 0.95f, 1.05f),
                },
                new FlockSystem.Group
                {
                    name = "Гуси", species = 3, zone = pond, variants = new[] { 0, 0, 0, 0, 1, 1, 1 }, scales = Scales(7, 0.95f, 1.1f),
                },
                new FlockSystem.Group
                {
                    name = "Утки", species = 4, zone = pond, variants = Variants(8, 3), scales = Scales(8, 0.9f, 1.05f),
                },
            };
        }

        // ---------- Стадо: коровы, телята, бык ----------

        static void BuildCattle(LifeContext ctx, Transform root)
        {
            var go = Child(root, "Стадо (коровы, телята, бык)");
            var herd = go.AddComponent<CattleHerd>();
            var prefabs = new GameObject[4];
            for (int v = 0; v < 4; v++) prefabs[v] = AnimalFactory.CattlePrefab(v);
            var rnd = new System.Random(31);

            herd.penZone = RectZone(-249f, 121f, -171f, 161f);
            herd.penGateIn = W(ctx, -210f, 158.5f);
            herd.penGateOut = W(ctx, -210f, 165.5f);
            var spots = new List<Vector3>();
            for (int r = 0; r < 5; r++)
            for (int c = 0; c < 6; c++)
                spots.Add(W(ctx, -243f + c * 13.4f + (float)rnd.NextDouble() * 3f, 126f + r * 7f + (float)rnd.NextDouble() * 2f));
            herd.penSpots = spots.ToArray();

            // Доильная площадка: 30 мест в ряд вдоль южной стены коровника (шаг 1,5 м, мордой к стене),
            // проход вдоль ряда — z = 164,5 между рядом и оградой загона (z = 162).
            var slots = new Vector3[30];
            for (int k = 0; k < slots.Length; k++) slots[k] = W(ctx, -200f + 1.5f * k, 167.8f);
            herd.slots = slots;
            herd.slotYaw = 0f;
            herd.slotWalkway = L.ToWorld(new Vector2(0f, 164.5f)).z;

            // Прогон на луг в обход дворов: вдоль коровника на запад, вдоль западного проезда на юг, на западный луг.
            herd.meadowRoute = new[]
            {
                W(ctx, -216f, 165.5f), W(ctx, -258f, 165.5f), W(ctx, -258f, 108f), W(ctx, -240f, 96f),
                W(ctx, -240f, -112f), W(ctx, -243f, -168f),
            };
            herd.routeHalfWidth = 1.5f;
            herd.meadowZone = RectZone(-293f, -226f, -217f, -174f);
            herd.calfZone = RectZone(-212.5f, 193.5f, -187.5f, 205.5f);
            herd.bullZone = RectZone(-137f, 157f, -121f, 175f);
            AnimalFactory.BullPen(go.transform, WorldXZ(-138f, 156f), WorldXZ(-120f, 176f),
                p => ctx.terrain.SampleHeight(new Vector3(p.x, 0f, p.y)));

            Cattle Spawn(GameObject prefab, string title, Vector3 at, float scale)
            {
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab, go.transform);
                inst.name = title;
                inst.transform.SetPositionAndRotation(at, Quaternion.Euler(0f, (float)rnd.NextDouble() * 360f, 0f));
                inst.transform.localScale = Vector3.one * scale;
                return inst.GetComponent<Cattle>();
            }

            var cows = new Cattle[30];
            for (int i = 0; i < cows.Length; i++)
            {
                int v = i % 5 < 3 ? 0 : i % 5 == 3 ? 1 : 2;
                var at = ctx.World(new Vector2(-280f + (i % 6) * 10f, -220f + (i / 6) * 9f));
                var c = Spawn(prefabs[v], $"Корова {CowNames[i]}", at, 0.95f + 0.1f * (float)rnd.NextDouble());
                c.kind = CattleKind.Cow;
                c.nickname = CowNames[i];
                var smart = c.gameObject.AddComponent<SmartObject>();
                smart.kind = SmartKind.Cow;
                smart.title = $"Корова {CowNames[i]}";
                smart.slots = new[] { new Vector3(1.15f, 0f, 0.3f), new Vector3(-1.15f, 0f, 0.3f) };
                c.smart = smart;
                cows[i] = c;
            }
            var calves = new Cattle[10];
            for (int i = 0; i < calves.Length; i++)
            {
                var at = W(ctx, -210f + (i % 5) * 5f, 196f + (i / 5) * 5f);
                var c = Spawn(prefabs[i % 3], $"Телёнок {CalfNames[i]}", at, 0.55f + 0.08f * (float)rnd.NextDouble());
                c.kind = CattleKind.Calf;
                c.nickname = CalfNames[i];
                c.walkSpeed = 1.1f;
                c.runSpeed = 2.4f;
                c.turnRate = 140f;
                calves[i] = c;
            }
            var bull = Spawn(prefabs[3], "Бык Буян", W(ctx, -129f, 166f), 1.12f);
            bull.kind = CattleKind.Bull;
            bull.nickname = "Буян";
            herd.cows = cows;
            herd.calves = calves;
            herd.bull = bull;
        }

        // ---------- Собаки и кошки ----------

        static void BuildPets(LifeContext ctx, Transform root)
        {
            var go = Child(root, "Собаки и кошки");
            var dogPrefabs = new[] { AnimalFactory.DogPrefab(0), AnimalFactory.DogPrefab(1), AnimalFactory.DogPrefab(2) };
            var catPrefabs = new[] { AnimalFactory.CatPrefab(0), AnimalFactory.CatPrefab(1), AnimalFactory.CatPrefab(2) };

            int dogs = 0;
            foreach (var y in ctx.yards)
            {
                if (dogs >= DogNames.Length) break;
                var yard = YardObject(ctx, y);
                if (yard == null || yard.Find("DogHouse") == null) continue;
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(dogPrefabs[dogs % 3], go.transform);
                inst.name = $"Собака {DogNames[dogs]} (двор {y.index + 1})";
                var dog = inst.GetComponent<YardDog>();
                dog.nickname = DogNames[dogs];
                dog.yard = y.index;
                dog.anchor = ctx.World(y.Point(3.5f, 4.3f));      // у лаза будки, будка смотрит на улицу
                dog.restYaw = y.yaw + 180f;
                dog.chain = 3f;
                inst.transform.SetPositionAndRotation(dog.anchor, Quaternion.Euler(0f, dog.restYaw, 0f));
                dogs++;
            }

            int cats = 0;
            foreach (var y in ctx.yards)
            {
                if (cats >= CatNames.Length || y.index % 6 != 3) continue;
                var yard = YardObject(ctx, y);
                if (yard == null) continue;
                var spots = new List<Vector3> { ctx.World(y.Point(1f, 22.5f)) };       // солнечное место за домом
                var house = ChildStartingWith(yard, "House");
                var box = house != null ? house.GetComponent<BoxCollider>() : null;
                if (box != null)
                {
                    // Крыльцо с дверью на +X дома: кошка сидит на земле у ступеньки.
                    Vector3 porch = house.TransformPoint(new Vector3(box.size.x * 0.5f + 2.5f, 0f, box.size.z * 0.5f - 1.4f));
                    porch.y = ctx.terrain.SampleHeight(porch);
                    spots.Add(porch);
                }
                var woodpile = yard.Find("Woodpile");
                if (woodpile != null) spots.Add(woodpile.position + Vector3.up * 1.53f);     // на поленнице под навесом
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(catPrefabs[cats % 3], go.transform);
                inst.name = $"Кошка {CatNames[cats]} (двор {y.index + 1})";
                var cat = inst.GetComponent<YardCat>();
                cat.nickname = CatNames[cats];
                cat.yard = y.index;
                cat.spots = spots.ToArray();
                inst.transform.SetPositionAndRotation(spots[0], Quaternion.Euler(0f, y.yaw, 0f));
                cats++;
            }
        }

        // ---------- Счётчики загонов ----------

        static void BuildCounters(LifeContext ctx, Transform root)
        {
            var go = Child(root, "Загоны (счётчики)");
            void Counter(string title, float x0, float z0, float x1, float z1, int capacity)
            {
                var c = Child(go.transform, $"Счётчик: {title}");
                c.layer = 2;      // Ignore Raycast: триггер не мешает кликам
                var center = new Vector2((x0 + x1) * 0.5f, (z0 + z1) * 0.5f);
                c.transform.position = ctx.World(center, 1.5f);
                var box = c.AddComponent<BoxCollider>();
                box.isTrigger = true;
                box.size = new Vector3(Mathf.Abs(x1 - x0), 4f, Mathf.Abs(z1 - z0));
                var counter = c.AddComponent<PenCounter>();
                counter.title = title;
                counter.capacity = capacity;
            }
            Counter("Выгульный загон", -250f, 120f, -170f, 162f, 30);
            Counter("Доильная площадка", -202f, 163f, -155f, 170.5f, 30);
            Counter("Пастбище (западный луг)", -300f, -235f, -200f, -165f, 30);
            Counter("Площадка телятника", -214f, 192f, -186f, 207f, 10);
            Counter("Загон быка", -138f, 156f, -120f, 176f, 1);
            Counter("Загон свинарника", -75f, 122f, -45f, 142f, 15);
            Counter("Загон овчарни", -75f, 205f, -45f, 230f, 20);
            Counter("Левада", -20f, 140f, 25f, 182f, 4);
            Counter("Выгул птичника", -10f, 218f, 20f, 236f, 0);
            Counter("Пруд", L.Pond.x - 29f, L.Pond.y - 29f, L.Pond.x + 29f, L.Pond.y + 29f, 15);
        }
    }
}
