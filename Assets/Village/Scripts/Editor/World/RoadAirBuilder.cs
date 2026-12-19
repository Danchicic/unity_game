using System.Collections.Generic;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using Village.Field;
using Village.Life;
using Village.Transforms;
using B = Village.EditorTools.World.BuildingFactory;
using L = Village.EditorTools.World.VillageLayout;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Сборка «дороги и неба» этапа «Жизнь»: дорожная сеть, два трактора (МТЗ-82 и К-700 с ИИ полевых работ
    /// FieldTractor — поля и орудия им назначает FieldBuilder), зерновоз по петле ток — весовая — центр — машинный двор, Ан-2 с навесом
    /// и рулёжкой, ветроуказатель по ветру и котлован стройки. Runtime-код не знает VillageLayout, поэтому
    /// все точки переводятся в мировые координаты здесь и кладутся в сериализованные поля.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static partial class RoadAirBuilder
    {
        static LifeContext ctx;

        static Vector3 W(float x, float z) => L.ToWorld(new Vector2(x, z));
        static Vector3 Wy(float x, float z, float lift = 0f) => ctx.World(new Vector2(x, z), lift);
        static Vector2 W2(float x, float z) => new(x + L.Half, z + L.Half);
        static Vector3[] Ws(params Vector2[] local) => local.Select(p => W(p.x, p.y)).ToArray();

        public static void Build(LifeContext context)
        {
            ctx = context;
            var traffic = ctx.Group("Техника");
            var air = ctx.Group("Авиация");
            var site = ctx.Group("Стройка");

            BuildRoadNetwork(traffic);
            BuildTractors(traffic);
            BuildTruck(traffic);
            BuildAn2(air);
            FixWindsock();
            BuildPit(site);
            ctx = null;
        }

        // ---------- Дорожная сеть ----------

        static void BuildRoadNetwork(Transform parent)
        {
            var go = new GameObject("Дорожная сеть");
            go.transform.SetParent(parent, false);
            var net = go.AddComponent<RoadNetwork>();
            int n = 0;
            foreach (var road in L.Roads)
                net.roads.Add(new RoadNetwork.Polyline { name = $"Дорога {++n}", width = road.width, points = road.points.Select(p => W(p.x, p.y)).ToArray() });
            // Однополосные проезды (ширина < 5 м — едут по оси): петля заправки машинного двора и петля
            // весовой у элеватора (автовесы 3,2 × 16 м вдоль Z на x = 192).
            net.roads.Add(new RoadNetwork.Polyline { name = "Петля заправки", width = 3.5f,
                points = Ws(new(142, 100), new(142, 150), new(136, 158), new(124, 158), new(118, 150), new(118, 100)) });
            net.roads.Add(new RoadNetwork.Polyline { name = "Петля весовой", width = 3.5f,
                points = Ws(new(260, 195), new(200, 195), new(192, 203), new(192, 228), new(200, 245), new(260, 245)) });
        }

        // ---------- Техника ----------

        internal static T Child<T>(GameObject go, string name) where T : Component
        {
            var t = go.GetComponentsInChildren<Transform>(true).FirstOrDefault(c => c.name == name);
            return t != null ? t.GetComponent<T>() : null;
        }

        /// <summary>Границы BoxCollider'ов корня в локальных координатах.</summary>
        static Bounds LocalBounds(GameObject go)
        {
            var boxes = go.GetComponents<BoxCollider>();
            if (boxes.Length == 0) return new Bounds(new Vector3(0, 1.2f, 1.5f), new Vector3(2f, 2.4f, 4f));
            var b = new Bounds(boxes[0].center, boxes[0].size);
            foreach (var box in boxes) b.Encapsulate(new Bounds(box.center, box.size));
            return b;
        }

        /// <summary>Общие компоненты машины: Kinematic Rigidbody, Vehicle (геометрия из иерархии), NavMeshObstacle, звук.</summary>
        internal static Vehicle SetupVehicle(GameObject go, string displayName, float maxSpeed, float accel, float lateral, float idleLph, float fullLph,
            int engineHz, float pulse)
        {
            var body = go.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.mass = 4000f;

            var v = go.AddComponent<Vehicle>();
            v.displayName = displayName;
            v.wheelFL = Child<Transform>(go, "Wheel_FL");
            v.wheelFR = Child<Transform>(go, "Wheel_FR");
            v.wheelRL = Child<Transform>(go, "Wheel_RL");
            v.wheelRR = Child<Transform>(go, "Wheel_RR");
            if (v.wheelFL != null && v.wheelRL != null)
            {
                v.wheelbase = v.wheelFL.localPosition.z - v.wheelRL.localPosition.z;
                v.frontRadius = v.wheelFL.localPosition.y;
                v.rearRadius = v.wheelRL.localPosition.y;
                v.track = Mathf.Abs(v.wheelRL.localPosition.x - v.wheelRR.localPosition.x);
            }
            var bounds = LocalBounds(go);
            v.frontOverhang = bounds.max.z;
            v.halfWidth = bounds.extents.x;
            v.height = bounds.size.y;
            v.maxSpeed = maxSpeed;
            v.acceleration = accel;
            v.lateralAcceleration = lateral;
            v.idleLitersPerHour = idleLph;
            v.fullLitersPerHour = fullLph;
            v.dustFx = Child<ParticleSystem>(go, "DustFx");
            v.exhaustFx = Child<ParticleSystem>(go, "ExhaustFx");

            var obstacle = go.AddComponent<NavMeshObstacle>();
            obstacle.shape = NavMeshObstacleShape.Box;
            obstacle.center = bounds.center;
            obstacle.size = bounds.size + new Vector3(0.4f, 0f, 0.4f);
            obstacle.carving = true;
            obstacle.carveOnlyStationary = false;
            obstacle.carvingMoveThreshold = 0.5f;
            v.navObstacle = obstacle;

            v.engine = AddEngine(go, engineHz, pulse, new Vector2(0.7f, 1.4f), new Vector2(0.25f, 0.7f), 6f, 140f);
            go.AddComponent<SelectableObject>().displayName = displayName + " (Kinematic)";
            return v;
        }

        static EngineSound AddEngine(GameObject go, int hz, float pulse, Vector2 pitch, Vector2 volume, float minDistance, float maxDistance)
        {
            var source = go.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = true;
            source.spatialBlend = 1f;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = minDistance;
            source.maxDistance = maxDistance;
            var engine = go.AddComponent<EngineSound>();
            engine.baseFrequency = hz;
            engine.firingPulse = pulse;
            engine.pitchRange = pitch;
            engine.volumeRange = volume;
            return engine;
        }

        static GameObject Instantiate(GameObject prefab, Transform parent, Vector3 world, float yaw)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            go.transform.SetPositionAndRotation(new Vector3(world.x, ctx.terrain.SampleHeight(world), world.z), Quaternion.Euler(0, yaw, 0));
            return go;
        }

        /// <summary>
        /// Трактор этапа «Техника»: сцепное устройство (навеска Hitch3P + серьга Drawbar, ConfigurableJoint к орудию)
        /// и ИИ полевых работ FieldTractor. Поля, орудия и прицеп назначает FieldBuilder.
        /// </summary>
        internal static FieldTractor SetupFieldTractor(GameObject go, string id, float mass, float tank, float turnRadius)
        {
            var body = go.GetComponent<Rigidbody>();
            body.mass = mass;
            body.solverIterations = 12;
            go.GetComponent<Vehicle>().tankCapacity = tank;
            var hitch = go.AddComponent<ToolHitch>();
            hitch.mount3P = Child<Transform>(go, "Hitch3P");
            hitch.drawbar = Child<Transform>(go, "Drawbar");
            var t = go.AddComponent<FieldTractor>();
            t.machineId = id;
            t.turnRadius = turnRadius;
            return t;
        }

        // Двор: выезд на дорогу у северного поля (44, 206) и полоса подъезда к орудиям z = 175 (с запада на восток).
        internal static readonly Vector2 YardJoin = new(44, 206);
        internal static readonly Vector2[] YardIn = { new(49, 202), new(50, 195), new(50, 184), new(53, 177.5f), new(60, 175) };

        static void ConfigureYard(FieldTractor t, Vector2 park, Vector2[] exit, Vector2[] toPark)
        {
            t.parkPoint = W(park.x, park.y);
            t.parkYaw = 0f;
            t.yardJoin = W(YardJoin.x, YardJoin.y);
            t.parkExit = Ws(exit);
            t.yardIn = Ws(YardIn);
            t.entryPath = Ws(new[] { YardJoin }.Concat(YardIn).Concat(toPark).ToArray());
        }

        // Заезд под навес: разворот на север заканчивается до линии колонн z = 179 (колонны через 6 м, x = 87…123),
        // МТЗ встаёт в пролёт 93–99 (x = 96), К-700 — в пролёт 105–111 (x = 108).
        static void BuildTractors(Transform parent)
        {
            // МТЗ-82 «mtz-1»: культиватор, сеялка, опрыскиватель (и запасной плуг) — под навесом (96, 186).
            var mtzGo = VehicleFactory.TractorMtz();
            SetupVehicle(mtzGo, "Трактор МТЗ-82", 8.3f, 1.0f, 1.8f, 2f, 14f, 30, 0.6f);
            SetupFieldTractor(mtzGo, "mtz-1", 3700f, 130f, 6f);
            var mtzPrefab = M.SavePrefab(mtzGo, "Vehicle_MTZ82");

            var a = Instantiate(mtzPrefab, parent, W(96, 186), 0f);
            a.name = "Трактор МТЗ-82";
            var ta = a.GetComponent<FieldTractor>();
            ConfigureYard(ta, new Vector2(96, 186),
                new Vector2[] { new(96, 186), new(96, 197), new(90, 203), new(64, 206), new(52, 206), YardJoin },
                new Vector2[] { new(84, 172.5f), new(90.5f, 172.5f), new(94.5f, 175f), new(96, 178.5f), new(96, 186) });
            ta.roadSpeed = 7.5f;
            EditorUtility.SetDirty(ta);

            // К-700 «k700-1»: пахота плугом ПЛН-8-35 (2,8 м) и дискование БДМ-6.
            var kGo = VehicleFactory.TractorK700();
            SetupVehicle(kGo, "Трактор К-700", 9.7f, 0.8f, 1.5f, 5f, 35f, 22, 0.5f);
            SetupFieldTractor(kGo, "k700-1", 12800f, 450f, 8f);
            var kPrefab = M.SavePrefab(kGo, "Vehicle_K700");

            var b = Instantiate(kPrefab, parent, W(108, 186), 0f);
            b.name = "Трактор К-700";
            var tb = b.GetComponent<FieldTractor>();
            ConfigureYard(tb, new Vector2(108, 186),
                new Vector2[] { new(108, 186), new(108, 197), new(102, 203), new(64, 206), new(52, 206), YardJoin },
                new Vector2[] { new(94, 170.5f), new(100.5f, 170.5f), new(105.5f, 173.5f), new(108, 178f), new(108, 186) });
            tb.roadSpeed = 8f;
            tb.fieldSpeed = 3.5f;
            EditorUtility.SetDirty(tb);
        }

        static TruckDriver.Waypoint Wp(string name, float x, float z, TruckDriver.Kind kind = TruckDriver.Kind.Pass, float wait0 = 0f, float wait1 = 0f) =>
            new() { name = name, point = W(x, z), kind = kind, waitSeconds = new Vector2(wait0, wait1) };

        static void BuildTruck(Transform parent)
        {
            var go = VehicleFactory.GrainTruck();
            SetupVehicle(go, "Зерновоз ЗИЛ-130", 16f, 1.3f, 2.2f, 2.5f, 25f, 34, 0.35f);
            go.GetComponent<Vehicle>().maxSteerDegrees = 38f;
            var driver = go.AddComponent<TruckDriver>();
            var prefab = M.SavePrefab(go, "Vehicle_GrainTruck");

            var truck = Instantiate(prefab, parent, W(230, 195), -90f);
            truck.name = "Зерновоз ЗИЛ-130";
            driver = truck.GetComponent<TruckDriver>();
            // Петля по часовой: промежуточные точки задают направление объезда (разворотов на месте нет).
            driver.loop = new[]
            {
                Wp("Машинный двор", 130, 158, TruckDriver.Kind.Garage, 30f, 40f),
                Wp("выезд со двора", 118, 130),
                Wp("Фермерская дорога", 200, 100),
                Wp("дорога к току", 260, 150),
                Wp("Ток", 230, 195, TruckDriver.Kind.Load, 40f, 50f),
                Wp("Автовесы", 192, 215, TruckDriver.Kind.Weigh, 60f, 120f),
                Wp("элеватор", 230, 245),
                Wp("на юг к Центральной", 260, 120),
                Wp("Центральная улица", 200, 0),
                Wp("Центр", 120, 0, TruckDriver.Kind.Stop, 20f, 30f),
                Wp("Центральная, запад", -100, 0),
                Wp("Западный проезд", -240, 50),
                Wp("Фермерская, запад", -100, 100),
                Wp("въезд во двор", 142, 130),
            };
            driver.spawnIndex = 4;
            EditorUtility.SetDirty(driver);
        }

        // ---------- Ан-2 ----------

        static void BuildAn2(Transform parent)
        {
            var go = VehicleFactory.An2();
            var body = go.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.mass = 5000f;
            var flight = go.AddComponent<An2Flight>();
            flight.propeller = Child<Transform>(go, "Prop");
            flight.wheelLeft = Child<Transform>(go, "Wheel_L");
            flight.wheelRight = Child<Transform>(go, "Wheel_R");
            flight.wheelTail = Child<Transform>(go, "Wheel_Tail");
            flight.sprayFx = Child<ParticleSystem>(go, "SprayFx");
            flight.dustFx = Child<ParticleSystem>(go, "DustFx");
            flight.exhaustFx = Child<ParticleSystem>(go, "ExhaustFx");
            if (flight.wheelLeft != null) flight.wheelRadius = flight.wheelLeft.localPosition.y;
            if (flight.wheelTail != null)
            {
                // Стояночный угол: поворот носом вверх вокруг точки касания основных колёс опускает хвостовое
                // колесо на землю: tg θ = h / l (h — высота низа хвостового колеса, l — его вынос назад).
                var tail = flight.wheelTail.localPosition;
                float radius = Mathf.Max(0.1f, tail.y * 0.5f);
                var mesh = flight.wheelTail.GetComponent<MeshFilter>();
                if (mesh != null && mesh.sharedMesh != null) radius = mesh.sharedMesh.bounds.extents.y;
                flight.tailWheelRadius = radius;
                flight.tailDownPitch = Mathf.Atan2(Mathf.Max(0f, tail.y - radius), Mathf.Max(1f, -tail.z)) * Mathf.Rad2Deg;
            }
            flight.engine = AddEngine(go, 26, 0.55f, new Vector2(0.55f, 1.45f), new Vector2(0.35f, 1f), 25f, 1500f);
            flight.engine.harmonics = 12;
            go.AddComponent<SelectableObject>().displayName = "Ан-2 (Kinematic)";
            var prefab = M.SavePrefab(go, "Vehicle_An2");

            var plane = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            plane.name = "Ан-2";
            flight = plane.GetComponent<An2Flight>();
            flight.parkPoint = W(30, -406);
            flight.parkYaw = 0f;
            flight.taxiPath = Ws(new(30, -406), new(30, -396), new(31, -390), new(37, -386), new(50, -385), new(75, -385));
            flight.runwayWest = W(L.Airstrip.xMin, -385);
            flight.runwayEast = W(L.Airstrip.xMax, -385);
            flight.fieldMin = W2(L.FieldSouth.xMin, L.FieldSouth.yMin);
            flight.fieldMax = W2(L.FieldSouth.xMax, L.FieldSouth.yMax);
            // Круг над деревней против часовой (вид сверху): восток → север → запад → к южному полю. y — высота над землёй.
            flight.circuit = new[]
            {
                new Vector3(620, 60, -300), new Vector3(650, 80, -120), new Vector3(540, 90, 60), new Vector3(360, 100, 180),
                new Vector3(140, 100, 250), new Vector3(-100, 100, 260), new Vector3(-320, 90, 180), new Vector3(-450, 80, 20),
                new Vector3(-500, 60, -180),
            }.Select(c => new Vector3(c.x + L.Half, c.y, c.z + L.Half)).ToArray();
            var park = W(30, -406);
            plane.transform.SetPositionAndRotation(new Vector3(park.x, ctx.terrain.SampleHeight(park), park.z),
                Quaternion.Euler(-flight.tailDownPitch, 0f, 0f));
            EditorUtility.SetDirty(flight);
        }

        /// <summary>Ветроуказатель: вместо качания по таймеру — компонент Windsock (встаёт по Wind.Direction).</summary>
        static void FixWindsock()
        {
            var sock = ctx.dynamics.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Ветроуказатель");
            if (sock == null)
            {
                Debug.LogWarning("[Village] Ветроуказатель не найден — Windsock не установлен");
                return;
            }
            foreach (var motion in sock.GetComponents<Village.World.KinematicMotion>()) Object.DestroyImmediate(motion);
            if (sock.GetComponent<Rigidbody>() == null) sock.gameObject.AddComponent<Rigidbody>().isKinematic = true;
            if (sock.GetComponent<Windsock>() == null) sock.gameObject.AddComponent<Windsock>();
        }

        // ---------- Котлован ----------

        static void BuildPit(Transform parent)
        {
            var go = new GameObject("Котлован (Terrain.SetHeights)");
            go.transform.SetParent(parent, false);
            go.transform.position = Wy(-291, -52);
            var pit = go.AddComponent<ConstructionPit>();
            pit.terrain = ctx.terrain;
            pit.min = W2(-300, -62);
            pit.max = W2(-282, -42);
            pit.targetDepth = 2f;
            pit.stepDepth = 0.2f;
            pit.minHeapScale = 0f;

            // Отвал — конус с радиусом основания 1 м и высотой tg 35° (угол естественного откоса), масштаб растёт с объёмом.
            var mb = new MeshBuilder();
            mb.Cone(0, Vector3.zero, 1f, Mathf.Tan(35f * Mathf.Deg2Rad), 16);
            var soil = M.Textured("Soil_Pile", "brown_mud_dry", 3f, new Color(0.62f, 0.5f, 0.38f));
            var heap = B.Assemble("Отвал грунта", new[] { soil }, mb, null, 0.1f, 0.006f);
            var simple = new MeshBuilder();
            simple.Cone(0, Vector3.zero, 1f, Mathf.Tan(35f * Mathf.Deg2Rad), 8);
            var collider = heap.AddComponent<MeshCollider>();
            collider.sharedMesh = M.SaveMesh(simple.Build("SpoilHeap_Collider"), "SpoilHeap_Collider");
            collider.convex = true;
            heap.AddComponent<SelectableObject>().displayName = "Отвал грунта";
            heap.transform.SetParent(go.transform, false);
            heap.transform.position = Wy(-264, -57, -0.1f);
            heap.transform.localScale = Vector3.zero;
            heap.SetActive(false);
            pit.spoilHeap = heap.transform;
            EditorUtility.SetDirty(pit);
        }
    }
}
