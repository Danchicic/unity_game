using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Village.Life;
using Village.Transforms;
using B = Village.EditorTools.World.BuildingFactory;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Процедурный подвижной состав и реквизит железной дороги: маневровый тепловоз (по мотивам ТЭМ2: длинный капот,
    /// кабина, короткий капот, две трёхосные тележки), хоппер-зерновоз (по мотивам 19-758: кузов с бункерами
    /// и загрузочным люком, две двухосные тележки), колёсные пары, комочек зерна для пула, дым, пыль, звук сцепки,
    /// светофор переезда. Кузов и тележки — отдельные Kinematic Rigidbody (их ставит на путь TrainService).
    /// </summary>
    public static class RailFactory
    {
        public sealed class Prefabs
        {
            public RailVehicle locomotive, hopper;
            public Transform grainDrop;
            public AudioSource couplerSound;
        }

        // Размеры (м): ТЭМ2 — 16,97 по автосцепкам, база тележек 8,6, колёса Ø1050; хоппер 19-758 — 14,72, база 8,65, колёса Ø950.
        const float LocoLength = 16.97f, LocoBase = 8.6f, LocoWheel = 0.525f;
        const float HopperLength = 14.72f, HopperBase = 8.65f, HopperWheel = 0.475f;
        public const float HatchTop = 4.13f;

        static Material LocoGreen => M.Plain("Rail_Loco_Green", new Color(0.15f, 0.38f, 0.25f), 0.35f, 0.1f);
        static Material LocoYellow => M.Plain("Rail_Loco_Yellow", new Color(0.95f, 0.75f, 0.14f), 0.35f);
        static Material FrameDark => M.Plain("Rail_Frame_Dark", new Color(0.09f, 0.09f, 0.09f), 0.25f, 0.3f);
        static Material WheelSteel => M.Plain("Rail_Wheel_Steel", new Color(0.3f, 0.29f, 0.27f), 0.5f, 0.7f);
        static Material HopperBody => M.Plain("Rail_Hopper_Body", new Color(0.56f, 0.53f, 0.47f), 0.3f, 0.2f);
        static Material HatchDark => M.Plain("Rail_Hatch_Dark", new Color(0.04f, 0.04f, 0.035f), 0.1f);
        public static Material Grain => M.Plain("Rail_Grain", new Color(0.86f, 0.67f, 0.32f), 0.15f);
        public static Material RedOn => M.Plain("Rail_Signal_Red_On", new Color(1f, 0.15f, 0.1f), 0.6f, 0f, new Color(1f, 0.08f, 0.04f) * 6f);
        public static Material RedOff => M.Plain("Rail_Signal_Red_Off", new Color(0.22f, 0.04f, 0.04f), 0.6f);
        public static Material MoonOn => M.Plain("Rail_Signal_Moon_On", new Color(0.9f, 0.92f, 1f), 0.6f, 0f, new Color(0.85f, 0.88f, 1f) * 4f);
        public static Material MoonOff => M.Plain("Rail_Signal_Moon_Off", new Color(0.25f, 0.26f, 0.28f), 0.6f);

        public static Prefabs BuildPrefabs() => new()
        {
            locomotive = M.SavePrefab(Locomotive(), "Rail_Locomotive").GetComponent<RailVehicle>(),
            hopper = M.SavePrefab(Hopper(), "Rail_Hopper").GetComponent<RailVehicle>(),
            grainDrop = M.SavePrefab(GrainDrop(), "Rail_GrainDrop").transform,
            couplerSound = M.SavePrefab(CouplerSound(), "Rail_CouplerSound").GetComponent<AudioSource>(),
        };

        // ---------- Тепловоз ----------

        static GameObject Locomotive()
        {
            // Палитра: 0 зелёный, 1 тёмная рама, 2 красный, 3 жёлтый, 4 стекло, 5 фара.
            var palette = new[] { LocoGreen, FrameDark, M.PaintedRed, LocoYellow, M.Glass, M.Lamp };
            float h = LocoLength * 0.5f;
            var mb = new MeshBuilder();
            mb.Box(1, new Vector3(0, 1.32f, 0), new Vector3(3.0f, 0.32f, 16.2f));                       // рама
            foreach (int s in new[] { -1, 1 })
            {
                mb.Box(2, new Vector3(0, 1.1f, s * 8.1f), new Vector3(3.0f, 0.55f, 0.3f));              // буферный брус
                mb.Box(3, new Vector3(0, 1.1f, s * 8.26f), new Vector3(3.02f, 0.12f, 0.04f));
                mb.Box(1, new Vector3(0, 1.05f, s * (h - 0.12f)), new Vector3(0.3f, 0.25f, 0.3f));      // автосцепка
                foreach (int side in new[] { -1, 1 })
                    mb.Box(1, new Vector3(side * 1.3f, 0.85f, s * 7.75f), new Vector3(0.45f, 0.5f, 0.4f)); // подножки
            }
            mb.Box(0, new Vector3(0, 2.52f, 2.5f), new Vector3(2.3f, 2.07f, 10.2f));                   // длинный капот
            mb.Box(0, new Vector3(0, 3.6f, 2.5f), new Vector3(2.1f, 0.1f, 10.0f));
            mb.Box(3, new Vector3(0, 1.9f, 2.5f), new Vector3(2.33f, 0.14f, 10.22f));                  // жёлтая полоса
            for (int k = 0; k < 6; k++)
                foreach (int side in new[] { -1, 1 })
                    mb.Box(1, new Vector3(side * 1.16f, 2.75f, -1.6f + k * 1.6f), new Vector3(0.02f, 0.8f, 1.1f)); // жалюзи
            mb.Box(0, new Vector3(0, 2.89f, -4.3f), new Vector3(3.0f, 2.82f, 3.4f));                   // кабина
            mb.Box(0, new Vector3(0, 4.38f, -4.3f), new Vector3(3.15f, 0.16f, 3.6f));
            mb.Box(3, new Vector3(0, 1.9f, -4.3f), new Vector3(3.02f, 0.14f, 3.42f));
            foreach (int side in new[] { -1, 1 })
            {
                mb.Box(4, new Vector3(side * 0.75f, 3.85f, -2.58f), new Vector3(0.9f, 0.6f, 0.04f));   // лобовые окна
                mb.Box(4, new Vector3(side * 0.75f, 3.85f, -6.02f), new Vector3(0.9f, 0.6f, 0.04f));
                mb.Box(4, new Vector3(side * 1.51f, 3.7f, -4.3f), new Vector3(0.04f, 0.8f, 1.7f));      // боковые
                mb.Box(3, new Vector3(side * 1.45f, 2.3f, 2.5f), new Vector3(0.04f, 0.04f, 10f));       // поручни
            }
            mb.Box(0, new Vector3(0, 2.34f, -7.0f), new Vector3(2.3f, 1.72f, 2.0f));                   // короткий капот
            mb.Box(3, new Vector3(0, 1.9f, -7.0f), new Vector3(2.33f, 0.14f, 2.02f));
            mb.Cylinder(1, new Vector3(0, 3.6f, 0.8f), 0.18f, 0.42f, 10);                              // выхлопная труба
            mb.Cylinder(5, new Vector3(0, 3.3f, 7.6f), 0.17f, 0.08f, 12, Quaternion.Euler(90f, 0f, 0f)); // прожекторы
            mb.Cylinder(5, new Vector3(0, 4.15f, -6.1f), 0.15f, 0.08f, 12, Quaternion.Euler(-90f, 0f, 0f));
            mb.Box(1, new Vector3(0, 0.85f, 0), new Vector3(2.2f, 0.8f, 3.4f));                        // топливный бак

            var lod1 = new MeshBuilder();
            lod1.Box(1, new Vector3(0, 1.2f, 0), new Vector3(3.0f, 0.5f, 16.6f));
            lod1.Box(0, new Vector3(0, 2.52f, 2.5f), new Vector3(2.3f, 2.1f, 10.2f));
            lod1.Box(0, new Vector3(0, 2.95f, -4.3f), new Vector3(3.0f, 2.95f, 3.4f));
            lod1.Box(0, new Vector3(0, 2.34f, -7.0f), new Vector3(2.3f, 1.72f, 2.0f));

            var body = B.Assemble("Rail_Loco_Body", palette, mb, lod1, 0.08f, 0.004f);
            body.name = "Кузов";
            B.AddBox(body, new Vector3(0, 2.85f, 0), new Vector3(3.0f, 3.3f, 16.6f));
            body.AddComponent<SelectableObject>().displayName = "Тепловоз ТЭМ2 (Kinematic)";

            var exhaust = new GameObject("Выхлоп");
            exhaust.transform.SetParent(body.transform, false);
            exhaust.transform.localPosition = new Vector3(0, 4.05f, 0.8f);
            exhaust.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
            var smoke = Smoke(exhaust);

            var horn = body.AddComponent<AudioSource>();
            horn.playOnAwake = false;
            horn.spatialBlend = 1f;
            horn.rolloffMode = AudioRolloffMode.Logarithmic;
            horn.minDistance = 45f;
            horn.maxDistance = 1500f;
            horn.dopplerLevel = 0.6f;

            var vehicle = Assemble("Тепловоз ТЭМ2", body, LocoBase, LocoWheel, new[] { -1.85f, 0f, 1.85f }, 1.05f, 4.8f);
            vehicle.length = LocoLength;
            vehicle.massEmpty = 120000f;
            vehicle.capacityTons = 0f;
            vehicle.smoke = smoke;
            vehicle.horn = horn;
            return vehicle.gameObject;
        }

        // ---------- Хоппер ----------

        static GameObject Hopper()
        {
            // Палитра: 0 кузов, 1 рама, 2 металл, 3 тёмный проём люка.
            var palette = new[] { HopperBody, FrameDark, M.Metal, HatchDark };
            float h = HopperLength * 0.5f;
            var mb = new MeshBuilder();
            mb.Box(1, new Vector3(0, 1.1f, 0), new Vector3(0.6f, 0.35f, 14.2f));                        // хребтовая балка
            foreach (int s in new[] { -1, 1 })
            {
                mb.Box(1, new Vector3(0, 1.2f, s * 6.75f), new Vector3(3.0f, 0.12f, 1.1f));            // концевые площадки
                mb.Box(1, new Vector3(0, 1.15f, s * HopperBase * 0.5f), new Vector3(2.6f, 0.3f, 0.5f)); // шкворневые балки
                mb.Box(1, new Vector3(0, 1.05f, s * (h - 0.15f)), new Vector3(0.3f, 0.25f, 0.35f));     // автосцепка
                mb.Box(1, new Vector3(1.3f, 2.7f, s * 6.18f), new Vector3(0.05f, 2.6f, 0.05f));        // лестница
                mb.Box(1, new Vector3(0.9f, 2.7f, s * 6.18f), new Vector3(0.05f, 2.6f, 0.05f));
                for (int r = 0; r < 6; r++) mb.Box(1, new Vector3(1.1f, 1.6f + r * 0.42f, s * 6.18f), new Vector3(0.45f, 0.04f, 0.04f));
            }
            mb.Box(0, new Vector3(0, 3.0f, 0), new Vector3(3.2f, 2.0f, 12.2f));                        // кузов
            mb.Box(0, new Vector3(0, 4.06f, 0), new Vector3(3.0f, 0.12f, 12.0f));                      // крыша
            for (int k = 0; k <= 10; k++)
                foreach (int side in new[] { -1, 1 })
                    mb.Box(0, new Vector3(side * 1.62f, 3.0f, -5.5f + k * 1.1f), new Vector3(0.05f, 2.0f, 0.12f)); // стойки
            // Разгрузочные бункеры — усечённые пирамиды; крайние выше, над тележками.
            Frustum(mb, 0, new Vector3(0, 0.85f, -1.5f), new Vector2(0.5f, 0.45f), new Vector2(1.6f, 1.45f), 2.0f);
            Frustum(mb, 0, new Vector3(0, 0.85f, 1.5f), new Vector2(0.5f, 0.45f), new Vector2(1.6f, 1.45f), 2.0f);
            Frustum(mb, 0, new Vector3(0, 1.4f, -4.55f), new Vector2(0.5f, 0.45f), new Vector2(1.6f, 1.45f), 2.0f);
            Frustum(mb, 0, new Vector3(0, 1.4f, 4.55f), new Vector2(0.5f, 0.45f), new Vector2(1.6f, 1.45f), 2.0f);
            foreach (float z in new[] { -4.55f, -1.5f, 1.5f, 4.55f })
                mb.Box(2, new Vector3(0, z * z > 10f ? 1.32f : 0.77f, z), new Vector3(1.05f, 0.16f, 0.95f)); // затворы
            mb.Box(2, new Vector3(0, 4.14f, -3.6f), new Vector3(0.7f, 0.04f, 4.6f));                   // ходовые мостки
            mb.Box(2, new Vector3(0, 4.14f, 3.6f), new Vector3(0.7f, 0.04f, 4.6f));
            // Загрузочный люк: комингс и тёмный проём.
            mb.Box(0, new Vector3(0, 4.21f, -0.75f), new Vector3(1.0f, 0.18f, 0.1f));
            mb.Box(0, new Vector3(0, 4.21f, 0.75f), new Vector3(1.0f, 0.18f, 0.1f));
            mb.Box(0, new Vector3(-0.5f, 4.21f, 0), new Vector3(0.1f, 0.18f, 1.5f));
            mb.Box(0, new Vector3(0.5f, 4.21f, 0), new Vector3(0.1f, 0.18f, 1.5f));
            mb.Box(3, new Vector3(0, 4.125f, 0), new Vector3(0.9f, 0.01f, 1.4f));

            var lod1 = new MeshBuilder();
            lod1.Box(1, new Vector3(0, 1.15f, 0), new Vector3(2.8f, 0.4f, 14.4f));
            lod1.Box(0, new Vector3(0, 3.06f, 0), new Vector3(3.2f, 2.12f, 12.2f));
            Frustum(lod1, 0, new Vector3(0, 0.9f, 0), new Vector2(0.5f, 2.6f), new Vector2(1.6f, 4.4f), 2.0f);

            var body = B.Assemble("Rail_Hopper_Body", palette, mb, lod1, 0.08f, 0.004f);
            body.name = "Кузов";
            B.AddBox(body, new Vector3(0, 2.6f, 0), new Vector3(3.2f, 3.0f, 14.4f));

            // Крышка люка на петле вдоль оси Z (край −X комингса) и горка зерна под люком.
            var lidPivot = new GameObject("Крышка люка");
            lidPivot.transform.SetParent(body.transform, false);
            lidPivot.transform.localPosition = new Vector3(-0.5f, 4.3f, 0);
            var lid = new MeshBuilder();
            lid.Box(0, new Vector3(0.52f, 0.025f, 0), new Vector3(1.08f, 0.05f, 1.56f));
            var lidRenderer = MeshObject("Крышка", lidPivot.transform, M.SaveMesh(lid.Build("Rail_Hopper_Lid"), "Rail_Hopper_Lid"), new[] { HopperBody });

            var pileMesh = new MeshBuilder();
            pileMesh.Cone(0, Vector3.zero, 0.62f, 0.28f, 14);                                   // полная горка — вровень с комингсом
            var pileRenderer = MeshObject("Горка зерна", body.transform, M.SaveMesh(pileMesh.Build("Rail_Grain_Pile"), "Rail_Grain_Pile"), new[] { Grain });
            pileRenderer.transform.localPosition = new Vector3(0, 4.02f, 0);
            pileRenderer.shadowCastingMode = ShadowCastingMode.Off;
            AddToLod0(body, lidRenderer, pileRenderer);

            var vehicle = Assemble("Хоппер-зерновоз", body, HopperBase, HopperWheel, new[] { -0.925f, 0.925f }, 1.0f, 2.9f);
            vehicle.length = HopperLength;
            vehicle.massEmpty = 22000f;
            vehicle.capacityTons = 65f;
            vehicle.hatchLocal = new Vector3(0, HatchTop, 0);
            vehicle.hatchLid = lidPivot.transform;
            vehicle.pile = pileRenderer.transform;
            return vehicle.gameObject;
        }

        /// <summary>Корень единицы: кузов + две тележки, у каждой части — Kinematic Rigidbody с интерполяцией.</summary>
        static RailVehicle Assemble(string name, GameObject body, float bogieBase, float wheelRadius, float[] axles, float sideX, float frameLength)
        {
            var root = new GameObject(name);
            var vehicle = root.AddComponent<RailVehicle>();
            body.transform.SetParent(root.transform, false);
            vehicle.body = Kinematic(body);
            vehicle.bogieBase = bogieBase;
            vehicle.wheelRadius = wheelRadius;

            var front = Bogie("Тележка передняя", wheelRadius, axles, sideX, frameLength, out vehicle.frontWheels);
            front.transform.SetParent(root.transform, false);
            front.transform.localPosition = new Vector3(0, 0, bogieBase * 0.5f);
            vehicle.frontBogie = Kinematic(front);
            var rear = Bogie("Тележка задняя", wheelRadius, axles, sideX, frameLength, out vehicle.rearWheels);
            rear.transform.SetParent(root.transform, false);
            rear.transform.localPosition = new Vector3(0, 0, -bogieBase * 0.5f);
            vehicle.rearBogie = Kinematic(rear);
            return vehicle;
        }

        static Rigidbody Kinematic(GameObject go)
        {
            var rb = go.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            rb.useGravity = false;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            return rb;
        }

        /// <summary>Тележка: боковые рамы, надрессорная балка, буксы, пружины; колёсные пары — дочерние (крутятся вокруг X).</summary>
        static GameObject Bogie(string name, float r, float[] axles, float sideX, float frameLength, out Transform[] wheels)
        {
            var mb = new MeshBuilder();
            foreach (int side in new[] { -1, 1 })
            {
                mb.Box(0, new Vector3(side * sideX, r + 0.08f, 0), new Vector3(0.22f, 0.42f, frameLength));
                mb.Cylinder(1, new Vector3(side * sideX, r + 0.05f, 0), 0.11f, 0.32f, 8);
                foreach (float z in axles)
                    mb.Box(0, new Vector3(side * sideX, r, z), new Vector3(0.34f, 0.34f, 0.4f));      // буксы
            }
            mb.Box(0, new Vector3(0, r + 0.22f, 0), new Vector3(sideX * 2f + 0.1f, 0.28f, 0.42f));     // надрессорная балка
            // Имя ассета меша — по типу тележки (у тепловоза трёхосная, у хоппера двухосная); передняя и задняя делят один меш.
            var go = B.Assemble($"Rail_Bogie_{axles.Length}", new[] { FrameDark, M.Metal }, mb, null, 0.1f, 0.02f);
            go.name = name;

            var wheelMesh = WheelsetMesh(r);
            wheels = new Transform[axles.Length];
            var renderers = new List<Renderer>();
            for (int i = 0; i < axles.Length; i++)
            {
                var renderer = MeshObject($"Колёсная пара {i + 1}", go.transform, wheelMesh, new[] { WheelSteel, M.PaintedWhite });
                renderer.transform.localPosition = new Vector3(0, r, axles[i]);
                wheels[i] = renderer.transform;
                renderers.Add(renderer);
            }
            AddToLod0(go, renderers.ToArray());
            return go;
        }

        /// <summary>Колёсная пара: два колеса с ребордами на оси, колея 1520 мм; белые метки на дисках показывают вращение.</summary>
        static Mesh WheelsetMesh(float r)
        {
            string name = $"Rail_Wheelset_{r * 1000f:0}";
            var mb = new MeshBuilder();
            var toX = Quaternion.Euler(0f, 0f, -90f);                  // ось цилиндра Y → X
            mb.Cylinder(0, new Vector3(0.70f, 0, 0), r, 0.13f, 16, toX);
            mb.Cylinder(0, new Vector3(-0.83f, 0, 0), r, 0.13f, 16, toX);
            mb.Cylinder(0, new Vector3(0.67f, 0, 0), r + 0.03f, 0.03f, 16, toX);   // реборды
            mb.Cylinder(0, new Vector3(-0.70f, 0, 0), r + 0.03f, 0.03f, 16, toX);
            mb.Cylinder(0, new Vector3(-0.70f, 0, 0), 0.08f, 1.4f, 8, toX);        // ось
            mb.Cylinder(0, new Vector3(0.83f, 0, 0), 0.12f, 0.1f, 8, toX);         // буксовые шейки
            mb.Cylinder(0, new Vector3(-0.93f, 0, 0), 0.12f, 0.1f, 8, toX);
            foreach (int side in new[] { -1, 1 })
                mb.Box(1, new Vector3(side * 0.835f, r * 0.6f, 0), new Vector3(0.012f, r * 0.45f, 0.12f));
            return M.SaveMesh(mb.Build(name), name);
        }

        /// <summary>Усечённая пирамида: низ (центр, полуширины x/z) → верх на высоте height.</summary>
        static void Frustum(MeshBuilder mb, int sub, Vector3 bottom, Vector2 bottomHalf, Vector2 topHalf, float height)
        {
            float y0 = bottom.y, y1 = bottom.y + height, bx = bottomHalf.x, bz = bottomHalf.y, tx = topHalf.x, tz = topHalf.y;
            Vector3 c = new(bottom.x, 0f, bottom.z);
            Vector3 P(float x, float y, float z) => c + new Vector3(x, y, z);
            mb.Quad(sub, P(-bx, y0, -bz), P(-tx, y1, -tz), P(tx, y1, -tz), P(bx, y0, -bz));
            mb.Quad(sub, P(bx, y0, bz), P(tx, y1, tz), P(-tx, y1, tz), P(-bx, y0, bz));
            mb.Quad(sub, P(bx, y0, -bz), P(tx, y1, -tz), P(tx, y1, tz), P(bx, y0, bz));
            mb.Quad(sub, P(-bx, y0, bz), P(-tx, y1, tz), P(-tx, y1, -tz), P(-bx, y0, -bz));
        }

        // ---------- Мелочи: зерно, звук сцепки, светофор переезда ----------

        static GameObject GrainDrop()
        {
            var mb = new MeshBuilder();
            mb.Ellipsoid(0, Vector3.zero, new Vector3(0.07f, 0.1f, 0.07f), 3, 5);
            mb.Ellipsoid(0, new Vector3(0.06f, 0.05f, 0.02f), new Vector3(0.05f, 0.07f, 0.05f), 3, 5);
            mb.Ellipsoid(0, new Vector3(-0.04f, -0.06f, -0.03f), new Vector3(0.05f, 0.07f, 0.05f), 3, 5);
            var renderer = MeshObject("Зерно", null, M.SaveMesh(mb.Build("Rail_Grain_Drop"), "Rail_Grain_Drop"), new[] { Grain });
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            return renderer.gameObject;
        }

        static GameObject CouplerSound()
        {
            var go = new GameObject("Звук сцепки");
            var source = go.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = 8f;
            source.maxDistance = 260f;
            return go;
        }

        /// <summary>Переездный светофор: полосатая мачта, два красных огня (мигают попеременно) и бело-лунный над ними. Огни смотрят в −Z.</summary>
        public static GameObject CrossingSignal(out Renderer left, out Renderer right, out Renderer moon)
        {
            var mast = new MeshBuilder();
            for (int i = 0; i < 6; i++) mast.Cylinder(i % 2, new Vector3(0, i * 0.5f, 0), 0.08f, 0.5f, 8, default, false);
            mast.Box(1, new Vector3(0, 2.85f, 0.02f), new Vector3(1.05f, 0.5f, 0.08f));                // щит
            mast.Box(1, new Vector3(0, 3.3f, 0.02f), new Vector3(0.34f, 0.34f, 0.08f));
            mast.Box(0, new Vector3(0, 2.2f, -0.03f), new Vector3(0.9f, 0.18f, 0.04f));               // табличка
            var go = B.Assemble("Rail_Crossing_Signal", new[] { M.PaintedWhite, FrameDark }, mast, null, 0.1f, 0.01f);
            go.name = "Переездный светофор";
            var lens = new MeshBuilder();
            lens.Cylinder(0, Vector3.zero, 0.13f, 0.06f, 12, Quaternion.Euler(-90f, 0f, 0f));
            var lensMesh = M.SaveMesh(lens.Build("Rail_Signal_Lens"), "Rail_Signal_Lens");
            left = MeshObject("Огонь левый", go.transform, lensMesh, new[] { RedOff });
            left.transform.localPosition = new Vector3(-0.3f, 2.85f, -0.02f);
            right = MeshObject("Огонь правый", go.transform, lensMesh, new[] { RedOff });
            right.transform.localPosition = new Vector3(0.3f, 2.85f, -0.02f);
            moon = MeshObject("Огонь лунный", go.transform, lensMesh, new[] { MoonOff });
            moon.transform.localPosition = new Vector3(0, 3.3f, -0.02f);
            moon.transform.localScale = Vector3.one * 0.8f;
            foreach (var r in new[] { left, right, moon }) r.shadowCastingMode = ShadowCastingMode.Off;
            AddToLod0(go, left, right, moon);
            return go;
        }

        // ---------- Частицы ----------

        /// <summary>Дым из выхлопной трубы: мир-пространство, растущие и тающие клубы; интенсивность задаёт TrainService.</summary>
        static ParticleSystem Smoke(GameObject go)
        {
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.duration = 5f;
            main.loop = true;
            main.playOnAwake = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(3.5f, 5.5f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1.8f, 3f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.6f, 1.1f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.2f, 0.2f, 0.2f, 0.65f), new Color(0.36f, 0.35f, 0.34f, 0.5f));
            main.gravityModifier = -0.03f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 600;
            var emission = ps.emission;
            emission.rateOverTime = 3f;
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 10f;
            shape.radius = 0.12f;
            var velocity = ps.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.x = new ParticleSystem.MinMaxCurve(0f);
            velocity.y = new ParticleSystem.MinMaxCurve(0.3f);
            velocity.z = new ParticleSystem.MinMaxCurve(0f);
            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.5f, 1f, 3.2f));
            var color = ps.colorOverLifetime;
            color.enabled = true;
            color.color = FadeGradient(0.85f);
            SetupRenderer(ps, ParticleMaterial("Rail_Smoke", Color.white));
            return ps;
        }

        /// <summary>Пыль над люком хоппера при погрузке (эмиссию включает GrainLoader).</summary>
        public static ParticleSystem GrainDust(Transform parent)
        {
            var go = new GameObject("Пыль");
            go.transform.SetParent(parent, false);
            go.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.duration = 2f;
            main.loop = true;
            main.playOnAwake = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1f, 1.8f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.3f, 0.9f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.3f, 0.7f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.85f, 0.72f, 0.45f, 0.4f), new Color(0.75f, 0.62f, 0.4f, 0.3f));
            main.gravityModifier = -0.01f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 200;
            var emission = ps.emission;
            emission.rateOverTime = 0f;
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 60f;
            shape.radius = 0.35f;
            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.6f, 1f, 1.8f));
            var color = ps.colorOverLifetime;
            color.enabled = true;
            color.color = FadeGradient(0.6f);
            SetupRenderer(ps, ParticleMaterial("Rail_Dust", Color.white));
            return ps;
        }

        static ParticleSystem.MinMaxGradient FadeGradient(float peak)
        {
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(peak, 0.08f), new GradientAlphaKey(0f, 1f) });
            return new ParticleSystem.MinMaxGradient(g);
        }

        static void SetupRenderer(ParticleSystem ps, Material material)
        {
            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        /// <summary>Прозрачный материал частиц URP (Particles/Unlit, альфа-смешивание) с мягкой круглой текстурой.</summary>
        static Material ParticleMaterial(string name, Color tint)
        {
            string path = $"{M.MaterialsFolder}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(Shader.Find("Universal Render Pipeline/Particles/Unlit"));
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.SetTexture("_BaseMap", PuffTexture());
            mat.SetColor("_BaseColor", tint);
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

        /// <summary>Мягкий «клуб»: альфа = (1 − r²)² с лёгким шумом по краю.</summary>
        static Texture2D PuffTexture()
        {
            string path = $"{M.TexturesFolder}/Rail_Puff.asset";
            var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (existing != null) return existing;
            const int n = 64;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, true) { name = "Rail_Puff", wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color[n * n];
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = (x + 0.5f) / n * 2f - 1f, v = (y + 0.5f) / n * 2f - 1f;
                float r2 = u * u + v * v;
                float noise = 0.85f + 0.15f * Mathf.PerlinNoise(x * 0.15f, y * 0.15f);
                float a = Mathf.Clamp01(1f - r2);
                pixels[y * n + x] = new Color(1f, 1f, 1f, a * a * noise);
            }
            tex.SetPixels(pixels);
            tex.Apply(true);
            AssetDatabase.CreateAsset(tex, path);
            return tex;
        }

        // ---------- Помощники ----------

        internal static MeshRenderer MeshObject(string name, Transform parent, Mesh mesh, Material[] materials)
        {
            var go = new GameObject(name);
            if (parent != null) go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            return renderer;
        }

        /// <summary>Добавляет дочерние рендереры в LOD0, чтобы они пропадали вместе с объектом.</summary>
        static void AddToLod0(GameObject root, params Renderer[] extra)
        {
            var group = root.GetComponent<LODGroup>();
            if (group == null) return;
            var lods = group.GetLODs();
            var list = new List<Renderer>(lods[0].renderers);
            list.AddRange(extra);
            lods[0].renderers = list.ToArray();
            group.SetLODs(lods);
            group.RecalculateBounds();
        }
    }
}
