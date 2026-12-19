using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using Village.Life;
using Village.Transforms;
using Village.World;
using L = Village.EditorTools.World.VillageLayout;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Железная дорога этапа «Жизнь»: префабы состава (RailFactory), сервис поезда с осью пути (сплайн по z = RailZ
    /// от точки за восточным краем карты до тупикового упора), позицией «хобота» элеватора и расписанием; переезд
    /// с управляемыми шлагбаумами, светофорами и препятствиями NavMesh; загрузочная труба с пулом зерна.
    /// Runtime не видит VillageLayout — все точки передаются в мировых координатах сериализованными полями.
    /// </summary>
    public static partial class RailBuilder
    {
        const float CrossingX = 400f;
        const float SpoutX = 246f;
        const float FarEastX = 1100f;      // начало оси пути за краем карты (+768): там появляется поезд
        const float SpawnFrontX = 828f;    // передняя сцепка при появлении: гудок через ~2,5 с (за 400 м до переезда)
        const float ExitFrontX = 790f;     // при уходе: весь состав восточнее края карты

        /// <summary>Головка рельса: путь VillageBuilder стоит на BaseHeight − 0,1, верх рельса на 0,695 выше.</summary>
        static float RailTop => L.BaseHeight - 0.1f + 0.695f;

        public static void Build(LifeContext ctx)
        {
            var group = ctx.Group("Железная дорога");
            var prefabs = RailFactory.BuildPrefabs();

            var path = new RailPath { points = PathPoints() };
            path.Build();

            var crossing = BuildCrossing(ctx, group);
            var loader = BuildLoader(ctx, group, prefabs, out var spout);

            var go = new GameObject("Грузовой поезд");
            go.transform.SetParent(group, false);
            var service = go.AddComponent<TrainService>();
            service.locomotivePrefab = prefabs.locomotive;
            service.hopperPrefab = prefabs.hopper;
            service.couplerSoundPrefab = prefabs.couplerSound;
            service.path = path;
            service.crossing = crossing;
            service.crossingPoint = crossing.transform.position;
            service.loader = loader;
            service.spoutPoint = spout;
            service.spawnFrontS = path.Project(L.ToWorld(new Vector2(SpawnFrontX, L.RailZ), RailTop));
            service.exitFrontS = path.Project(L.ToWorld(new Vector2(ExitFrontX, L.RailZ), RailTop));

            Debug.Log($"[Village] Ж/д: ось пути {path.Length:0} м, хобот на {spout.y - RailTop:0.00} м над головкой рельса " +
                      $"(верх комингса люка хоппера {RailFactory.HatchTop + 0.17f:0.00} м)");
        }

        /// <summary>Контрольные точки оси: каждые 50 м с востока (s = 0 за краем карты) на запад до упора.</summary>
        static Vector3[] PathPoints()
        {
            var points = new List<Vector3>();
            for (float x = FarEastX; x > L.RailStartX + 30f; x -= 50f)
                points.Add(L.ToWorld(new Vector2(x, L.RailZ), RailTop));
            points.Add(L.ToWorld(new Vector2(L.RailStartX + 0.5f, L.RailZ), RailTop));
            return points.ToArray();
        }

        // ---------- Переезд ----------

        static CrossingController BuildCrossing(LifeContext ctx, Transform group)
        {
            var go = new GameObject("Переезд");
            go.transform.SetParent(group, false);
            go.transform.position = ctx.World(new Vector2(CrossingX, L.RailZ));
            var controller = go.AddComponent<CrossingController>();

            // Шлагбаумы VillageBuilder качались по таймеру (KinematicMotion) — теперь ими управляет переезд по поезду.
            var barriers = new List<Rigidbody>();
            var closed = new List<Quaternion>();
            var kinematic = ctx.dynamics.transform.Find("Переезд (Kinematic)");
            if (kinematic != null)
            {
                foreach (Transform t in kinematic)
                {
                    if (t.name != "Шлагбаум") continue;
                    var motion = t.GetComponent<KinematicMotion>();
                    if (motion != null) Object.DestroyImmediate(motion);
                    var rb = t.GetComponent<Rigidbody>();
                    if (rb == null) rb = t.gameObject.AddComponent<Rigidbody>();
                    rb.isKinematic = true;
                    rb.useGravity = false;
                    rb.interpolation = RigidbodyInterpolation.Interpolate;
                    closed.Add(t.rotation);
                    t.rotation *= Quaternion.AngleAxis(controller.openAngle, controller.localAxis);   // в редакторе — открыт
                    var selectable = t.GetComponent<SelectableObject>();
                    if (selectable != null) selectable.displayName = "Шлагбаум переезда (Kinematic, по поезду)";
                    barriers.Add(rb);
                }
            }
            if (barriers.Count == 0) Debug.LogWarning("[Village] Ж/д: шлагбаумы переезда не найдены");
            controller.barriers = barriers.ToArray();
            controller.closedRotations = closed.ToArray();

            // Светофоры — у каждого шлагбаума, огнями навстречу машинам (юг смотрит на юг, север — на север).
            var left = new List<Renderer>();
            var right = new List<Renderer>();
            var moon = new List<Renderer>();
            foreach (int s in new[] { -1, 1 })
            {
                var signal = RailFactory.CrossingSignal(out var l, out var r, out var m);
                signal.transform.SetParent(go.transform, false);
                var local = new Vector2(CrossingX + s * 6.8f, L.RailZ + s * 6f);
                signal.transform.SetPositionAndRotation(ctx.World(local, -0.05f), Quaternion.Euler(0f, s < 0 ? 0f : 180f, 0f));
                left.Add(l);
                right.Add(r);
                moon.Add(m);
            }
            controller.redLeft = left.ToArray();
            controller.redRight = right.ToArray();
            controller.moonLamps = moon.ToArray();
            controller.redOn = RailFactory.RedOn;
            controller.redOff = RailFactory.RedOff;
            controller.moonOn = RailFactory.MoonOn;
            controller.moonOff = RailFactory.MoonOff;

            // Поперёк дороги за шлагбаумами — вырезаемые препятствия NavMesh: при закрытом переезде жители ждут.
            var obstacles = new List<NavMeshObstacle>();
            foreach (int s in new[] { -1, 1 })
            {
                var o = new GameObject(s < 0 ? "Ожидание у переезда (юг)" : "Ожидание у переезда (север)");
                o.transform.SetParent(go.transform, false);
                o.transform.position = ctx.World(new Vector2(CrossingX, L.RailZ + s * 8.5f), 1f);
                var obstacle = o.AddComponent<NavMeshObstacle>();
                obstacle.shape = NavMeshObstacleShape.Box;
                obstacle.size = new Vector3(20f, 2f, 1.2f);
                obstacle.carving = true;
                obstacle.carveOnlyStationary = true;
                obstacle.enabled = false;
                obstacles.Add(obstacle);
            }
            controller.obstacles = obstacles.ToArray();
            return controller;
        }

        // ---------- Загрузочная труба ----------

        static GrainLoader BuildLoader(LifeContext ctx, Transform group, RailFactory.Prefabs prefabs, out Vector3 spout)
        {
            // Труба-«хобот» в башне элеватора VillageBuilder: цилиндр от (6, 5, 30) вверх в осях элеватора.
            var elevator = ctx.statics.transform.Find("Ток и элеватор/Элеватор");
            spout = elevator != null
                ? elevator.TransformPoint(new Vector3(6f, 5f, 30f))
                : L.ToWorld(new Vector2(SpoutX, L.RailZ), RailTop + 4.4f);
            if (elevator == null) Debug.LogWarning("[Village] Ж/д: элеватор не найден, позиция трубы взята по плану");

            var go = new GameObject("Загрузка зерна (хобот)");
            go.transform.SetParent(group, false);
            go.transform.position = spout;
            var loader = go.AddComponent<GrainLoader>();
            loader.dropPrefab = prefabs.grainDrop;
            loader.dust = RailFactory.GrainDust(go.transform);
            loader.dust.transform.localPosition = new Vector3(0f, -0.4f, 0f);

            var stream = new MeshBuilder();
            stream.Cylinder(0, new Vector3(0f, -1f, 0f), 0.07f, 1f, 8, default, false);
            var streamRenderer = RailFactory.MeshObject("Струя зерна", go.transform,
                M.SaveMesh(stream.Build("Rail_Grain_Stream"), "Rail_Grain_Stream"), new[] { RailFactory.Grain });
            streamRenderer.shadowCastingMode = ShadowCastingMode.Off;
            streamRenderer.gameObject.SetActive(false);
            loader.stream = streamRenderer.transform;
            return loader;
        }
    }
}
