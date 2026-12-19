using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using static Village.EditorTools.World.VehicleFactory;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Процедурная полевая техника в реальных размерах (метры): навесные орудия (плуг, культиватор, дисковая борона,
    /// сеялка, опрыскиватель), тракторный прицеп 2ПТС-4 и комбайн СК-5 «Нива», а также меш пучка колосовых.
    /// Соглашения орудий: корень на земле (y = 0) ровно под точкой сцепки, маркер «HitchPoint» = (0, h, 0),
    /// орудие уходит назад (−Z); «WorkPoint» — центр рабочей линии на земле. Визуал — «Body» с LODGroup,
    /// подвижные части — отдельные дочерние объекты. Коллайдеры навесных орудий — только рама (низ ≥ 0,3 м),
    /// рабочие органы — визуал. Частицы созданы с выключенной эмиссией: её включает runtime.
    /// Возвращается несохранённый объект сцены: компоненты поведения, Rigidbody и префаб — у вызывающего кода.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class FieldMachineFactory
    {
        static Material GrainMat => M.Plain("Field_Grain", new Color(0.86f, 0.7f, 0.33f), 0.15f);

        // ---------- Общие детали ----------

        /// <summary>Добавляет рендереры в один уровень LODGroup (в отличие от AddToLods — во все).</summary>
        static void AddToLod(GameObject body, int level, params Renderer[] extra)
        {
            var group = body.GetComponent<LODGroup>();
            var lods = group.GetLODs();
            var list = new List<Renderer>(lods[level].renderers);
            list.AddRange(extra);
            lods[level].renderers = list.ToArray();
            group.SetLODs(lods);
            group.RecalculateBounds();
        }

        static void ImplementMarkers(Transform root, float h, Vector3 work)
        {
            Marker(root, "HitchPoint", new Vector3(0f, h, 0f));
            Marker(root, "WorkPoint", work);
        }

        /// <summary>
        /// Навесное устройство орудия: пальцы нижних тяг (±half, h, 0), стойка-треугольник до пальца верхней тяги
        /// (0, h + rise, −0,05) и раскосы к переднему брусу рамы (frameY, frameZ).
        /// </summary>
        static void HitchTower(MeshBuilder mb, float h, float half, float rise, float frameY, float frameZ)
        {
            var apex = new Vector3(0f, h + rise, -0.05f);
            for (int side = -1; side <= 1; side += 2)
            {
                var pin = new Vector3(side * half, h, 0f);
                Rod(mb, Steel, pin + Vector3.left * 0.1f, pin + Vector3.right * 0.1f, 0.025f, 6);
                Box(mb, Paint, pin + new Vector3(-side * 0.07f, 0f, -0.04f), new Vector3(0.02f, 0.14f, 0.16f));
                Beam(mb, Paint, pin + new Vector3(-side * 0.07f, 0f, -0.06f), new Vector3(side * (half - 0.05f), frameY, frameZ), 0.06f, 0.06f);
                Beam(mb, Paint, apex, new Vector3(side * half * 0.75f, frameY, frameZ), 0.06f, 0.06f);
            }
            Box(mb, Paint, apex, new Vector3(0.14f, 0.1f, 0.1f));
            Rod(mb, Steel, apex + Vector3.left * 0.09f, apex + Vector3.right * 0.09f, 0.02f, 6);
            Beam(mb, Paint, apex, new Vector3(0f, frameY, frameZ - 0.45f), 0.06f, 0.06f);
        }

        /// <summary>Грубое навесное устройство для LOD1.</summary>
        static void HitchTowerLod(MeshBuilder mb, float h, float half, float rise, float frameY, float frameZ)
        {
            var apex = new Vector3(0f, h + rise, -0.05f);
            for (int side = -1; side <= 1; side += 2)
            {
                Beam(mb, Paint, new Vector3(side * half, h, 0f), new Vector3(side * half, frameY, frameZ), 0.08f, 0.08f);
                Beam(mb, Paint, apex, new Vector3(side * half * 0.75f, frameY, frameZ), 0.08f, 0.08f);
            }
        }

        /// <summary>Пыль за орудием: DustFx (бурые клубы, ширина width) прямо под корнем в точке localPosition.</summary>
        static ParticleSystem WorkDust(Transform root, Vector3 localPosition, float width)
        {
            var ps = DustFx(root, width);
            ps.transform.localPosition = localPosition;
            return ps;
        }

        /// <summary>Колесо-диск в общем меше (ось X, центр center): шина и обод.</summary>
        static void StaticWheel(MeshBuilder mb, Vector3 center, float r, float w, int segments = 14)
        {
            mb.Cylinder(Tire, center + Vector3.left * (w * 0.5f), r, w, segments, AxisX);
            mb.Cylinder(Rim, center + Vector3.left * (w * 0.5f + 0.01f), r * 0.6f, w + 0.02f, 10, AxisX);
            mb.Cylinder(Steel, center + Vector3.left * (w * 0.5f + 0.04f), r * 0.15f, w + 0.08f, 6, AxisX);
        }

        /// <summary>
        /// Горка сыпучего груза: вертикальные стенки sx × sz высотой wallH, сверху «вальма» с коньком длиной ridgeLen
        /// на высоте topH. Основание (пивот) — y = 0 в центре; дна нет.
        /// </summary>
        static Mesh HeapMesh(string meshName, float sx, float sz, float wallH, float topH, float ridgeLen, out Material[] materials)
        {
            var mb = new MeshBuilder();
            float hx = sx * 0.5f, hz = sz * 0.5f, rl = ridgeLen * 0.5f;
            var inside = new Vector3(0f, wallH * 0.5f, 0f);
            Vector3[] b = { new(-hx, 0f, -hz), new(hx, 0f, -hz), new(hx, 0f, hz), new(-hx, 0f, hz) };
            var t = new Vector3[4];
            for (int i = 0; i < 4; i++) t[i] = b[i] + Vector3.up * wallH;
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4;
                QuadOut(mb, 0, b[i], t[i], t[j], b[j], inside);
            }
            Vector3 r0 = new(0f, topH, -rl), r1 = new(0f, topH, rl);
            QuadOut(mb, 0, t[0], t[3], r1, r0, inside);
            QuadOut(mb, 0, t[1], r0, r1, t[2], inside);
            TriOut(mb, 0, t[0], r0, t[1], inside);
            TriOut(mb, 0, t[2], r1, t[3], inside);
            return M.SaveMesh(mb.BuildCompact(meshName, new[] { GrainMat }, out materials), meshName);
        }

        // ---------- 1. Плуг ----------

        /// <summary>
        /// Навесной плуг ПЛН (МТЗ: 4 × 0,35 м, К-700: 8 × 0,35 м с scale ≈ 1,3). Меш строит VehicleFactory.Plough
        /// (дочерний «Plough» с пивотом в точке сцепки, внутри — частицы «ClodsFx»); корпуса стоят уступом
        /// step = 1,7·spacing. HitchPoint = (0; 0,6·scale; 0), ширина захвата bodies·spacing, WorkPoint — середина линии лемехов.
        /// </summary>
        public static GameObject MountedPlough(string name, int bodies, float spacing, float scale)
        {
            float s = scale, h = 0.6f * s, step = 1.7f * spacing;
            var palette = Palette(M.Plain("Vehicle_Plough_Blue", new Color(0.18f, 0.3f, 0.52f), 0.35f), FrameMat, RimLight);
            var root = new GameObject(name);

            // Геометрия VehicleFactory.Plough (в координатах корня: земля y = 0).
            float frameY = 0.75f * s, x0 = -(bodies - 1) * spacing * 0.5f, z0 = -0.5f * s;
            Vector3 BodyAt(int i) => new(x0 + i * spacing, frameY, z0 - i * step);
            Vector3 first = BodyAt(0), last = BodyAt(bodies - 1);
            float zMid = z0 - (bodies - 1) * 0.5f * step;

            // LOD0 тела — мелочи поверх меша плуга: стояночная опора под балкой и светоотражающий щиток.
            var mb = new MeshBuilder();
            var standTop = Vector3.Lerp(first, last, 0.5f) + new Vector3(0.25f * s, 0f, 0f);
            Rod(mb, Frame, standTop, new Vector3(standTop.x, 0.05f, standTop.z), 0.025f * s, 6);
            Box(mb, Frame, new Vector3(standTop.x, 0.02f, standTop.z), new Vector3(0.16f, 0.04f, 0.16f));
            Box(mb, Warn, last + new Vector3(0.1f * s, 0.12f * s, -0.45f * s), new Vector3(0.3f * s, 0.2f * s, 0.02f));
            Box(mb, Tail, last + new Vector3(0.1f * s, 0.12f * s, -0.462f * s), new Vector3(0.08f, 0.06f, 0.01f));

            // LOD1: балка, навеска, корпуса — плашками.
            var lod1 = new MeshBuilder();
            Vector3 dir = (last - first) / Mathf.Max(1, bodies - 1);
            Beam(lod1, Paint, first - dir * 0.5f, last + dir * 0.4f, 0.14f * s, 0.14f * s);
            HitchTowerLod(lod1, h, 0.36f * s, 0.55f * s, frameY, -0.3f * s);
            for (int i = 0; i < bodies; i++)
            {
                var b = BodyAt(i);
                Box(lod1, Steel, new Vector3(b.x + 0.05f * s, 0.22f * s, b.z), new Vector3(spacing, 0.42f * s, 0.06f * s), Quaternion.Euler(0f, 45f, 0f));
                Box(lod1, Paint, new Vector3(b.x, (frameY + 0.4f * s) * 0.5f, b.z), new Vector3(0.08f * s, frameY - 0.4f * s, 0.12f * s));
            }

            var body = Body(root.transform, $"Field_{name}", palette, mb, lod1, 0.15f, 0.01f);
            Plough(root.transform, $"Field_{name}_Plough", new Vector3(0f, h, 0f), bodies, spacing, step, s, out var plough);
            AddToLod(body, 0, plough);

            ImplementMarkers(root.transform, h, new Vector3(0f, 0f, zMid + 0.2f * s));
            // Рама (низ 0,62·scale) и навесная стойка (низ = h).
            float xMin = x0 - spacing * 0.9f - 0.12f * s, xMax = last.x + spacing * 0.6f;
            float zMax = -0.1f * s, zMin = last.z - 0.35f * s;
            BuildingFactory.AddBox(root, new Vector3((xMin + xMax) * 0.5f, 0.76f * s, (zMax + zMin) * 0.5f),
                new Vector3(xMax - xMin, 0.28f * s, zMax - zMin));
            BuildingFactory.AddBox(root, new Vector3(0f, h + 0.275f * s, -0.15f * s), new Vector3(0.72f * s + 0.3f, 0.55f * s, 0.35f * s));
            return root;
        }

        // ---------- 2. Культиватор ----------

        /// <summary>
        /// Навесной культиватор КПС-4 (захват 4 м): рама из трёх брусьев, 13 S-образных пружинных стоек со стрельчатыми
        /// лапами 0,26 м в шахматном порядке (3 ряда), сзади пружинная борона, спереди два опорных колеса R 0,3.
        /// HitchPoint (0; 0,6; 0), WorkPoint (0; 0; −0,95), частицы «DustFx» сзади по ширине.
        /// </summary>
        public static GameObject Cultivator(string name, float width)
        {
            const float h = 0.6f, half = 0.36f, frameY = 0.72f, harrowY = 0.55f, harrowZ = -1.85f, wheelR = 0.3f;
            float hw = width * 0.5f;
            float[] rowZ = { -0.45f, -0.95f, -1.45f };
            var palette = Palette(M.Plain("Field_Implement_Green", new Color(0.24f, 0.42f, 0.2f), 0.35f),
                M.Plain("Field_Implement_Orange", new Color(0.88f, 0.42f, 0.1f), 0.4f), RimLight);
            var root = new GameObject(name);

            var mb = new MeshBuilder();
            HitchTower(mb, h, half, 0.55f, frameY, rowZ[0]);
            // Рама: три поперечных бруса и продольные связи.
            foreach (float z in rowZ)
                Box(mb, Paint, new Vector3(0f, frameY, z), new Vector3(width, 0.1f, 0.1f));
            foreach (float x in new[] { -hw + 0.05f, -0.6f, 0.6f, hw - 0.05f })
                Box(mb, Paint, new Vector3(x, frameY + 0.08f, (rowZ[0] + rowZ[2]) * 0.5f), new Vector3(0.08f, 0.06f, rowZ[0] - rowZ[2] + 0.15f));

            // S-образные стойки с лапами: шаг по ширине pitch, ряд = i mod 3.
            int n = Mathf.Max(3, Mathf.RoundToInt(width / 0.3f));
            float pitch = width / n;
            for (int i = 0; i < n; i++)
            {
                float x = -hw + pitch * (i + 0.5f), z = rowZ[i % 3];
                Box(mb, Frame, new Vector3(x, frameY - 0.02f, z), new Vector3(0.07f, 0.1f, 0.15f));
                Vector3[] p =
                {
                    new(x, frameY - 0.05f, z), new(x, 0.5f, z - 0.14f), new(x, 0.3f, z - 0.1f), new(x, 0.14f, z + 0.02f), new(x, 0.04f, z + 0.14f),
                };
                for (int k = 0; k + 1 < p.Length; k++)
                    Beam(mb, Steel, p[k], p[k + 1], 0.045f, 0.014f);
                // Стрельчатая лапа: два крыла, концы отведены назад на 30°.
                for (int side = -1; side <= 1; side += 2)
                    Box(mb, Steel, new Vector3(x + side * 0.065f, 0.025f, z + 0.14f), new Vector3(0.15f, 0.012f, 0.05f), Quaternion.Euler(0f, side * 30f, 0f));
                Box(mb, Steel, new Vector3(x, 0.03f, z + 0.19f), new Vector3(0.04f, 0.02f, 0.06f));
            }

            // Опорные колёса впереди рамы с винтом регулировки глубины.
            for (int side = -1; side <= 1; side += 2)
            {
                float x = side * (hw - 0.3f);
                var axle = new Vector3(x, wheelR, 0.05f);
                StaticWheel(mb, axle, wheelR, 0.14f);
                Beam(mb, Paint, axle + Vector3.right * (side * 0.12f), new Vector3(x + side * 0.12f, frameY + 0.1f, 0.05f), 0.06f, 0.06f);
                Beam(mb, Paint, new Vector3(x + side * 0.12f, frameY + 0.1f, 0.05f), new Vector3(x + side * 0.12f, frameY, rowZ[0]), 0.06f, 0.06f);
                Rod(mb, Steel, new Vector3(x + side * 0.12f, frameY + 0.1f, 0.05f), new Vector3(x + side * 0.12f, frameY + 0.32f, 0.05f), 0.02f, 6);
                Box(mb, Accent, new Vector3(x + side * 0.12f, frameY + 0.34f, 0.05f), new Vector3(0.14f, 0.03f, 0.03f));
            }

            // Пружинная борона: брус на тягах за последним рядом, зубья-пружины с витком у бруса.
            Box(mb, Frame, new Vector3(0f, harrowY, harrowZ), new Vector3(width, 0.06f, 0.06f));
            foreach (float x in new[] { -hw + 0.3f, 0f, hw - 0.3f })
                Beam(mb, Frame, new Vector3(x, frameY, rowZ[2]), new Vector3(x, harrowY, harrowZ), 0.04f, 0.04f);
            int m = Mathf.Max(4, Mathf.RoundToInt(width / 0.15f));
            for (int j = 0; j < m; j++)
            {
                float x = -hw + width * (j + 0.5f) / m;
                mb.Cylinder(Steel, new Vector3(x - 0.03f, harrowY - 0.03f, harrowZ - 0.04f), 0.03f, 0.06f, 6, AxisX, false);
                Rod(mb, Steel, new Vector3(x, harrowY - 0.03f, harrowZ - 0.04f), new Vector3(x, 0.02f, harrowZ - 0.22f), 0.008f, 4);
            }

            var lod1 = new MeshBuilder();
            HitchTowerLod(lod1, h, half, 0.55f, frameY, rowZ[0]);
            foreach (float z in rowZ)
            {
                Box(lod1, Paint, new Vector3(0f, frameY, z), new Vector3(width, 0.1f, 0.1f));
                Box(lod1, Steel, new Vector3(0f, 0.34f, z - 0.02f), new Vector3(width, 0.62f, 0.03f));
            }
            Box(lod1, Frame, new Vector3(0f, 0.28f, harrowZ - 0.12f), new Vector3(width, 0.5f, 0.03f), Quaternion.Euler(-25f, 0f, 0f));
            for (int side = -1; side <= 1; side += 2)
                Box(lod1, Tire, new Vector3(side * (hw - 0.3f), wheelR, 0.05f), new Vector3(0.14f, 2f * wheelR, 2f * wheelR));

            var body = Body(root.transform, $"Field_{name}", palette, mb, lod1, 0.15f, 0.01f);
            ImplementMarkers(root.transform, h, new Vector3(0f, 0f, rowZ[1]));
            WorkDust(root.transform, new Vector3(0f, 0.05f, -2.1f), width);
            // Рама с бороной (y 0,5…0,85) и навесная стойка (низ 0,6).
            BuildingFactory.AddBox(root, new Vector3(0f, 0.675f, -1.125f), new Vector3(width + 0.1f, 0.35f, 1.55f));
            BuildingFactory.AddBox(root, new Vector3(0f, h + 0.275f, -0.2f), new Vector3(0.9f, 0.55f, 0.4f));
            return root;
        }

        // ---------- 3. Дисковая борона ----------

        /// <summary>
        /// Навесная дисковая борона БДМ-6 (захват 6 м) для К-700: рама, четыре батареи дисков Ø 0,56 м с шагом 0,225 м
        /// по X-схеме (передние батареи — концами назад, задние — концами вперёд, угол атаки 12°), сзади
        /// двухсекционный трубчатый каток R 0,2. HitchPoint (0; 0,7; 0), WorkPoint (0; 0; −1,5), «DustFx».
        /// </summary>
        public static GameObject DiscHarrow(string name, float width)
        {
            const float h = 0.7f, half = 0.47f, rise = 0.715f, frameY = 0.95f, frontZ = -0.45f, rearZ = -2.55f;
            const float discR = 0.28f, discY = 0.24f, angle = 12f, rollerR = 0.2f, rollerZ = -3.0f;
            float hw = width * 0.5f, battery = hw - 0.3f;
            var palette = Palette(M.Plain("Field_Implement_Red", new Color(0.7f, 0.16f, 0.1f), 0.35f),
                M.Plain("Field_Implement_Orange", new Color(0.88f, 0.42f, 0.1f), 0.4f), RimLight);
            var root = new GameObject(name);

            var mb = new MeshBuilder();
            var lod1 = new MeshBuilder();
            HitchTower(mb, h, half, rise, frameY, frontZ);
            HitchTowerLod(lod1, h, half, rise, frameY, frontZ);
            foreach (var builder in new[] { mb, lod1 })
            {
                Box(builder, Paint, new Vector3(0f, frameY, frontZ), new Vector3(width, 0.14f, 0.14f));
                Box(builder, Paint, new Vector3(0f, frameY, rearZ), new Vector3(width, 0.14f, 0.14f));
                foreach (float x in new[] { -hw + 0.07f, -hw * 0.5f, 0f, hw * 0.5f, hw - 0.07f })
                    Box(builder, Paint, new Vector3(x, frameY + 0.1f, (frontZ + rearZ) * 0.5f), new Vector3(0.1f, 0.08f, rearZ - frontZ + 0.2f));
            }

            // Батареи: ось вдоль u, над ней брус батареи на трёх стойках-подшипниках.
            int n = Mathf.Max(4, Mathf.RoundToInt(battery / 0.225f));
            foreach (var (z, front) in new[] { (-0.9f, true), (-2.1f, false) })
            for (int side = -1; side <= 1; side += 2)
            {
                var rot = Quaternion.Euler(0f, (front ? side : -side) * angle, 0f);
                Vector3 u = rot * Vector3.right, center = new(side * hw * 0.5f, discY, z);
                Rod(mb, Steel, center - u * (battery * 0.5f + 0.05f), center + u * (battery * 0.5f + 0.05f), 0.03f, 6);
                var discRot = Quaternion.FromToRotation(Vector3.up, u);
                for (int k = 0; k < n; k++)
                {
                    var c = center + u * (-battery * 0.5f + battery * (k + 0.5f) / n);
                    mb.Cylinder(Steel, c - u * 0.005f, discR, 0.01f, 14, discRot);
                    mb.Cylinder(Frame, c - u * 0.03f, 0.07f, 0.06f, 6, discRot);
                }
                Vector3 beamC = center + Vector3.up * (0.62f - discY);
                Beam(mb, Paint, beamC - u * battery * 0.5f, beamC + u * battery * 0.5f, 0.1f, 0.1f);
                foreach (float t in new[] { -0.42f, 0f, 0.42f })
                {
                    var p = center + u * (battery * t);
                    Box(mb, Frame, p, new Vector3(0.12f, 0.12f, 0.12f), rot);
                    Beam(mb, Paint, p + Vector3.up * 0.06f, new Vector3(p.x, frameY - 0.07f, p.z), 0.06f, 0.1f);
                }
                Box(lod1, Steel, center + Vector3.up * 0.04f, new Vector3(battery, 2f * discR, 0.3f), rot);
                Beam(lod1, Paint, beamC - u * battery * 0.5f, beamC + u * battery * 0.5f, 0.1f, 0.1f);
            }

            // Каток: две секции-«клетки» (торцевые диски, вал, 8 прутков) на рычагах от заднего бруса.
            for (int side = -1; side <= 1; side += 2)
            {
                float xa = side * 0.05f, xb = side * (hw - 0.05f), cx = (xa + xb) * 0.5f, len = Mathf.Abs(xb - xa);
                var axis = new Vector3(cx, rollerR, rollerZ);
                Rod(mb, Steel, new Vector3(xa, rollerR, rollerZ), new Vector3(xb, rollerR, rollerZ), 0.03f, 6);
                foreach (float x in new[] { xa, cx, xb })
                    mb.Cylinder(Frame, new Vector3(x - 0.01f, rollerR, rollerZ), rollerR, 0.02f, 12, AxisX);
                for (int k = 0; k < 8; k++)
                {
                    var q = Quaternion.AngleAxis(45f * k + 22.5f * side, Vector3.right);
                    Box(mb, Steel, axis + q * new Vector3(0f, rollerR - 0.015f, 0f), new Vector3(len, 0.03f, 0.03f), q);
                }
                foreach (float x in new[] { xa + side * 0.1f, xb - side * 0.1f })
                {
                    Beam(mb, Paint, new Vector3(x, frameY, rearZ), new Vector3(x, rollerR + 0.05f, rollerZ), 0.06f, 0.06f);
                    Box(mb, Frame, new Vector3(x, rollerR, rollerZ), new Vector3(0.08f, 0.14f, 0.14f));
                }
                lod1.Cylinder(Frame, new Vector3(Mathf.Min(xa, xb), rollerR, rollerZ), rollerR, len, 6, AxisX);
            }

            var body = Body(root.transform, $"Field_{name}", palette, mb, lod1, 0.15f, 0.01f);
            ImplementMarkers(root.transform, h, new Vector3(0f, 0f, -1.5f));
            WorkDust(root.transform, new Vector3(0f, 0.05f, -3.3f), width);
            // Рама (y 0,8…1,1) и навесная стойка (низ 0,7); батареи и каток — визуал.
            BuildingFactory.AddBox(root, new Vector3(0f, 0.95f, -1.5f), new Vector3(width + 0.1f, 0.3f, 2.3f));
            BuildingFactory.AddBox(root, new Vector3(0f, h + 0.36f, -0.2f), new Vector3(1.15f, 0.72f, 0.4f));
            return root;
        }

        // ---------- 4. Сеялка ----------

        /// <summary>
        /// Навесная зерновая сеялка СПУ-4 (захват 4 м, 32 ряда через 0,125 м): бункер-короб с крышкой, высевающие
        /// аппараты, семяпроводы, дисковые сошники R 0,17 в два ряда, загортачи, два опорно-приводных колеса R 0,35
        /// снаружи рамы, маркеры-диски на штангах: левый опущен (след на 1,6 м левее края), правый поднят.
        /// HitchPoint (0; 0,6; 0), WorkPoint (0; 0; −1,15), «DustFx».
        /// </summary>
        public static GameObject Seeder(string name, float width)
        {
            const float h = 0.6f, half = 0.36f, frameY = 0.7f, frontZ = -0.4f, rearZ = -1.4f, hopperZ = -0.9f, wheelR = 0.35f;
            const float coulterR = 0.17f, coulterY = 0.16f, harrowY = 0.35f, harrowZ = -1.6f;
            float hw = width * 0.5f;
            var palette = Palette(M.Plain("Field_Implement_Green", new Color(0.24f, 0.42f, 0.2f), 0.35f),
                M.Plain("Field_Seeder_Hopper", new Color(0.86f, 0.74f, 0.18f), 0.4f), RimLight);
            var root = new GameObject(name);

            var mb = new MeshBuilder();
            HitchTower(mb, h, half, 0.55f, frameY, frontZ);
            // Рама: передний брус шире (несёт колёса), задний, продольные связи.
            Box(mb, Paint, new Vector3(0f, frameY, frontZ), new Vector3(width + 0.3f, 0.1f, 0.1f));
            Box(mb, Paint, new Vector3(0f, frameY, rearZ), new Vector3(width, 0.1f, 0.1f));
            foreach (float x in new[] { -hw + 0.05f, -0.6f, 0.6f, hw - 0.05f })
                Box(mb, Paint, new Vector3(x, frameY, (frontZ + rearZ) * 0.5f), new Vector3(0.08f, 0.08f, rearZ - frontZ));
            // Бункер на стойках: нижняя суженная часть, короб, крышка с ручками, высевающие аппараты под ним.
            foreach (float x in new[] { -hw + 0.2f, -0.6f, 0.6f, hw - 0.2f })
            foreach (float z in new[] { hopperZ + 0.3f, hopperZ - 0.3f })
                Box(mb, Frame, new Vector3(x, 0.83f, z), new Vector3(0.05f, 0.18f, 0.05f));
            Box(mb, Paint2, new Vector3(0f, 1.0f, hopperZ), new Vector3(width - 0.2f, 0.2f, 0.45f));
            Box(mb, Paint2, new Vector3(0f, 1.35f, hopperZ), new Vector3(width - 0.2f, 0.5f, 0.8f));
            Box(mb, Paint, new Vector3(0f, 1.625f, hopperZ + 0.02f), new Vector3(width - 0.14f, 0.05f, 0.86f));
            foreach (float x in new[] { -hw * 0.6f, 0f, hw * 0.6f })
                Box(mb, Steel, new Vector3(x, 1.6f, hopperZ + 0.46f), new Vector3(0.16f, 0.03f, 0.04f));
            Box(mb, Frame, new Vector3(0f, 0.85f, hopperZ), new Vector3(width - 0.3f, 0.1f, 0.3f));
            Box(mb, Warn, new Vector3(hw - 0.5f, 1.35f, hopperZ + 0.401f), new Vector3(0.4f, 0.15f, 0.01f));

            // Сошники: поводок от переднего бруса, диск, семяпровод от аппарата; чётные — передний ряд.
            int n = Mathf.Max(4, Mathf.RoundToInt(width / 0.125f));
            float pitch = width / n;
            for (int i = 0; i < n; i++)
            {
                float x = -hw + pitch * (i + 0.5f), z = i % 2 == 0 ? -1.0f : -1.3f;
                Beam(mb, Frame, new Vector3(x, frameY - 0.04f, frontZ - 0.02f), new Vector3(x, coulterY + 0.04f, z), 0.03f, 0.03f);
                mb.Cylinder(Steel, new Vector3(x - 0.015f, coulterY, z), coulterR, 0.03f, 10, AxisX);
                Rod(mb, Tire, new Vector3(x, 0.8f, hopperZ), new Vector3(x, 0.32f, z - 0.06f), 0.015f, 4);
                // Загортач — наклонный пруток за сошником.
                Rod(mb, Steel, new Vector3(x, harrowY - 0.01f, harrowZ), new Vector3(x, 0.03f, harrowZ - 0.18f), 0.008f, 4);
            }
            Box(mb, Frame, new Vector3(0f, harrowY, harrowZ), new Vector3(width, 0.05f, 0.05f));
            foreach (float x in new[] { -hw + 0.3f, 0f, hw - 0.3f })
                Beam(mb, Frame, new Vector3(x, frameY, rearZ), new Vector3(x, harrowY, harrowZ), 0.04f, 0.04f);

            // Опорно-приводные колёса снаружи рамы и цепной привод к валу аппаратов.
            for (int side = -1; side <= 1; side += 2)
            {
                float x = side * (hw + 0.14f);
                var axle = new Vector3(x, wheelR, -0.85f);
                StaticWheel(mb, axle, wheelR, 0.14f, 16);
                Beam(mb, Paint, new Vector3(side * (hw + 0.05f), frameY, frontZ), new Vector3(side * (hw + 0.05f), wheelR, -0.85f), 0.06f, 0.06f);
                Rod(mb, Steel, new Vector3(side * (hw + 0.05f), wheelR, -0.85f), axle, 0.025f, 6);
                Beam(mb, Frame, new Vector3(side * (hw - 0.02f), wheelR, -0.85f), new Vector3(side * (hw - 0.12f), 0.85f, hopperZ), 0.03f, 0.1f);
            }

            // Маркеры: левая штанга опущена (диск на земле), правая поднята вверх.
            float markerOut = hw + 1.6f;
            var pivotL = new Vector3(-(hw + 0.05f), 0.75f, frontZ - 0.05f);
            var midL = new Vector3(-(hw + 0.85f), 0.62f, frontZ - 0.1f);
            var endL = new Vector3(-markerOut, coulterR + 0.08f, frontZ - 0.15f);
            Rod(mb, Paint, pivotL, midL, 0.03f, 6);
            Rod(mb, Paint, midL, endL, 0.025f, 6);
            Box(mb, Frame, midL, new Vector3(0.08f, 0.08f, 0.08f));
            mb.Cylinder(Steel, endL + new Vector3(0f, -0.08f, 0f), 0.2f, 0.02f, 12, Quaternion.Euler(0f, 20f, 0f) * AxisX);
            var pivotR = new Vector3(hw + 0.05f, 0.75f, frontZ - 0.05f);
            var endR = new Vector3(hw + 0.3f, 2.1f, frontZ - 0.05f);
            Rod(mb, Paint, pivotR, endR, 0.03f, 6);
            mb.Cylinder(Steel, endR + new Vector3(-0.01f, 0.1f, 0f), 0.2f, 0.02f, 12, AxisX);

            var lod1 = new MeshBuilder();
            HitchTowerLod(lod1, h, half, 0.55f, frameY, frontZ);
            Box(lod1, Paint, new Vector3(0f, frameY, frontZ), new Vector3(width + 0.3f, 0.1f, 0.1f));
            Box(lod1, Paint, new Vector3(0f, frameY, rearZ), new Vector3(width, 0.1f, 0.1f));
            Box(lod1, Paint2, new Vector3(0f, 1.2f, hopperZ), new Vector3(width - 0.2f, 0.85f, 0.8f));
            Box(lod1, Paint, new Vector3(0f, 1.625f, hopperZ), new Vector3(width - 0.14f, 0.05f, 0.86f));
            Box(lod1, Steel, new Vector3(0f, coulterY, -1.15f), new Vector3(width, 2f * coulterR, 0.4f));
            Beam(lod1, Paint, pivotL, endL, 0.05f, 0.05f);
            Beam(lod1, Paint, pivotR, endR, 0.05f, 0.05f);
            for (int side = -1; side <= 1; side += 2)
                Box(lod1, Tire, new Vector3(side * (hw + 0.14f), wheelR, -0.85f), new Vector3(0.14f, 2f * wheelR, 2f * wheelR));

            var body = Body(root.transform, $"Field_{name}", palette, mb, lod1, 0.15f, 0.01f);
            ImplementMarkers(root.transform, h, new Vector3(0f, 0f, -1.15f));
            WorkDust(root.transform, new Vector3(0f, 0.05f, -1.95f), width);
            // Рама (y 0,55…0,85), бункер (0,95…1,65), навесная стойка (низ 0,6); сошники и колёса — визуал.
            BuildingFactory.AddBox(root, new Vector3(0f, 0.7f, -0.9f), new Vector3(width + 0.4f, 0.3f, 1.2f));
            BuildingFactory.AddBox(root, new Vector3(0f, 1.3f, hopperZ), new Vector3(width - 0.15f, 0.7f, 0.9f));
            BuildingFactory.AddBox(root, new Vector3(0f, h + 0.275f, -0.2f), new Vector3(0.9f, 0.55f, 0.4f));
            return root;
        }

        // ---------- 5. Опрыскиватель ----------

        /// <summary>
        /// Навесной опрыскиватель ОН-600: белый бак 600 л на раме, насос с валом отбора мощности, центральная секция
        /// штанги 2 м и два крыла «Boom_L»/«Boom_R» (пивоты у рамы, ±1 м по X, высота 0,75, z −1,4). В построенной позе
        /// крылья разложены поперёк; сложенная поза — Boom_L Euler(0, −90, 0), Boom_R Euler(0, 90, 0): крылья ложатся
        /// назад (−Z). Форсунки через 0,5 м. Частицы «SprayFx_L/R» на крыльях, «SprayFx_C» по центру.
        /// HitchPoint (0; 0,6; 0), WorkPoint (0; 0; −1,4).
        /// </summary>
        public static GameObject Sprayer(string name, float boomWidth)
        {
            const float h = 0.6f, half = 0.36f, frameY = 0.55f, frontZ = -0.3f, tankZ = -0.78f, boomY = 0.75f, boomZ = -1.4f, hinge = 1.0f;
            float wing = Mathf.Max(1f, boomWidth * 0.5f - hinge);
            var palette = Palette(M.Plain("Field_Sprayer_Blue", new Color(0.16f, 0.3f, 0.55f), 0.4f),
                M.Plain("Field_Sprayer_Tank", new Color(0.93f, 0.93f, 0.9f), 0.5f), RimLight,
                null, M.Plain("Field_Implement_Orange", new Color(0.88f, 0.42f, 0.1f), 0.4f));
            var root = new GameObject(name);

            var mb = new MeshBuilder();
            HitchTower(mb, h, half, 0.55f, frameY, frontZ);
            // Рама-ложемент бака.
            foreach (float x in new[] { -0.5f, 0.5f })
                Box(mb, Paint, new Vector3(x, frameY, (frontZ + boomZ) * 0.5f), new Vector3(0.08f, 0.08f, frontZ - boomZ));
            foreach (float z in new[] { frontZ, -1.25f })
                Box(mb, Paint, new Vector3(0f, frameY, z), new Vector3(1.2f, 0.08f, 0.08f));
            foreach (float x in new[] { -0.55f, 0.55f })
            foreach (float z in new[] { -0.4f, -1.16f })
                Box(mb, Paint, new Vector3(x, 0.75f, z), new Vector3(0.06f, 0.42f, 0.06f));
            // Бак: короб со скруглённым верхом, горловина, хомуты, указатель уровня.
            Box(mb, Paint2, new Vector3(0f, 1.12f, tankZ), new Vector3(1.1f, 0.75f, 0.85f));
            Box(mb, Paint2, new Vector3(0f, 1.52f, tankZ), new Vector3(1.0f, 0.06f, 0.75f));
            mb.Cylinder(Warn, new Vector3(0f, 1.55f, tankZ + 0.1f), 0.15f, 0.07f, 12);
            foreach (float z in new[] { tankZ + 0.25f, tankZ - 0.25f })
                Box(mb, Frame, new Vector3(0f, 1.12f, z), new Vector3(1.13f, 0.77f, 0.04f));
            Box(mb, Frame, new Vector3(0.35f, 1.1f, tankZ + 0.43f), new Vector3(0.03f, 0.6f, 0.01f));
            // Насос под навеской, вал к ВОМ трактора, шланги к баку и к штанге, распределитель.
            mb.Cylinder(Accent, new Vector3(0f, 0.4f, -0.42f), 0.1f, 0.2f, 10, AxisZ);
            Rod(mb, Steel, new Vector3(0f, 0.4f, -0.22f), new Vector3(0f, 0.45f, 0.25f), 0.03f, 6);
            Rod(mb, Tire, new Vector3(0.08f, 0.45f, -0.5f), new Vector3(0.2f, 0.75f, tankZ), 0.02f, 4);
            Rod(mb, Tire, new Vector3(-0.08f, 0.45f, -0.5f), new Vector3(0f, boomY + 0.15f, boomZ + 0.1f), 0.02f, 4);
            Box(mb, Accent, new Vector3(-0.4f, 0.75f, -0.28f), new Vector3(0.2f, 0.15f, 0.12f));
            // Подъёмная рамка и центральная секция штанги с шарнирами крыльев и форсунками.
            foreach (float x in new[] { -0.5f, 0.5f })
                Box(mb, Paint, new Vector3(x, 0.9f, -1.3f), new Vector3(0.07f, 0.7f, 0.07f));
            Box(mb, Paint, new Vector3(0f, 1.22f, -1.3f), new Vector3(1.07f, 0.07f, 0.07f));
            Box(mb, Paint, new Vector3(0f, boomY, boomZ), new Vector3(2f * hinge, 0.08f, 0.08f));
            Box(mb, Paint, new Vector3(0f, boomY + 0.25f, boomZ), new Vector3(2f * hinge, 0.06f, 0.06f));
            Rod(mb, Steel, new Vector3(-hinge, boomY - 0.02f, boomZ + 0.04f), new Vector3(hinge, boomY - 0.02f, boomZ + 0.04f), 0.012f, 4);
            for (int side = -1; side <= 1; side += 2)
                Box(mb, Steel, new Vector3(side * hinge, boomY + 0.12f, boomZ), new Vector3(0.08f, 0.34f, 0.1f));
            for (float x = -hinge + 0.25f; x < hinge; x += 0.5f)
            {
                Box(mb, Frame, new Vector3(x, boomY - 0.05f, boomZ), new Vector3(0.025f, 0.07f, 0.025f));
                mb.Cylinder(Warn, new Vector3(x, boomY - 0.12f, boomZ), 0.015f, 0.03f, 6);
            }

            var lod1 = new MeshBuilder();
            HitchTowerLod(lod1, h, half, 0.55f, frameY, frontZ);
            Box(lod1, Paint, new Vector3(0f, frameY, (frontZ + boomZ) * 0.5f), new Vector3(1.1f, 0.08f, frontZ - boomZ));
            Box(lod1, Paint2, new Vector3(0f, 1.15f, tankZ), new Vector3(1.1f, 0.8f, 0.85f));
            Box(lod1, Paint, new Vector3(0f, boomY + 0.12f, boomZ), new Vector3(2f * hinge, 0.3f, 0.08f));

            var body = Body(root.transform, $"Field_{name}", palette, mb, lod1, 0.15f, 0.01f);
            var boomL = BoomWing(root.transform, "Boom_L", $"Field_{name}_BoomL", palette, -1, new Vector3(-hinge, boomY, boomZ), wing);
            var boomR = BoomWing(root.transform, "Boom_R", $"Field_{name}_BoomR", palette, 1, new Vector3(hinge, boomY, boomZ), wing);
            AddToLods(body, boomL, boomR);

            var centerMain = SprayFx(root.transform, "SprayFx_C", new Vector3(0f, boomY - 0.12f, boomZ), 2f * hinge).main;
            centerMain.maxParticles = 120;
            ImplementMarkers(root.transform, h, new Vector3(0f, 0f, boomZ));
            // Бак с рамой (y 0,55…1,6), центральная секция штанги (0,68…1,03), навесная стойка (низ 0,6); крылья без коллайдеров.
            BuildingFactory.AddBox(root, new Vector3(0f, 1.075f, tankZ), new Vector3(1.2f, 1.05f, 1.1f));
            BuildingFactory.AddBox(root, new Vector3(0f, 0.855f, boomZ), new Vector3(2f * hinge + 0.2f, 0.35f, 0.2f));
            BuildingFactory.AddBox(root, new Vector3(0f, h + 0.275f, -0.15f), new Vector3(0.9f, 0.55f, 0.3f));
            return root;
        }

        /// <summary>
        /// Крыло штанги длиной len: ферма из нижней и верхней труб с раскосами, трубопровод, форсунки через 0,5 м,
        /// отбойник на конце. Пивот — шарнир у рамы, крыло тянется в сторону side (−1 — −X, +1 — +X).
        /// </summary>
        static Renderer BoomWing(Transform root, string objectName, string meshName, Material[] palette, int side, Vector3 pivot, float len)
        {
            var mb = new MeshBuilder();
            float s = side, topLen = len * 0.85f;
            float TopY(float x) => 0.3f - 0.24f * Mathf.Abs(x) / topLen;
            Rod(mb, Paint, Vector3.zero, new Vector3(s * len, 0f, 0f), 0.03f, 6);
            Rod(mb, Paint, new Vector3(0f, TopY(0f), 0f), new Vector3(s * topLen, TopY(topLen), 0f), 0.025f, 6);
            int bays = Mathf.Max(1, Mathf.RoundToInt(topLen));
            for (int k = 0; k < bays; k++)
            {
                float xa = topLen * k / bays, xb = topLen * (k + 1) / bays;
                Rod(mb, Paint, new Vector3(s * xa, 0f, 0f), new Vector3(s * xb, TopY(xb), 0f), 0.015f, 4);
                Rod(mb, Paint, new Vector3(s * xb, 0f, 0f), new Vector3(s * xb, TopY(xb), 0f), 0.015f, 4);
            }
            Rod(mb, Paint, new Vector3(s * 0.1f, 0f, -0.3f), new Vector3(s * len * 0.5f, 0f, 0f), 0.02f, 4);
            Rod(mb, Paint, new Vector3(s * 0.1f, 0f, -0.3f), new Vector3(s * 0.05f, 0.25f, 0f), 0.02f, 4);
            Box(mb, Steel, new Vector3(s * 0.05f, 0.12f, 0f), new Vector3(0.1f, 0.34f, 0.1f));
            Rod(mb, Steel, new Vector3(0f, -0.02f, 0.04f), new Vector3(s * len, -0.02f, 0.04f), 0.012f, 4);
            for (float x = 0.25f; x < len; x += 0.5f)
            {
                Box(mb, Frame, new Vector3(s * x, -0.05f, 0f), new Vector3(0.025f, 0.07f, 0.025f));
                mb.Cylinder(Warn, new Vector3(s * x, -0.12f, 0f), 0.015f, 0.03f, 6);
            }
            Box(mb, Accent, new Vector3(s * (len - 0.05f), 0.06f, 0f), new Vector3(0.1f, 0.22f, 0.06f));
            var mesh = M.SaveMesh(mb.BuildCompact(meshName, palette, out var materials), meshName);
            var renderer = MeshChild(root, objectName, pivot, mesh, materials);
            SprayFx(renderer.transform, side < 0 ? "SprayFx_L" : "SprayFx_R", new Vector3(s * len * 0.5f, -0.12f, 0f), len);
            return renderer;
        }

        /// <summary>Мелкий белёсый туман вниз из линии форсунок длиной length (Box-шейп вдоль локальной X).</summary>
        static ParticleSystem SprayFx(Transform parent, string name, Vector3 localPosition, float length)
        {
            var ps = Fx(parent, name, localPosition, 300, new Vector2(1f, 1.6f), new Vector2(0.4f, 1f), new Vector2(0.25f, 0.6f),
                new Color(0.9f, 0.94f, 0.95f, 0.3f), 0.05f);
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(length, 0.3f, 0.1f);
            shape.rotation = new Vector3(90f, 0f, 0f);
            shape.randomDirectionAmount = 0.2f;
            FadeOut(ps, 2.5f, 0.2f);
            return ps;
        }

        // ---------- 6. Прицеп ----------

        /// <summary>
        /// Тракторный самосвальный прицеп 2ПТС-4 (4 т): дышло с серьгой, рама, тандемная тележка (оси z −4,05 и −5,15,
        /// колёса R 0,47, колея 1,85), кузов 4,5 × 2,3 м с бортами 0,6 м и надставками 0,5 м; полная длина 6,5 м.
        /// «Bed» — пивот на заднем шарнире (0; 1,0; −6,45); поворот вокруг локальной X на ОТРИЦАТЕЛЬНЫЙ угол (0…−50°)
        /// поднимает передний край. В Bed: «GrainLoad» (пивот на полу, масштаб Y 0…1, построен полным) и «GrainFx»
        /// у задней кромки. HitchPoint (0; 0,48; 0), WorkPoint — середина тележки (0; 0; −4,6).
        /// </summary>
        public static GameObject GrainCart(string name)
        {
            const float eyeH = 0.48f, r = 0.47f, wheelW = 0.3f, track = 1.85f, axle1 = -4.05f, axle2 = -5.15f, bogieZ = -4.6f;
            const float frameTop = 1.0f, frameFront = -1.55f, frameRear = -6.45f;
            const float bedLen = 4.5f, bedW = 2.3f, floorTop = 0.14f, sideTop = 0.74f, extTop = 1.27f;
            var hinge = new Vector3(0f, frameTop, frameRear);
            float bedMid = bedLen * 0.5f - 0.05f;
            var palette = Palette(M.Plain("Field_Cart_Blue", new Color(0.26f, 0.42f, 0.6f), 0.4f),
                M.Plain("Field_Cart_Dark", new Color(0.18f, 0.26f, 0.36f), 0.4f), RimLight,
                null, M.Plain("Field_Cart_Ext", new Color(0.44f, 0.6f, 0.74f), 0.4f));
            var root = new GameObject(name);
            float wx = track * 0.5f;

            var mb = new MeshBuilder();
            // Дышло: серьга (вертикальное кольцо) и V-образные брусья к переднему поперечному брусу рамы.
            mb.Cylinder(Steel, new Vector3(0f, eyeH - 0.02f, 0f), 0.07f, 0.04f, 10);
            Beam(mb, Frame, new Vector3(0f, eyeH, -0.02f), new Vector3(0f, eyeH + 0.03f, -0.5f), 0.1f, 0.07f);
            for (int side = -1; side <= 1; side += 2)
                Beam(mb, Paint2, new Vector3(0f, eyeH + 0.03f, -0.45f), new Vector3(side * 0.5f, frameTop - 0.09f, frameFront), 0.1f, 0.1f);
            Rod(mb, Frame, new Vector3(0.1f, eyeH + 0.03f, -0.6f), new Vector3(0.1f, eyeH, -1.15f), 0.03f, 6);
            Rod(mb, Tire, new Vector3(-0.12f, eyeH + 0.05f, -0.3f), new Vector3(-0.3f, 0.75f, frameFront), 0.015f, 4);
            // Рама: лонжероны, поперечины, гидроцилиндр (сложен) под передом кузова.
            for (int side = -1; side <= 1; side += 2)
                Box(mb, Paint2, new Vector3(side * 0.5f, frameTop - 0.09f, (frameFront + frameRear) * 0.5f), new Vector3(0.12f, 0.18f, frameFront - frameRear));
            for (float z = frameFront; z >= frameRear - 0.01f; z -= 0.98f)
                Box(mb, Paint2, new Vector3(0f, frameTop - 0.09f, z), new Vector3(1.2f, 0.14f, 0.1f));
            mb.Cylinder(Steel, new Vector3(0f, 0.78f, -2.45f), 0.1f, 0.2f, 10);
            mb.Cylinder(Paint2, new Vector3(0f, 0.72f, -2.45f), 0.13f, 0.06f, 10);
            // Тандемная тележка: балансиры на рессорах, оси, брызговики за задними колёсами.
            for (int side = -1; side <= 1; side += 2)
            {
                Box(mb, Frame, new Vector3(side * 0.6f, 0.62f, bogieZ), new Vector3(0.1f, 0.12f, axle1 - axle2 + 0.3f));
                Box(mb, Steel, new Vector3(side * 0.6f, 0.72f, bogieZ), new Vector3(0.08f, 0.08f, 1.2f));
                Box(mb, Frame, new Vector3(side * 0.6f, 0.82f, bogieZ), new Vector3(0.1f, 0.12f, 0.24f));
                Box(mb, Tire, new Vector3(side * wx, 0.45f, axle2 - r - 0.08f), new Vector3(0.36f, 0.5f, 0.01f));
                Box(mb, Frame, new Vector3(side * wx, 0.72f, axle2 - r - 0.08f), new Vector3(0.36f, 0.04f, 0.05f));
            }
            foreach (float z in new[] { axle1, axle2 })
                Box(mb, Frame, new Vector3(0f, r, z), new Vector3(track - wheelW - 0.05f, 0.1f, 0.1f));
            // Задний брус со стоп-сигналами и номерной табличкой.
            Box(mb, Frame, new Vector3(0f, 0.85f, frameRear + 0.02f), new Vector3(2.0f, 0.08f, 0.06f));
            for (int side = -1; side <= 1; side += 2)
                Box(mb, Tail, new Vector3(side * 0.95f, 0.85f, frameRear - 0.02f), new Vector3(0.14f, 0.1f, 0.04f));
            Box(mb, Paint2, new Vector3(0.4f, 0.85f, frameRear - 0.02f), new Vector3(0.3f, 0.16f, 0.01f));

            var lod1 = new MeshBuilder();
            Box(lod1, Paint2, new Vector3(0f, frameTop - 0.09f, (frameFront + frameRear) * 0.5f), new Vector3(1.12f, 0.18f, frameFront - frameRear));
            for (int side = -1; side <= 1; side += 2)
                Beam(lod1, Paint2, new Vector3(0f, eyeH, 0f), new Vector3(side * 0.5f, frameTop - 0.09f, frameFront), 0.1f, 0.1f);
            Box(lod1, Frame, new Vector3(0f, 0.62f, bogieZ), new Vector3(1.3f, 0.2f, 1.4f));

            var body = Body(root.transform, $"Field_{name}", palette, mb, lod1, 0.12f, 0.01f);

            // Кузов (локально: пивот — задний шарнир, кузов тянется вперёд по +Z от −0,05 до 4,45).
            var bedMb = new MeshBuilder();
            Rod(bedMb, Steel, new Vector3(-0.65f, 0f, 0f), new Vector3(0.65f, 0f, 0f), 0.04f, 8);
            for (int side = -1; side <= 1; side += 2)
                Box(bedMb, Frame, new Vector3(side * 0.5f, 0.05f, bedMid), new Vector3(0.1f, 0.1f, bedLen));
            for (float z = 0.1f; z < bedLen; z += 0.6f)
                Box(bedMb, Frame, new Vector3(0f, 0.07f, z), new Vector3(bedW, 0.06f, 0.08f));
            Box(bedMb, Paint, new Vector3(0f, floorTop - 0.02f, bedMid), new Vector3(bedW, 0.04f, bedLen));
            CartWalls(bedMb, Paint, floorTop, sideTop, bedMid, bedLen, bedW);
            CartWalls(bedMb, Accent, sideTop + 0.03f, extTop, bedMid, bedLen, bedW);
            // Рёбра жёсткости, стойки надставок, запоры заднего борта.
            for (int side = -1; side <= 1; side += 2)
            {
                foreach (float z in new[] { 0.6f, 1.7f, 2.8f, 3.9f })
                    Box(bedMb, Paint2, new Vector3(side * (bedW * 0.5f + 0.015f), (floorTop + sideTop) * 0.5f, z), new Vector3(0.03f, sideTop - floorTop, 0.06f));
                foreach (float z in new[] { 0f, 1.5f, 3.0f, bedLen - 0.1f })
                    Box(bedMb, Frame, new Vector3(side * (bedW * 0.5f + 0.02f), (sideTop + extTop) * 0.5f, z), new Vector3(0.04f, extTop - sideTop + 0.06f, 0.05f));
                Box(bedMb, Steel, new Vector3(side * (bedW * 0.5f - 0.15f), 0.2f, -0.06f), new Vector3(0.08f, 0.06f, 0.04f));
            }
            Box(bedMb, Paint2, new Vector3(0f, sideTop, -0.06f), new Vector3(bedW, 0.05f, 0.03f));
            var bedMesh = M.SaveMesh(bedMb.BuildCompact($"Field_{name}_Bed", palette, out var bedMats), $"Field_{name}_Bed");
            var bed = MeshChild(root.transform, "Bed", hinge, bedMesh, bedMats);

            // Зерно: горка во весь кузов (стенки до 1,0 м, конёк 1,25 м над полом).
            var heap = HeapMesh($"Field_{name}_GrainLoad", bedW - 0.12f, bedLen - 0.12f, 1.0f, 1.25f, bedLen - 1.5f, out var heapMats);
            var load = MeshChild(bed.transform, "GrainLoad", new Vector3(0f, floorTop, bedMid), heap, heapMats);
            load.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            // Зерно сыплется из-под заднего борта назад-вниз.
            var grain = Fx(bed.transform, "GrainFx", new Vector3(0f, floorTop + 0.2f, -0.12f), 400, new Vector2(0.8f, 1.3f), new Vector2(0.8f, 1.6f),
                new Vector2(0.05f, 0.12f), new Color(0.86f, 0.7f, 0.33f, 1f), 1f);
            var shape = grain.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(bedW - 0.3f, 0.2f, 0.05f);
            shape.rotation = new Vector3(20f, 180f, 0f);
            shape.randomDirectionAmount = 0.15f;
            FadeOut(grain, 1f, 0.85f);

            var wheel = WheelMesh($"Field_{name}_Wheel", palette, out var wheelMats, r, wheelW, 16, 0.02f, false, 0.27f, 0f, 18);
            AddToLods(body, bed, load,
                MeshChild(root.transform, "Wheel_L1", new Vector3(-wx, r, axle1), wheel, wheelMats),
                MeshChild(root.transform, "Wheel_R1", new Vector3(wx, r, axle1), wheel, wheelMats),
                MeshChild(root.transform, "Wheel_L2", new Vector3(-wx, r, axle2), wheel, wheelMats),
                MeshChild(root.transform, "Wheel_R2", new Vector3(wx, r, axle2), wheel, wheelMats));

            ImplementMarkers(root.transform, eyeH, new Vector3(0f, 0f, bogieZ));
            // Рама (y 0,82…1,0) — на корне; кузов (низ на высоте шарнира 1,0) — на Bed, поворачивается вместе с ним.
            BuildingFactory.AddBox(root, new Vector3(0f, 0.91f, (frameFront + frameRear) * 0.5f), new Vector3(2.0f, 0.18f, frameFront - frameRear));
            BuildingFactory.AddBox(bed.gameObject, new Vector3(0f, extTop * 0.5f, bedMid), new Vector3(bedW + 0.08f, extTop, bedLen));
            return root;
        }

        /// <summary>Четыре борта кузова прицепа (толщина 5 см) между высотами y0 и y1; кузов центрирован на z = mid.</summary>
        static void CartWalls(MeshBuilder mb, int sub, float y0, float y1, float mid, float len, float width)
        {
            float hgt = y1 - y0, y = (y0 + y1) * 0.5f;
            for (int side = -1; side <= 1; side += 2)
                Box(mb, sub, new Vector3(side * (width * 0.5f - 0.025f), y, mid), new Vector3(0.05f, hgt, len));
            Box(mb, sub, new Vector3(0f, y, mid + len * 0.5f - 0.025f), new Vector3(width - 0.1f, hgt, 0.05f));
            Box(mb, sub, new Vector3(0f, y, mid - len * 0.5f + 0.025f), new Vector3(width - 0.1f, hgt, 0.05f));
        }

        // ---------- 7. Комбайн ----------

        /// <summary>
        /// Зерноуборочный комбайн СК-5 «Нива»: корень на земле под передней ведущей осью; ведущие колёса R 0,75
        /// (колея 2,7) на z = 0, управляемые R 0,48 (колея 2,5) на z = −3,5. Длина с жаткой ≈ 8,2 м, высота 3,87 м.
        /// «Header» — жатка ЖНУ-5 (5 м) с наклонной камерой, пивот — шарнир камеры (0; 1,7; 0,75); построена опущенной
        /// (режущий аппарат 0,12 м), подъём — Euler(−9, 0, 0) (нос вверх, аппарат ≈ 0,58 м). «Reel» — мотовило,
        /// положительный поворот вокруг +X гонит нижние планки назад. «Auger» — выгрузной шнек (пивот (−0,95; 3,1; −1,6)),
        /// построен разложенным влево; сложенная поза — Euler(0, −90, 0) (уходит назад). «GrainHeap» — пивот на дне бункера.
        /// </summary>
        public static GameObject Combine(string name)
        {
            const float frontR = 0.75f, frontW = 0.55f, frontTrack = 2.7f, rearR = 0.48f, rearW = 0.3f, rearTrack = 2.5f, rearZ = -3.5f;
            const float hopperBottom = 2.6f, hopperZ = -1.0f;
            var headerPivot = new Vector3(0f, 1.7f, 0.75f);
            var reelAxis = new Vector3(0f, 1.3f, 3.25f);
            var augerPivot = new Vector3(-0.95f, 3.1f, -1.6f);
            var palette = Palette(M.Plain("Field_Combine_Red", new Color(0.72f, 0.1f, 0.08f), 0.45f),
                M.Plain("Field_Combine_White", new Color(0.93f, 0.93f, 0.9f), 0.4f), RimLight);
            var root = new GameObject(name);
            float fx = frontTrack * 0.5f;

            var mb = new MeshBuilder();
            // Ходовая: передний мост с бортовыми редукторами, крылья, задний управляемый мост.
            Box(mb, Frame, new Vector3(0f, frontR, 0f), new Vector3(2.0f, 0.35f, 0.4f));
            for (int side = -1; side <= 1; side += 2)
            {
                Box(mb, Frame, new Vector3(side * 1.0f, frontR, 0f), new Vector3(0.25f, 0.5f, 0.5f));
                FenderArc(mb, Paint, new Vector3(side * fx, frontR, 0f), frontR + 0.1f, frontW + 0.1f, 15f, 165f, 10);
                Box(mb, Frame, new Vector3(side * (rearTrack * 0.5f - 0.25f), rearR, rearZ), new Vector3(0.2f, 0.2f, 0.2f));
            }
            Box(mb, Frame, new Vector3(0f, rearR + 0.02f, rearZ), new Vector3(rearTrack - rearW - 0.1f, 0.16f, 0.2f));
            Box(mb, Frame, new Vector3(0f, 0.6f, rearZ), new Vector3(0.4f, 0.2f, 0.3f));
            // Корпус молотилки с белой полосой и лючками.
            Box(mb, Paint, new Vector3(0f, 1.6f, -1.55f), new Vector3(1.8f, 1.9f, 4.3f));
            for (int side = -1; side <= 1; side += 2)
            {
                Box(mb, Paint2, new Vector3(side * 0.905f, 2.2f, -1.55f), new Vector3(0.01f, 0.12f, 4.2f));
                foreach (float z in new[] { -0.4f, -1.6f, -2.8f })
                    Box(mb, Frame, new Vector3(side * 0.905f, 1.4f, z), new Vector3(0.01f, 0.9f, 0.03f));
            }
            // Площадка и кабина над наклонной камерой, лестница слева, фары.
            Box(mb, Frame, new Vector3(0f, 2.12f, 0.85f), new Vector3(1.5f, 0.25f, 1.4f));
            for (int side = -1; side <= 1; side += 2)
                Beam(mb, Frame, new Vector3(side * 0.6f, 1.3f, 0.6f), new Vector3(side * 0.6f, 2.0f, 1.4f), 0.08f, 0.08f);
            GlassCab(mb, new Vector3(0f, 2.25f, 0.85f), 1.45f, 1.5f, 1.3f, 0.4f, 1.1f, 0.06f, 0.12f);
            for (int side = -1; side <= 1; side += 2)
            {
                Headlight(mb, new Vector3(side * 0.55f, 3.68f, 1.56f), 0.06f);
                Headlight(mb, new Vector3(side * 0.6f, 2.05f, 1.6f), 0.08f);
                Rod(mb, Frame, new Vector3(side * 0.76f, 3.2f, 1.45f), new Vector3(side * 0.98f, 3.25f, 1.5f), 0.015f, 6);
                Box(mb, Frame, new Vector3(side * 1.0f, 3.15f, 1.5f), new Vector3(0.04f, 0.24f, 0.15f));
            }
            for (int side = -1; side <= 1; side += 2)
                Beam(mb, Frame, new Vector3(-0.92f, 0.35f, 1.25f + side * 0.15f), new Vector3(-0.92f, 2.05f, 1.1f + side * 0.15f), 0.04f, 0.04f);
            for (int i = 0; i < 5; i++)
                Box(mb, Frame, new Vector3(-0.92f, 0.45f + i * 0.38f, 1.24f - i * 0.03f), new Vector3(0.04f, 0.03f, 0.3f));
            // Бункер — открытый сверху (горка зерна видна), белый кант, окно.
            for (int side = -1; side <= 1; side += 2)
            {
                Box(mb, Paint, new Vector3(side * 0.85f, 3.1f, hopperZ), new Vector3(0.05f, 1.1f, 2.0f));
                Box(mb, Paint, new Vector3(0f, 3.1f, hopperZ + side * 0.975f), new Vector3(1.75f, 1.1f, 0.05f));
                Box(mb, Paint2, new Vector3(side * 0.86f, 3.67f, hopperZ), new Vector3(0.08f, 0.06f, 2.05f));
                Box(mb, Paint2, new Vector3(0f, 3.67f, hopperZ + side * 0.99f), new Vector3(1.8f, 0.06f, 0.08f));
            }
            Box(mb, Frame, new Vector3(0f, hopperBottom - 0.02f, hopperZ), new Vector3(1.7f, 0.04f, 1.95f));
            Box(mb, Glass, new Vector3(0.878f, 3.2f, hopperZ + 0.5f), new Vector3(0.01f, 0.3f, 0.4f));
            // Двигатель за бункером: кожух с жалюзи, сетка воздухозаборника слева, выхлоп справа.
            Box(mb, Paint, new Vector3(0f, 2.95f, -2.75f), new Vector3(1.6f, 0.8f, 1.3f));
            Box(mb, Paint2, new Vector3(0f, 3.37f, -2.75f), new Vector3(1.5f, 0.04f, 1.2f));
            for (int i = 0; i < 6; i++)
                Box(mb, Frame, new Vector3(0.805f, 2.95f, -2.25f - i * 0.18f), new Vector3(0.01f, 0.5f, 0.05f));
            mb.Cylinder(Steel, new Vector3(-0.8f, 3.0f, -2.75f), 0.33f, 0.06f, 14, Quaternion.Euler(0f, 0f, 90f));
            mb.Cylinder(Frame, new Vector3(-0.83f, 3.0f, -2.75f), 0.25f, 0.04f, 14, Quaternion.Euler(0f, 0f, 90f));
            var exhaust = new Vector3(0.5f, 3.85f, -2.6f);
            Rod(mb, Frame, new Vector3(0.5f, 3.35f, -2.6f), exhaust, 0.06f);
            // Копнитель сзади: решётчатая камера, фонари; ложемент сложенного шнека слева.
            Box(mb, Paint, new Vector3(0f, 1.65f, -4.05f), new Vector3(1.9f, 1.3f, 0.7f));
            for (int i = 0; i < 5; i++)
                Box(mb, Frame, new Vector3(0f, 1.15f + i * 0.25f, -4.405f), new Vector3(1.8f, 0.04f, 0.01f));
            for (int side = -1; side <= 1; side += 2)
                Box(mb, Tail, new Vector3(side * 0.9f, 2.2f, -4.41f), new Vector3(0.12f, 0.1f, 0.03f));
            Beam(mb, Frame, new Vector3(-0.88f, 2.5f, -3.85f), new Vector3(-0.95f, 3.3f, -3.85f), 0.06f, 0.06f);
            Box(mb, Frame, new Vector3(-0.95f, 3.32f, -3.85f), new Vector3(0.36f, 0.04f, 0.1f));

            var lod1 = new MeshBuilder();
            Box(lod1, Paint, new Vector3(0f, 1.6f, -1.55f), new Vector3(1.8f, 1.9f, 4.3f));
            Box(lod1, Frame, new Vector3(0f, frontR, 0f), new Vector3(2.0f, 0.35f, 0.4f));
            Box(lod1, Frame, new Vector3(0f, 2.12f, 0.85f), new Vector3(1.5f, 0.25f, 1.4f));
            Box(lod1, Paint, new Vector3(0f, 2.45f, 0.85f), new Vector3(1.45f, 0.4f, 1.3f));
            Box(lod1, Glass, new Vector3(0f, 3.2f, 0.85f), new Vector3(1.5f, 1.1f, 1.3f));
            Box(lod1, Paint2, new Vector3(0f, 3.81f, 0.85f), new Vector3(1.62f, 0.12f, 1.42f));
            Box(lod1, Paint, new Vector3(0f, 3.1f, hopperZ), new Vector3(1.75f, 1.1f, 2.0f));
            Box(lod1, Paint, new Vector3(0f, 2.95f, -2.75f), new Vector3(1.6f, 0.8f, 1.3f));
            Box(lod1, Paint, new Vector3(0f, 1.65f, -4.05f), new Vector3(1.9f, 1.3f, 0.7f));
            for (int side = -1; side <= 1; side += 2)
                Box(lod1, Paint, new Vector3(side * fx, 2f * frontR + 0.1f, 0f), new Vector3(frontW + 0.1f, 0.05f, 1.4f));

            var body = Body(root.transform, $"Field_{name}", palette, mb, lod1, 0.12f, 0.008f);

            var frontMesh = WheelMesh($"Field_{name}_WheelFront", palette, out var frontMats, frontR, frontW, 22, 0.05f, true, 0.42f, 0f, 24);
            var rearMesh = WheelMesh($"Field_{name}_WheelRear", palette, out var rearMats, rearR, rearW, 16, 0.025f, false, 0.28f);
            var renderers = new List<Renderer>
            {
                MeshChild(root.transform, "Wheel_FL", new Vector3(-fx, frontR, 0f), frontMesh, frontMats),
                MeshChild(root.transform, "Wheel_FR", new Vector3(fx, frontR, 0f), frontMesh, frontMats),
                MeshChild(root.transform, "Wheel_RL", new Vector3(-rearTrack * 0.5f, rearR, rearZ), rearMesh, rearMats),
                MeshChild(root.transform, "Wheel_RR", new Vector3(rearTrack * 0.5f, rearR, rearZ), rearMesh, rearMats),
            };

            // Жатка с наклонной камерой и мотовилом.
            var header = CombineHeader(root.transform, $"Field_{name}_Header", palette, headerPivot);
            var reel = CombineReel(header.transform, $"Field_{name}_Reel", palette, reelAxis - headerPivot);
            renderers.Add(header);
            renderers.Add(reel);
            // Жатка: ящик (y 0,2…1,85, z 2,1…3,85 в позе «опущена») — на «Header», поднимается вместе с ней.
            BuildingFactory.AddBox(header.gameObject, new Vector3(0f, 1.025f, 2.975f) - headerPivot, new Vector3(5.1f, 1.65f, 1.75f));

            // Выгрузной шнек: наклонная труба 4 м влево с подъёмом 0,75 м, вертикальный стояк у бункера, кожух-носок.
            var augerMb = new MeshBuilder();
            var augerEnd = new Vector3(-4.0f, 0.75f, 0f);
            var spout = augerEnd + new Vector3(-0.08f, -0.27f, 0f);
            Rod(augerMb, Paint, new Vector3(0f, -0.55f, 0f), new Vector3(0f, 0.05f, 0f), 0.17f, 10);
            Rod(augerMb, Paint, Vector3.zero, augerEnd, 0.15f, 10);
            Rod(augerMb, Paint, augerEnd, augerEnd + new Vector3(-0.08f, -0.25f, 0f), 0.14f, 10);
            // Шпренгель над трубой: верхний пояс и стойки (высоты — по точкам на трубе и поясе при том же x).
            Vector3 chordA = new(-0.2f, 0.4f, 0f), chordB = new(-3.0f, 0.85f, 0f);
            Rod(augerMb, Steel, chordA, chordB, 0.015f, 4);
            foreach (float x in new[] { -0.6f, -1.8f, -3.0f })
            {
                var onTube = augerEnd * (x / augerEnd.x) + Vector3.up * 0.14f;
                var onChord = Vector3.Lerp(chordA, chordB, (x - chordA.x) / (chordB.x - chordA.x));
                Rod(augerMb, Steel, onTube, onChord, 0.012f, 4);
            }
            // Белые хомуты-опоры на трубе.
            var augerDir = augerEnd.normalized;
            foreach (float t in new[] { 0.3f, 0.6f, 0.9f })
                augerMb.Cylinder(Paint2, augerEnd * t - augerDir * 0.04f, 0.165f, 0.08f, 10, Quaternion.FromToRotation(Vector3.up, augerDir));
            var augerMesh = M.SaveMesh(augerMb.BuildCompact($"Field_{name}_Auger", palette, out var augerMats), $"Field_{name}_Auger");
            var auger = MeshChild(root.transform, "Auger", augerPivot, augerMesh, augerMats);
            renderers.Add(auger);
            var spoutMarker = Marker(auger.transform, "AugerSpout", spout);
            var grain = Fx(spoutMarker, "GrainFx", Vector3.zero, 500, new Vector2(0.6f, 1f), new Vector2(0.5f, 1.2f), new Vector2(0.06f, 0.14f),
                new Color(0.86f, 0.7f, 0.33f, 1f), 1f);
            var grainShape = grain.shape;
            grainShape.shapeType = ParticleSystemShapeType.Cone;
            grainShape.angle = 8f;
            grainShape.radius = 0.08f;
            grainShape.rotation = new Vector3(90f, 0f, 0f);
            FadeOut(grain, 1f, 0.85f);

            // Горка зерна в бункере.
            var heap = HeapMesh($"Field_{name}_GrainHeap", 1.62f, 1.88f, 0.85f, 1.02f, 1.0f, out var heapMats);
            var heapRenderer = MeshChild(root.transform, "GrainHeap", new Vector3(0f, hopperBottom, hopperZ), heap, heapMats);
            heapRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderers.Add(heapRenderer);
            AddToLods(body, renderers.ToArray());

            // Солома и полова из копнителя: назад-вниз широкой полосой.
            var straw = Fx(root.transform, "StrawFx", new Vector3(0f, 1.05f, -4.45f), 300, new Vector2(1.5f, 2.5f), new Vector2(0.8f, 1.8f),
                new Vector2(0.15f, 0.4f), new Color(0.85f, 0.75f, 0.45f, 0.8f), 0.3f);
            var strawShape = straw.shape;
            strawShape.shapeType = ParticleSystemShapeType.Box;
            strawShape.scale = new Vector3(1.7f, 0.2f, 0.1f);
            strawShape.rotation = new Vector3(30f, 180f, 0f);
            strawShape.randomDirectionAmount = 0.4f;
            FadeOut(straw, 1.5f, 0.6f);
            GroundMarkers(root.transform, exhaust, new Vector3(0f, 0.05f, -3.2f), 3.2f);

            // Корпус: ходовая (до 1,5 м), молотилка с бункером и двигателем (1,5…3,7), кабина (2,25…3,87).
            BuildingFactory.AddBox(root, new Vector3(0f, 0.75f, -1.85f), new Vector3(frontTrack + frontW, 1.5f, 5.2f));
            BuildingFactory.AddBox(root, new Vector3(0f, 2.6f, -1.9f), new Vector3(1.9f, 2.2f, 5.0f));
            BuildingFactory.AddBox(root, new Vector3(0f, 3.06f, 0.85f), new Vector3(1.62f, 1.62f, 1.42f));
            return root;
        }

        /// <summary>
        /// Жатка ЖНУ-5 в позе «опущена» (координаты корня комбайна; меш сдвинут на −pivot): наклонная камера от шарнира,
        /// гидроцилиндры подъёма, корпус 5 м (днище, задняя стенка, боковины, делители), режущий аппарат на y 0,12
        /// с пальцами, шнек с правой и левой навивкой, кронштейны мотовила.
        /// </summary>
        static Renderer CombineHeader(Transform root, string meshName, Material[] palette, Vector3 pivot)
        {
            const float hw = 2.5f, cutY = 0.12f, cutZ = 3.58f, backZ = 2.15f, augerY = 0.5f, augerZ = 2.55f;
            var mb = new MeshBuilder { Matrix = Matrix4x4.Translate(-pivot) };
            // Наклонная камера, вал шарнира, гидроцилиндры.
            Beam(mb, Paint, new Vector3(0f, 1.62f, 0.8f), new Vector3(0f, 0.62f, 2.2f), 1.15f, 0.5f);
            Rod(mb, Steel, pivot + Vector3.left * 0.65f, pivot + Vector3.right * 0.65f, 0.06f, 8);
            for (int side = -1; side <= 1; side += 2)
            {
                Rod(mb, Frame, new Vector3(side * 0.45f, 0.85f, 0.55f), new Vector3(side * 0.45f, 0.95f, 1.05f), 0.07f, 8);
                Rod(mb, Steel, new Vector3(side * 0.45f, 0.95f, 1.05f), new Vector3(side * 0.45f, 1.05f, 1.6f), 0.04f, 8);
            }
            // Корпус: задняя стенка с верхним брусом, днище, боковины-трапеции, делители.
            Box(mb, Paint, new Vector3(0f, 0.72f, backZ), new Vector3(2f * hw, 1.0f, 0.06f));
            Box(mb, Paint, new Vector3(0f, 1.22f, backZ + 0.1f), new Vector3(2f * hw, 0.12f, 0.25f));
            Slab(mb, Paint, new Vector3(-hw + 0.03f, cutY, cutZ - 0.05f), new Vector3(-hw + 0.03f, 0.22f, backZ), new Vector3(hw - 0.03f, 0.22f, backZ),
                new Vector3(hw - 0.03f, cutY, cutZ - 0.05f), 0.03f);
            for (int side = -1; side <= 1; side += 2)
            {
                float sx = side * hw;
                Slab(mb, Paint, new Vector3(sx, cutY, cutZ), new Vector3(sx, 0.22f, backZ), new Vector3(sx, 1.22f, backZ), new Vector3(sx, 0.75f, 3.2f), 0.04f);
                Beam(mb, Paint2, new Vector3(sx, cutY + 0.03f, cutZ - 0.1f), new Vector3(sx * 0.99f, 0.2f, 3.85f), 0.12f, 0.1f);
                Beam(mb, Paint2, new Vector3(sx, 0.75f, 3.2f), new Vector3(sx * 0.99f, 0.2f, 3.85f), 0.06f, 0.06f);
                // Кронштейны мотовила и их гидроцилиндры.
                Beam(mb, Paint, new Vector3(sx * 0.98f, 1.22f, backZ + 0.1f), new Vector3(sx * 0.98f, 1.3f, 3.25f), 0.08f, 0.08f);
                Rod(mb, Steel, new Vector3(sx * 0.98f, 0.75f, backZ + 0.05f), new Vector3(sx * 0.98f, 1.22f, 2.9f), 0.03f, 6);
            }
            // Режущий аппарат: брус и пальцы через 0,2 м.
            Box(mb, Steel, new Vector3(0f, cutY, cutZ), new Vector3(2f * hw, 0.04f, 0.1f));
            for (float x = -hw + 0.1f; x < hw; x += 0.2f)
                Box(mb, Steel, new Vector3(x, cutY, cutZ + 0.08f), new Vector3(0.03f, 0.03f, 0.12f));
            // Шнек: труба и навивка (левая и правая половины — встречные спирали к центру).
            mb.Cylinder(Paint2, new Vector3(-hw + 0.1f, augerY, augerZ), 0.15f, 2f * hw - 0.2f, 12, AxisX);
            for (float x = -hw + 0.15f; x < hw - 0.1f; x += 0.1f)
            {
                float phi = x / 0.5f * 360f * Mathf.Sign(x);
                var q = Quaternion.AngleAxis(phi, Vector3.right);
                Box(mb, Steel, new Vector3(x, augerY, augerZ) + q * new Vector3(0f, 0.2f, 0f), new Vector3(0.02f, 0.11f, 0.1f), q);
            }
            var mesh = M.SaveMesh(mb.BuildCompact(meshName, palette, out var materials), meshName);
            return MeshChild(root, "Header", pivot, mesh, materials);
        }

        /// <summary>Мотовило: вал вдоль X, 4 крестовины по 5 лучей, 5 планок R 0,55 с пружинными пальцами; пивот — на валу.</summary>
        static Renderer CombineReel(Transform header, string meshName, Material[] palette, Vector3 localPosition)
        {
            const float r = 0.55f, half = 2.45f;
            var mb = new MeshBuilder();
            Rod(mb, Steel, new Vector3(-half, 0f, 0f), new Vector3(half, 0f, 0f), 0.04f, 8);
            for (int k = 0; k < 5; k++)
            {
                float a = k * 72f * Mathf.Deg2Rad;
                var dir = new Vector3(0f, Mathf.Sin(a), Mathf.Cos(a));
                foreach (float x in new[] { -2.35f, -0.8f, 0.8f, 2.35f })
                    Beam(mb, Paint, new Vector3(x, 0f, 0f) + dir * 0.05f, new Vector3(x, 0f, 0f) + dir * r, 0.03f, 0.04f);
                Box(mb, Paint2, dir * r, new Vector3(2f * half - 0.1f, 0.05f, 0.05f), Quaternion.AngleAxis(k * 72f, Vector3.right));
                var tine = Quaternion.AngleAxis(60f, Vector3.right) * dir * 0.2f;
                for (float x = -half + 0.15f; x < half; x += 0.25f)
                    Rod(mb, Steel, new Vector3(x, 0f, 0f) + dir * r, new Vector3(x, 0f, 0f) + dir * r + tine, 0.007f, 3);
            }
            var mesh = M.SaveMesh(mb.BuildCompact(meshName, palette, out var materials), meshName);
            return MeshChild(header, "Reel", localPosition, mesh, materials);
        }

        // ---------- 8. Пучок колосовых ----------

        /// <summary>
        /// Пучок колосовых на клетку 1 × 1 м: 14 стеблей, каждый — одинарный квад стебля и квад колоса (56 треугольников,
        /// материал рисовать с Cull Off). Высота 1,0 (runtime масштабирует по Y), основание y = 0, x, z ∈ [−0,5; 0,5].
        /// UV: стебель u = 0,25 (левый тексель палитры 2×1), колос u = 0,75 (правый). Нормали — среднее «вверх» и нормали квада.
        /// </summary>
        public static Mesh CropTuftMesh(string name)
        {
            const int stems = 14;
            var rnd = new System.Random(20261219);
            float Rand() => (float)rnd.NextDouble();
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();

            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, float u, float v0, float v1)
            {
                int i = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
                for (int k = 0; k < 4; k++) normals.Add(normal);
                uvs.Add(new Vector2(u, v0)); uvs.Add(new Vector2(u, v1)); uvs.Add(new Vector2(u, v1)); uvs.Add(new Vector2(u, v0));
                triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2);
                triangles.Add(i); triangles.Add(i + 2); triangles.Add(i + 3);
            }

            for (int i = 0; i < stems; i++)
            {
                // Равномерно по кругу R 0,4 («подсолнечная» раскладка), высота 0,82…1,0 (первый стебель — ровно 1,0).
                float angle = i * 2.39996f, radius = 0.4f * Mathf.Sqrt((i + 0.5f) / stems);
                var foot = new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                float height = i == 0 ? 1f : Mathf.Lerp(0.82f, 1f, Rand());
                float leanAngle = Rand() * Mathf.PI * 2f, lean = 0.06f * Rand(), yaw = Rand() * Mathf.PI;
                var top = foot + new Vector3(Mathf.Cos(leanAngle), 0f, Mathf.Sin(leanAngle)) * lean + Vector3.up * height;
                float earStart = 1f - 0.2f / height;
                var neck = Vector3.Lerp(foot, top, earStart);
                var side = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw));
                var normal = (Vector3.up + Vector3.Cross(side, top - foot).normalized).normalized;
                Quad(foot - side * 0.012f, neck - side * 0.008f, neck + side * 0.008f, foot + side * 0.012f, normal, 0.25f, 0f, earStart);
                Quad(neck - side * 0.02f, top - side * 0.012f, top + side * 0.012f, neck + side * 0.02f, normal, 0.75f, earStart, 1f);
            }

            var mesh = new Mesh { name = name };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return M.SaveMesh(mesh, name);
        }
    }
}
