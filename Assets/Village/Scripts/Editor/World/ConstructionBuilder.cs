using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using Village.Construction;
using Village.Life;
using Village.Transforms;
using F = Village.EditorTools.World.ConstructionMachineFactory;
using L = Village.EditorTools.World.VillageLayout;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Этап 5 «Техника», строительная часть (практика 12–16): четыре машины стройки коровника, поля высот грунта,
    /// пул гранул, поддоны кирпича и дирижёр ConstructionSite. Вызывается из VillageBuilder.Build после RoadAirBuilder
    /// (котлован ConstructionPit уже создан им — здесь он только подключается к куче ручного грунта).
    /// Планировка (локальные координаты карты): экскаватор (-279; -59.5) смотрит на котлован; самосвал грузится
    /// на полосе x = -273 и задним ходом сдаёт к отвалу (-288…-256; -37…-21); бульдозер планирует отвал проходами
    /// на север; автокран (-270; -84) носит поддоны со склада (-261…-258; -89…-88) на плиту фундамента (-286; -87).
    /// </summary>
    [NoAutoStaticsCleanup]
    public static partial class ConstructionBuilder
    {
        static LifeContext ctx;

        static Vector3 Wy(float x, float z, float lift = 0f) => ctx.World(new Vector2(x, z), lift);
        static Vector3 Wf(float x, float z) => L.ToWorld(new Vector2(x, z), 0f);

        public static void Build(LifeContext context)
        {
            ctx = context;
            var group = ctx.Group("Стройка");
            var soil = M.Textured("Soil_Pile", "brown_mud_dry", 3f, new Color(0.62f, 0.5f, 0.38f));

            // Пул гранул.
            var granulesGo = new GameObject("Сыпучие гранулы (пул, ≤150 тел)");
            granulesGo.transform.SetParent(group, false);
            var granules = granulesGo.AddComponent<BulkGranules>();
            granules.mesh = F.GranuleMesh();
            granules.material = soil;
            granules.maxActive = 150;

            // Кучи грунта (поля высот).
            // Ручной отвал — вал вдоль X высотой ≤ 3,5 м с откосом 35° (SoilHeap.Pour): поле 26 × 16 м между кучами
            // песка/щебня и краном вмещает ~740 м³ (весь грунт котлована с разрыхлением — ~500–650 м³).
            var spoil = Heap(group, "Ручной отвал у котлована", -297, -79, 26f, 16f, 20f, new Vector2(13f, 8f), soil);
            spoil.maxHeight = 3.5f;
            spoil.ridgeHalfLength = 5f;
            var dump = Heap(group, "Отвал грунта (планировка)", -288, -37, 32f, 16f, 18f, new Vector2(15f, 5f), soil);

            // Котлован: ручной грунт — в поле высот вместо конуса.
            var pit = ctx.life.GetComponentsInChildren<ConstructionPit>(true).FirstOrDefault();
            if (pit != null)
            {
                if (pit.spoilHeap != null) Object.DestroyImmediate(pit.spoilHeap.gameObject);
                pit.spoilHeap = null;
                pit.spoilField = spoil;
                pit.spoilPoint = Wy(-284f, -71f);
                EditorUtility.SetDirty(pit);
            }
            else Debug.LogWarning("[Village] ConstructionPit не найден — ручной грунт не подключён к куче");

            var excavator = BuildExcavator(group, soil, spoil);
            var truck = BuildTruck(group, soil);
            var dozer = BuildDozer(group, dump);
            var pallets = BuildPallets(group);
            var crane = BuildCrane(group);

            // Дирижёр.
            var siteGo = new GameObject("Стройка коровника (ConstructionSite)");
            siteGo.transform.SetParent(group, false);
            siteGo.transform.position = Wy(-280f, -57f);
            var site = siteGo.AddComponent<ConstructionSite>();
            site.excavator = excavator;
            site.truck = truck;
            site.dozer = dozer;
            site.crane = crane;
            site.pit = pit;
            site.spoil = spoil;
            site.dump = dump;
            site.granules = granules;
            site.laneOrigin = Wf(-273f, -41.5f);
            site.laneDirection = Vector3.forward;
            site.laneLength = 14f;
            site.laneSpacing = 3f;
            site.laneCount = 7;
            site.pallets = pallets;
            float slabTop = SlabTop();
            site.foundationCenter = Wf(-286f, -87f) + Vector3.up * slabTop;
            site.foundationSize = new Vector2(12f, 10f);
            site.slots = new Vector3[6];
            for (int i = 0; i < 6; i++)
                site.slots[i] = Wf(-288.6f + (i % 3) * 2.6f, -88.2f + (i / 3) * 2.4f) + Vector3.up * (slabTop + 0.02f);
            EditorUtility.SetDirty(site);
        }

        // ---------- Кучи ----------

        static SoilHeap Heap(Transform parent, string name, float x0, float z0, float sx, float sz, float volume, Vector2 center, Material soil)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(Wy(x0, z0), Quaternion.identity);
            var heap = go.AddComponent<SoilHeap>();
            heap.displayName = name;
            heap.terrain = ctx.terrain;
            heap.size = new Vector2(sx, sz);
            heap.cell = 0.5f;
            heap.material = soil;
            heap.initialVolume = volume;
            heap.initialCenter = center;
            go.AddComponent<SelectableObject>().displayName = name;
            return heap;
        }

        // ---------- Общее ----------

        static void Place(GameObject go, Transform parent, float x, float z, float yaw)
        {
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(Wy(x, z), Quaternion.Euler(0f, yaw, 0f));
        }

        static Rigidbody Body(GameObject go, float mass, bool kinematic)
        {
            var body = go.AddComponent<Rigidbody>();
            body.mass = mass;
            body.isKinematic = kinematic;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.solverIterations = 12;
            if (!kinematic) body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            return body;
        }

        static void Common(ConstructionMachine m, string id, string name, Transform cameraTarget, float camDistance, float camHeight,
            int engineHz, float pulse)
        {
            m.machineId = id;
            m.displayName = name;
            m.cameraTarget = cameraTarget;
            m.cameraDistance = camDistance;
            m.cameraHeight = camHeight;
            m.terrain = ctx.terrain;
            var source = m.gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = true;
            source.spatialBlend = 1f;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = 6f;
            source.maxDistance = 140f;
            var engine = m.gameObject.AddComponent<EngineSound>();
            engine.baseFrequency = engineHz;
            engine.firingPulse = pulse;
            engine.pitchRange = new Vector2(0.7f, 1.4f);
            engine.volumeRange = new Vector2(0.25f, 0.75f);
            m.engine = engine;
            m.gameObject.AddComponent<SelectableObject>().displayName = name + " (F — сесть)";
            // Машины строятся после запекания NavMesh: стоящую машину жители обходят по вырезу.
            NavCarve.Add(m.gameObject, 0.5f);
        }

        static void Rams(RamRig[] rams)
        {
            if (rams == null) return;
            foreach (var r in rams)
            {
                if (r?.ram == null) continue;
                var ram = r.ram.gameObject.AddComponent<HydraulicRam>();
                ram.anchorA = r.anchorA;
                ram.anchorB = r.anchorB;
                ram.stages = r.stages;
                ram.stageLength = r.stageLength;
            }
        }

        static TrackBelt Belt(TrackRig t) => new()
        {
            track = t.track, links = t.links, frontZ = t.frontZ, rearZ = t.rearZ, axleY = t.axleY, radius = t.radius,
        };

        static BulkReceiver Receiver(Transform at, Vector2 size, float capacity, Material soil, bool accepts, bool levelCollider)
        {
            var r = at.gameObject.AddComponent<BulkReceiver>();
            r.size = size;
            r.capacity = capacity;
            r.material = soil;
            r.acceptsGranules = accepts;
            r.levelCollider = levelCollider;
            r.resolutionX = Mathf.Max(4, Mathf.RoundToInt(size.x * 3f));
            r.resolutionZ = Mathf.Max(4, Mathf.RoundToInt(size.y * 3f));
            return r;
        }

        static float SlabTop()
        {
            Physics.SyncTransforms();
            var slab = ctx.statics.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Фундамент коровника");
            var box = slab != null ? slab.GetComponent<BoxCollider>() : null;
            return box != null ? box.bounds.max.y : ctx.Height(new Vector2(-286f, -87f)) + 0.25f;
        }

        // ---------- Машины ----------

        static Excavator BuildExcavator(Transform parent, Material soil, SoilHeap spoil)
        {
            var rig = F.Excavator();
            var go = rig.root;
            go.name = "Экскаватор ЭО-4121";
            Place(go, parent, -279f, -59.5f, -90f);
            Body(go, 20000f, true);
            var e = go.AddComponent<Excavator>();
            Common(e, "excavator-1", "Экскаватор ЭО-4121", rig.cameraTarget, 14f, 3.5f, 32, 0.55f);
            e.turret = rig.turret;
            e.boom = rig.boom;
            e.stick = rig.stick;
            e.bucket = rig.bucket;
            e.bucketTip = rig.bucketTip;
            e.bucketMouth = rig.bucketMouth;
            e.boomLength = rig.boomLength;
            e.stickLength = rig.stickLength;
            e.bucketLength = rig.bucketLength;
            e.gauge = rig.gauge;
            e.leftTrack = Belt(rig.left);
            e.rightTrack = Belt(rig.right);
            e.bucketFill = Receiver(rig.bucketFill, new Vector2(0.9f, 0.9f), 1.2f, soil, false, false);
            e.bucketCapacity = 1f;
            e.spoil = spoil;
            e.digSpots = new[] { Wf(-286f, -57f), Wf(-286.5f, -59.5f), Wf(-285.5f, -56f) };
            Rams(rig.rams);
            EditorUtility.SetDirty(e);
            return e;
        }

        static DumpTruck BuildTruck(Transform parent, Material soil)
        {
            var rig = F.DumpTruck();
            var go = rig.root;
            go.name = "Самосвал КамАЗ-5511";
            // Под погрузкой: кузов (центр пола на +0,2 м от корня) в точке (-273; -55), кабиной на юг.
            Place(go, parent, -273f, -54.8f, 180f);
            go.transform.position += Vector3.up * 0.05f;
            var body = Body(go, 9000f, false);
            body.linearDamping = 0.05f;
            body.angularDamping = 0.3f;
            var t = go.AddComponent<DumpTruck>();
            Common(t, "dump-1", "Самосвал КамАЗ-5511", rig.cameraTarget, 13f, 3.2f, 36, 0.5f);

            // WheelCollider — отдельные объекты на месте колёс, подняты на половину хода подвески:
            // в покое пружина сжата до targetPosition = 0,5, и колесо встаёт туда, где нарисовано.
            const float travel = 0.22f;
            var colliders = new WheelCollider[rig.wheels.Length];
            for (int i = 0; i < rig.wheels.Length; i++)
            {
                var w = rig.wheels[i];
                var wgo = new GameObject("WC_" + w.name.Replace("Wheel_", ""));
                wgo.transform.SetParent(go.transform, false);
                wgo.transform.localPosition = w.localPosition + Vector3.up * (travel * 0.5f);
                var wc = wgo.AddComponent<WheelCollider>();
                wc.radius = rig.wheelRadius;
                wc.mass = 150f;
                wc.suspensionDistance = travel;
                wc.forceAppPointDistance = 0.25f;
                wc.wheelDampingRate = 0.5f;
                wc.suspensionSpring = new JointSpring { spring = 250000f, damper = 16000f, targetPosition = 0.5f };
                var fwd = wc.forwardFriction;
                fwd.stiffness = 1.5f;
                wc.forwardFriction = fwd;
                var side = wc.sidewaysFriction;
                side.stiffness = 1.6f;
                wc.sidewaysFriction = side;
                colliders[i] = wc;
            }
            t.wheels = colliders;
            t.wheelVisuals = rig.wheels;
            t.steeredWheels = 2;
            t.wheelBase = rig.wheels[0].localPosition.z;
            t.bed = rig.bed;
            t.tailgate = rig.tailgate;
            t.bedLip = rig.bedLip;
            t.load = Receiver(rig.bedFill, rig.fillSize, 5f, soil, true, true);
            t.emptyMass = 9000f;
            // Сдача к отвалу: задний борт (корень −2,25 м) над краем отвала z = -36,3.
            t.loadPosition = Wy(-273f, -54.8f);
            t.dumpPosition = Wy(-273f, -38.55f);
            Rams(rig.rams);
            EditorUtility.SetDirty(t);
            return t;
        }

        static Bulldozer BuildDozer(Transform parent, SoilHeap dump)
        {
            var rig = F.Bulldozer();
            var go = rig.root;
            go.name = "Бульдозер Т-130";
            Place(go, parent, -259f, -45f, 0f);
            Body(go, 14000f, true);
            var d = go.AddComponent<Bulldozer>();
            Common(d, "dozer-1", "Бульдозер Т-130", rig.cameraTarget, 12f, 3f, 30, 0.6f);
            d.blade = rig.blade;
            d.bladeTilt = rig.bladeTilt;
            d.bladeEdge = rig.bladeEdge;
            d.bladeHalfWidth = 1.6f;
            d.gauge = rig.gauge;
            d.leftTrack = Belt(rig.left);
            d.rightTrack = Belt(rig.right);
            d.heap = dump;
            d.parkPosition = Wy(-259f, -45f);
            d.parkYaw = 0f;
            Rams(rig.rams);
            EditorUtility.SetDirty(d);
            return d;
        }

        static BrickPallet[] BuildPallets(Transform parent)
        {
            var pallets = new BrickPallet[6];
            for (int i = 0; i < pallets.Length; i++)
            {
                var go = F.BrickPallet(i);
                go.name = $"Поддон кирпича {i + 1}";
                Place(go, parent, -261.3f + (i % 3) * 1.8f, -89.4f + (i / 3) * 1.8f, 0f);
                go.transform.position += Vector3.up * 0.02f;
                var body = go.AddComponent<Rigidbody>();
                body.mass = 1200f;
                body.linearDamping = 0.05f;
                body.angularDamping = 0.6f;
                body.solverIterations = 12;
                body.interpolation = RigidbodyInterpolation.Interpolate;
                var p = go.AddComponent<BrickPallet>();
                p.slingPoints = Enumerable.Range(0, 4)
                    .Select(k => go.GetComponentsInChildren<Transform>(true).FirstOrDefault(c => c.name == "SlingPoint_" + k))
                    .Where(c => c != null).ToArray();
                go.AddComponent<SelectableObject>().displayName = $"Поддон кирпича {i + 1} (Rigidbody 1,2 т)";
                NavCarve.Add(go, 0.3f);
                pallets[i] = p;
            }
            return pallets;
        }

        static TruckCrane BuildCrane(Transform parent)
        {
            var rig = F.TruckCrane();
            var go = rig.root;
            go.name = "Автокран КС-3577";
            Place(go, parent, -270f, -84f, 0f);
            Body(go, 16000f, true);
            var c = go.AddComponent<TruckCrane>();
            Common(c, "crane-1", "Автокран КС-3577", rig.cameraTarget, 18f, 4f, 34, 0.5f);
            c.turret = rig.turret;
            c.boom = rig.boom;
            c.section2 = rig.section2;
            c.section3 = rig.section3;
            c.boomHead = rig.boomHead;
            c.outriggers = rig.outriggers;
            c.jacks = rig.jacks;
            c.wheelVisuals = rig.wheels;
            c.wheelRadius = rig.wheelRadius;
            c.wheelBase = rig.wheels[0].localPosition.z - rig.wheels[2].localPosition.z;
            // Ниже ~10° стрела ложится на кабину МАЗ (ложемент) — рабочий диапазон от 10°.
            c.luffLimits = new Vector2(10f, 75f);
            Rams(rig.rams);

            // Канат: кинематический оголовок ↔ крюк (ConfigurableJoint создаёт TruckCrane при старте).
            var anchorGo = new GameObject("Оголовок стрелы (канат, Kinematic)");
            anchorGo.transform.SetParent(parent, false);
            anchorGo.transform.position = rig.boomHead.position;
            var anchor = anchorGo.AddComponent<Rigidbody>();
            anchor.isKinematic = true;
            anchor.interpolation = RigidbodyInterpolation.Interpolate;
            c.tipAnchor = anchor;

            var hookGo = F.CraneHook();
            hookGo.name = "Крюк крана";
            hookGo.transform.SetParent(parent, false);
            hookGo.transform.position = rig.boomHead.position + Vector3.down * 3f;
            var hook = hookGo.AddComponent<Rigidbody>();
            hook.mass = 150f;
            hook.linearDamping = 0.02f;
            hook.angularDamping = 0.8f;
            hook.solverIterations = 12;
            hook.interpolation = RigidbodyInterpolation.Interpolate;
            c.hook = hook;

            var rope = F.RopeSegment("Канат", 0.018f);
            rope.transform.SetParent(parent, false);
            c.rope = rope.transform;
            c.slings = new Transform[4];
            for (int i = 0; i < 4; i++)
            {
                var s = F.RopeSegment("Стропа " + (i + 1), 0.012f);
                s.transform.SetParent(parent, false);
                s.SetActive(false);
                c.slings[i] = s.transform;
            }
            EditorUtility.SetDirty(c);
            return c;
        }
    }
}
