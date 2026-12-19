using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.World
{
    /// <summary>Гусеница: пустой «Track» и траки «Link_NN» на контуре-«стадионе» в плоскости YZ.</summary>
    public sealed class TrackRig
    {
        public Transform track;
        public Transform[] links;
        public float frontZ, rearZ, axleY, radius, pitch;
    }

    /// <summary>Гидроцилиндр: ступени вдоль локальной +Z «Ram_*», концы — маркеры anchorA (родитель) и anchorB (звено-ребёнок).</summary>
    public sealed class RamRig
    {
        public Transform ram, anchorA, anchorB;
        public Transform[] stages;
        public float stageLength;
    }

    public sealed class ExcavatorRig
    {
        public GameObject root;
        public Transform turret, boom, stick, bucket, bucketTip, bucketMouth, bucketFill, cameraTarget;
        public float boomLength, stickLength, bucketLength;
        public TrackRig left, right;
        public float gauge;
        public RamRig[] rams;
    }

    public sealed class BulldozerRig
    {
        public GameObject root;
        public Transform blade, bladeTilt, bladeEdge, cameraTarget;
        public TrackRig left, right;
        public float gauge;
        public RamRig[] rams;
    }

    public sealed class DumpTruckRig
    {
        public GameObject root;
        public Transform bed, tailgate, bedFill, bedLip, cameraTarget;
        public Transform[] wheels;
        public float wheelRadius;
        public RamRig[] rams;
        public Vector2 fillSize;
    }

    public sealed class CraneRig
    {
        public GameObject root;
        public Transform turret, boom, section2, section3, boomHead, cameraTarget;
        public Transform[] wheels;
        public float wheelRadius;
        public Transform[] outriggers, jacks;
        public float section3Length;
        public RamRig[] rams;
    }

    /// <summary>
    /// Процедурная строительная техника в реальных размерах (метры): экскаватор ЭО-4121, бульдозер Т-130, самосвал
    /// КамАЗ-5511, автокран КС-3577 на шасси МАЗ, а также крюк, канат, поддон кирпича и «комок» сыпучего груза.
    /// Корень на земле, +Z — вперёд. Неподвижное — в «Body» (LOD0 + LOD1), подвижные звенья — отдельные объекты,
    /// пивот звена = ось шарнира, в покое звено вытянуто вдоль своей +Z. Возвращается несохранённый объект сцены:
    /// поведение, Rigidbody и сохранение префаба — на вызывающем коде (ConstructionBuilder).
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class ConstructionMachineFactory
    {
        // Индексы палитры (= подмеши MeshBuilder).
        const int Paint = 0, Paint2 = 1, Frame = 2, Glass = 3, Tire = 4, Rim = 5, Lamp = 6, Tail = 7, Steel = 8, Track = 9, Accent = 10, Warn = 11;

        /// <summary>Поворот, переводящий ось цилиндра MeshBuilder (Y) в X.</summary>
        static readonly Quaternion AxisX = Quaternion.Euler(0f, 0f, -90f);
        /// <summary>Поворот, переводящий ось цилиндра (Y) в Z.</summary>
        static readonly Quaternion AxisZ = Quaternion.Euler(90f, 0f, 0f);

        /// <summary>Толщина трака: башмак 0,05 + грунтозацеп 0,04.</summary>
        const float LinkThick = 0.09f;

        // ---------- Материалы ----------

        static Material FrameMat => M.Plain("Construction_Frame", new Color(0.14f, 0.14f, 0.15f), 0.35f, 0.4f);
        static Material GlassMat => M.Plain("Construction_Glass", new Color(0.1f, 0.14f, 0.18f), 0.95f);
        static Material TireMat => M.Plain("Construction_Tire", new Color(0.05f, 0.05f, 0.05f), 0.25f);
        static Material LampMat => M.Plain("Construction_Headlight", new Color(1f, 0.97f, 0.88f), 0.85f);
        static Material TailMat => M.Plain("Construction_Taillight", new Color(0.7f, 0.05f, 0.04f), 0.7f);
        static Material SteelMat => M.Plain("Construction_Steel", new Color(0.72f, 0.73f, 0.75f), 0.75f, 0.9f);
        static Material TrackMat => M.Plain("Construction_Track", new Color(0.19f, 0.18f, 0.17f), 0.3f, 0.6f);
        static Material WarnMat => M.Plain("Construction_Warn_Red", new Color(0.8f, 0.12f, 0.1f), 0.4f);
        static Material RimDark => M.Plain("Construction_Rim_Dark", new Color(0.24f, 0.25f, 0.26f), 0.35f, 0.3f);

        static Material[] Palette(Material paint, Material paint2, Material rim, Material accent = null) =>
            new[] { paint, paint2, FrameMat, GlassMat, TireMat, rim, LampMat, TailMat, SteelMat, TrackMat, accent ?? paint2, WarnMat };

        // ---------- Детали (как в VehicleFactory) ----------

        static void Box(MeshBuilder mb, int sub, Vector3 center, Vector3 size, Quaternion rotation = default) =>
            mb.Box(sub, center, size, rotation, 1f, true);

        /// <summary>Поворот, направляющий локальную Z вдоль dir (для вертикальных dir «верх» берём по Z).</summary>
        static Quaternion Along(Vector3 dir) =>
            Quaternion.LookRotation(dir, Mathf.Abs(Vector3.Dot(dir.normalized, Vector3.up)) > 0.99f ? Vector3.forward : Vector3.up);

        /// <summary>Брусок сечением w×h между точками a и b.</summary>
        static void Beam(MeshBuilder mb, int sub, Vector3 a, Vector3 b, float w, float h)
        {
            Vector3 d = b - a;
            Box(mb, sub, (a + b) * 0.5f, new Vector3(w, h, d.magnitude), Along(d));
        }

        /// <summary>Труба радиуса r от a до b.</summary>
        static void Rod(MeshBuilder mb, int sub, Vector3 a, Vector3 b, float r, int segments = 8)
        {
            Vector3 d = b - a;
            mb.Cylinder(sub, a, r, d.magnitude, segments, Quaternion.FromToRotation(Vector3.up, d), true);
        }

        /// <summary>Круглая фара в плоскости XY, светит вдоль +Z (dir = −1 — назад).</summary>
        static void Headlight(MeshBuilder mb, Vector3 center, float r, float dir = 1f, int lens = Lamp)
        {
            var rot = dir > 0 ? AxisZ : Quaternion.Euler(-90f, 0f, 0f);
            mb.Cylinder(Frame, center - Vector3.forward * (0.06f * dir), r * 1.15f, 0.06f, 10, rot);
            mb.Cylinder(lens, center, r, 0.012f, 10, rot);
        }

        /// <summary>Крыло-дуга над колесом: n брусков по окружности радиуса rad вокруг оси, параллельной X (угол от +Z к +Y).</summary>
        static void FenderArc(MeshBuilder mb, int sub, Vector3 axle, float rad, float width, float fromDeg, float toDeg, int n, float thick = 0.03f)
        {
            float step = (toDeg - fromDeg) / n;
            float len = rad * Mathf.Abs(step) * Mathf.Deg2Rad * 1.06f;
            for (int i = 0; i < n; i++)
            {
                float a = (fromDeg + step * (i + 0.5f)) * Mathf.Deg2Rad;
                var radial = new Vector3(0f, Mathf.Sin(a), Mathf.Cos(a));
                var tangent = new Vector3(0f, Mathf.Cos(a), -Mathf.Sin(a));
                Box(mb, sub, axle + radial * rad, new Vector3(width, thick, len), Quaternion.LookRotation(tangent, radial));
            }
        }

        /// <summary>Четырёхугольник лицом наружу от точки inside.</summary>
        static void QuadOut(MeshBuilder mb, int sub, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 inside)
        {
            Vector3 n = Vector3.Cross(b - a, d - a);
            if (Vector3.Dot(n, (a + b + c + d) * 0.25f - inside) < 0f) mb.Quad(sub, d, c, b, a);
            else mb.Quad(sub, a, b, c, d);
        }

        static void TriOut(MeshBuilder mb, int sub, Vector3 a, Vector3 b, Vector3 c, Vector3 inside)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (Vector3.Dot(n, (a + b + c) / 3f - inside) < 0f) mb.Tri(sub, a, c, b);
            else mb.Tri(sub, a, b, c);
        }

        /// <summary>Кабина-«аквариум»: нижняя панель, остекление со стойками, крыша с козырьком.</summary>
        static void GlassCab(MeshBuilder mb, Vector3 floor, float panelWidth, float width, float length, float panelH, float glassH, float overhang, float roofThick)
        {
            Box(mb, Paint, floor + Vector3.up * (panelH * 0.5f), new Vector3(panelWidth, panelH, length));
            float yGlass = floor.y + panelH;
            Box(mb, Paint, new Vector3(floor.x, yGlass - 0.03f, floor.z), new Vector3(width, 0.06f, length));
            Box(mb, Glass, new Vector3(floor.x, yGlass + glassH * 0.5f, floor.z), new Vector3(width - 0.04f, glassH, length - 0.04f));
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz++)
                Box(mb, Paint, new Vector3(floor.x + sx * (width * 0.5f - 0.03f), yGlass + glassH * 0.5f, floor.z + sz * (length * 0.5f - 0.03f)),
                    new Vector3(0.07f, glassH, 0.07f));
            Box(mb, Paint2, new Vector3(floor.x, yGlass + glassH + roofThick * 0.5f, floor.z),
                new Vector3(width + 2f * overhang, roofThick, length + 2f * overhang));
        }

        /// <summary>
        /// Коробчатая балка по ломаной centers (в плоскости YZ): сечение w×h перпендикулярно средней касательной
        /// в каждой точке, соседние сечения соединены гранями, торцы закрыты. Так получается изогнутая стрела-«банан».
        /// </summary>
        static void Tube(MeshBuilder mb, int sub, Vector3[] centers, float[] widths, float[] heights)
        {
            int n = centers.Length;
            var rings = new Vector3[n][];
            var tangents = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 t = (centers[Mathf.Min(i + 1, n - 1)] - centers[Mathf.Max(i - 1, 0)]).normalized;
                Vector3 up = Vector3.Cross(t, Vector3.right).normalized;
                Vector3 r = Vector3.right * (widths[i] * 0.5f), u = up * (heights[i] * 0.5f);
                Vector3 c = centers[i];
                rings[i] = new[] { c - r - u, c + r - u, c + r + u, c - r + u };
                tangents[i] = t;
            }
            for (int i = 0; i + 1 < n; i++)
            {
                Vector3 inside = (centers[i] + centers[i + 1]) * 0.5f;
                for (int f = 0; f < 4; f++)
                {
                    int g = (f + 1) % 4;
                    QuadOut(mb, sub, rings[i][f], rings[i][g], rings[i + 1][g], rings[i + 1][f], inside);
                }
            }
            QuadOut(mb, sub, rings[0][0], rings[0][1], rings[0][2], rings[0][3], centers[0] + tangents[0] * 0.1f);
            QuadOut(mb, sub, rings[n - 1][0], rings[n - 1][1], rings[n - 1][2], rings[n - 1][3], centers[n - 1] - tangents[n - 1] * 0.1f);
        }

        /// <summary>
        /// Двусторонний изогнутый лист по профилю (y, z) от x0 до x1: сторона «от точки reference» — подмеш outer,
        /// обратная — inner. Профиль — Vector2(z, y).
        /// </summary>
        static void Sheet(MeshBuilder mb, int outer, int inner, Vector2[] profile, float x0, float x1, Vector3 reference)
        {
            for (int i = 0; i + 1 < profile.Length; i++)
            {
                Vector3 a = new(x0, profile[i].y, profile[i].x), b = new(x0, profile[i + 1].y, profile[i + 1].x);
                Vector3 c = new(x1, profile[i + 1].y, profile[i + 1].x), d = new(x1, profile[i].y, profile[i].x);
                Vector3 q = (a + b + c + d) * 0.25f;
                Vector3 refPoint = new(q.x, reference.y, reference.z);
                QuadOut(mb, outer, a, b, c, d, refPoint);
                QuadOut(mb, inner, a, b, c, d, 2f * q - refPoint);
            }
        }

        /// <summary>Двусторонняя плоская пластина в плоскости x = const: веер из точки center по замкнутому контуру (Vector2(z, y)).</summary>
        static void Plate(MeshBuilder mb, int sub, float x, Vector2[] outline, Vector2 center)
        {
            var c = new Vector3(x, center.y, center.x);
            for (int i = 0; i < outline.Length; i++)
            {
                Vector2 p = outline[i], q = outline[(i + 1) % outline.Length];
                Vector3 a = new(x, p.y, p.x), b = new(x, q.y, q.x);
                TriOut(mb, sub, c, a, b, c - Vector3.right);
                TriOut(mb, sub, c, a, b, c + Vector3.right);
            }
        }

        // ---------- Колёса ----------

        /// <summary>
        /// Экономное колесо грузовика, центр в начале координат, ось вращения — X. dualGap > 0 — сдвоенные шины: один
        /// широкий «каркас» шириной 2w + gap, протектор разбит на две дорожки. Обод и ступица видны с обеих сторон,
        /// крест на диске делает вращение заметным; грунтозацепы — поперечные бруски без нижней грани.
        /// </summary>
        static Mesh WheelMesh(string name, Material[] palette, out Material[] materials, float r, float w, int lugs, float lugH,
            float rimR, float dualGap = 0f, int segments = 14)
        {
            var mb = new MeshBuilder();
            float width = dualGap > 0f ? 2f * w + dualGap : w, core = r - lugH;
            mb.Cylinder(Tire, new Vector3(-width * 0.5f, 0f, 0f), core, width, segments, AxisX);
            mb.Cylinder(Rim, new Vector3(-width * 0.5f - 0.01f, 0f, 0f), rimR, width + 0.02f, 10, AxisX);
            mb.Cylinder(Steel, new Vector3(-width * 0.5f - 0.04f, 0f, 0f), rimR * 0.3f, width + 0.08f, 6, AxisX);
            for (int side = -1; side <= 1; side += 2)
            for (int k = 0; k < 2; k++)
                Box(mb, Frame, new Vector3(side * (width * 0.5f + 0.02f), 0f, 0f), new Vector3(0.02f, rimR * 1.7f, rimR * 0.16f),
                    Quaternion.AngleAxis(45f + 90f * k, Vector3.right));
            if (lugH <= 0f) return M.SaveMesh(mb.BuildCompact(name, palette, out materials), name);
            float lugT = Mathf.Max(0.04f, r * 0.1f), radius = core + lugH * 0.5f - 0.005f;
            for (int i = 0; i < lugs; i++)
            {
                var rot = Quaternion.AngleAxis(360f * i / lugs, Vector3.right);
                if (dualGap > 0f)
                    for (int s = -1; s <= 1; s += 2)
                        mb.Box(Tire, rot * new Vector3(s * (w + dualGap) * 0.5f, radius, 0f), new Vector3(w * 0.96f, lugH, lugT), rot);
                else
                    mb.Box(Tire, rot * new Vector3(0f, radius, 0f), new Vector3(w * 0.96f, lugH, lugT), rot);
            }
            return M.SaveMesh(mb.BuildCompact(name, palette, out materials), name);
        }

        // ---------- Объекты ----------

        static Renderer MeshChild(Transform parent, string name, Vector3 localPosition, Mesh mesh, Material[] materials)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            return renderer;
        }

        static Transform Marker(Transform parent, string name, Vector3 localPosition)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.localPosition = localPosition;
            return t;
        }

        /// <summary>Меш звена прямо на его пивоте (MeshFilter + MeshRenderer на самом объекте).</summary>
        static Renderer Attach(Transform target, MeshBuilder mb, string meshName, Material[] palette)
        {
            var mesh = M.SaveMesh(mb.BuildCompact(meshName, palette, out var materials), meshName);
            target.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = target.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            return renderer;
        }

        /// <summary>Добавляет рендереры подвижных звеньев во все уровни LODGroup тела.</summary>
        static void AddToLods(GameObject body, params Renderer[] extra)
        {
            var group = body.GetComponent<LODGroup>();
            var lods = group.GetLODs();
            for (int i = 0; i < lods.Length; i++)
            {
                var list = new List<Renderer>(lods[i].renderers);
                list.AddRange(extra);
                lods[i].renderers = list.ToArray();
            }
            group.SetLODs(lods);
            group.RecalculateBounds();
        }

        static GameObject Body(Transform root, string name, Material[] palette, MeshBuilder lod0, MeshBuilder lod1, float lod1Height, float cullHeight)
        {
            var body = BuildingFactory.Assemble(name, palette, lod0, lod1, lod1Height, cullHeight);
            body.name = "Body";
            body.transform.SetParent(root, false);
            return body;
        }

        // ---------- Гидроцилиндр ----------

        /// <summary>
        /// Гидроцилиндр «Ram_name»: ребёнок parentA, стоит в A и смотрит на B (как его ставит runtime). Ступени одной длины
        /// stageLength = d·lengthFactor (d — расстояние A–B в покое), радиус убывает от r0 (гильза) к r1 (шток).
        /// </summary>
        static RamRig Ram(string machine, string name, Transform parentA, Vector3 a, Transform parentB, Vector3 b, int count,
            float lengthFactor, float r0, float r1, Material[] palette, List<Renderer> renderers)
        {
            var anchorA = Marker(parentA, "RamA_" + name, a);
            var anchorB = Marker(parentB, "RamB_" + name, b);
            Vector3 pa = anchorA.position, pb = anchorB.position;
            float d = (pb - pa).magnitude, len = d * lengthFactor;
            var ram = new GameObject("Ram_" + name).transform;
            ram.SetParent(parentA, false);
            ram.SetPositionAndRotation(pa, Quaternion.LookRotation(pb - pa, parentA.up));
            var stages = new Transform[count];
            for (int k = 0; k < count; k++)
            {
                float t = count > 1 ? (float)k / (count - 1) : 0f;
                float r = Mathf.Lerp(r0, r1, t);
                var mb = new MeshBuilder();
                int sub = k == 0 ? Paint : Steel;
                mb.Cylinder(sub, Vector3.zero, r, len, k == 0 ? 10 : 8, AxisZ);
                if (k == 0)
                {
                    // Проушина гильзы и горловина.
                    Box(mb, Frame, new Vector3(0f, 0f, 0.02f), new Vector3(r * 1.2f, r * 2.2f, 0.12f));
                    mb.Cylinder(Frame, new Vector3(0f, 0f, len - 0.06f), r * 1.12f, 0.06f, 10, AxisZ);
                }
                else if (k == count - 1)
                    Box(mb, Frame, new Vector3(0f, 0f, len - 0.02f), new Vector3(r * 1.6f, r * 2.4f, 0.1f));
                else
                    mb.Cylinder(Frame, new Vector3(0f, 0f, len - 0.04f), r * 1.1f, 0.04f, 8, AxisZ);
                string meshName = $"Construction_Ram_{machine}_{name}_{k}";
                var mesh = M.SaveMesh(mb.BuildCompact(meshName, palette, out var mats), meshName);
                var stage = MeshChild(ram, "Stage" + k, new Vector3(0f, 0f, (d - len) * t), mesh, mats);
                renderers.Add(stage);
                stages[k] = stage.transform;
            }
            return new RamRig { ram = ram, anchorA = anchorA, anchorB = anchorB, stages = stages, stageLength = len };
        }

        // ---------- Гусеницы ----------

        /// <summary>
        /// Меш трака: башмак (width × 0,05 × 0,19) и грунтозацеп (width × 0,04 × 0,04) снаружи (+Y). Вершина грунтозацепа
        /// на y = tipY, чтобы трак нижней ветви (контур на высоте tipY = axleY − radius) касался земли ровно на y = 0.
        /// </summary>
        static Mesh TrackLinkMesh(string name, float width, float tipY, out Material[] materials)
        {
            var mb = new MeshBuilder();
            mb.Box(Track, new Vector3(0f, tipY - 0.065f, 0f), new Vector3(width, 0.05f, 0.19f), default, 1f, true);
            mb.Box(Track, new Vector3(0f, tipY - 0.02f, 0f), new Vector3(width, 0.04f, 0.04f), default, 1f, false);
            var palette = new Material[Track + 1];
            palette[Track] = TrackMat;
            return M.SaveMesh(mb.BuildCompact(name, palette, out materials), name);
        }

        /// <summary>Точка контура-«стадиона» на пути s (от низа сзади вперёд, вверх по передней дуге, назад по верху).</summary>
        static void TrackPoint(float s, float frontZ, float rearZ, float axleY, float radius, out Vector3 pos, out Vector3 tangent, out Vector3 normal)
        {
            float straight = frontZ - rearZ, arc = Mathf.PI * radius;
            if (s < straight)
            {
                pos = new Vector3(0f, axleY - radius, rearZ + s);
                tangent = Vector3.forward;
                normal = Vector3.down;
                return;
            }
            s -= straight;
            if (s < arc)
            {
                float a = s / radius;
                normal = new Vector3(0f, -Mathf.Cos(a), Mathf.Sin(a));
                tangent = new Vector3(0f, Mathf.Sin(a), Mathf.Cos(a));
                pos = new Vector3(0f, axleY, frontZ) + normal * radius;
                return;
            }
            s -= arc;
            if (s < straight)
            {
                pos = new Vector3(0f, axleY + radius, frontZ - s);
                tangent = Vector3.back;
                normal = Vector3.up;
                return;
            }
            s -= straight;
            float b = Mathf.Min(s / radius, Mathf.PI);
            normal = new Vector3(0f, Mathf.Cos(b), -Mathf.Sin(b));
            tangent = new Vector3(0f, -Mathf.Sin(b), -Mathf.Cos(b));
            pos = new Vector3(0f, axleY, rearZ) + normal * radius;
        }

        /// <summary>Пустой «TrackL/R» на (x, 0, 0) и N = round(периметр / pitch) траков, расставленных по контуру.</summary>
        static TrackRig BuildTrack(Transform root, string name, float x, Mesh linkMesh, Material[] mats, float frontZ, float rearZ, float axleY,
            float radius, float pitch)
        {
            var track = Marker(root, name, new Vector3(x, 0f, 0f));
            float perimeter = 2f * (frontZ - rearZ) + 2f * Mathf.PI * radius;
            int n = Mathf.RoundToInt(perimeter / pitch);
            float step = perimeter / n;
            var links = new Transform[n];
            for (int i = 0; i < n; i++)
            {
                TrackPoint(i * step, frontZ, rearZ, axleY, radius, out var pos, out var tangent, out var normal);
                var link = MeshChild(track, $"Link_{i:00}", pos, linkMesh, mats).transform;
                link.localRotation = Quaternion.LookRotation(tangent, normal);
                links[i] = link;
            }
            return new TrackRig { track = track, links = links, frontZ = frontZ, rearZ = rearZ, axleY = axleY, radius = radius, pitch = pitch };
        }

        /// <summary>
        /// Ходовая одной гусеницы (в Body): ведущая звёздочка сзади с бортовым редуктором внутрь, направляющее колесо спереди,
        /// опорные катки снизу, поддерживающие сверху, рама гусеницы. Катки касаются внутренней поверхности траков
        /// (на LinkThick − tipY внутрь от контура).
        /// </summary>
        static void Undercarriage(MeshBuilder mb, float x, float frontZ, float rearZ, float axleY, float radius, int rollers, int carriers,
            float rollerR)
        {
            float tipY = axleY - radius, inner = LinkThick - tipY;
            float wheelR = radius - inner - 0.015f, side = Mathf.Sign(x);
            // Звёздочка: диск, ступица, зубья.
            var sprocket = new Vector3(x, axleY, rearZ);
            mb.Cylinder(Frame, sprocket - Vector3.right * 0.11f, wheelR, 0.22f, 14, AxisX);
            mb.Cylinder(Steel, sprocket - Vector3.right * 0.16f, wheelR * 0.35f, 0.32f, 8, AxisX);
            for (int k = 0; k < 10; k++)
            {
                var rot = Quaternion.AngleAxis(36f * k + 18f, Vector3.right);
                Box(mb, Frame, sprocket + rot * new Vector3(0f, wheelR, 0f), new Vector3(0.12f, 0.07f, 0.08f), rot);
            }
            float hubX = side < 0f ? x + 0.11f : x - 0.43f;
            mb.Cylinder(Paint2, new Vector3(hubX, axleY, rearZ), wheelR * 0.75f, 0.32f, 12, AxisX);
            // Направляющее колесо (ленивец).
            var idler = new Vector3(x, axleY, frontZ);
            mb.Cylinder(Frame, idler - Vector3.right * 0.1f, wheelR - 0.01f, 0.2f, 14, AxisX);
            mb.Cylinder(Steel, idler - Vector3.right * 0.14f, wheelR * 0.4f, 0.28f, 8, AxisX);
            // Опорные катки и поддерживающие ролики.
            float rollerY = tipY + inner + rollerR;
            for (int i = 0; i < rollers; i++)
            {
                float z = Mathf.Lerp(rearZ + 0.45f, frontZ - 0.45f, rollers > 1 ? (float)i / (rollers - 1) : 0.5f);
                mb.Cylinder(Frame, new Vector3(x - 0.17f, rollerY, z), rollerR, 0.34f, 8, AxisX);
            }
            float carrierR = 0.075f, carrierY = axleY + radius - inner - carrierR;
            for (int i = 0; i < carriers; i++)
            {
                float z = carriers > 1 ? Mathf.Lerp(rearZ + 0.8f, frontZ - 0.8f, (float)i / (carriers - 1)) : (frontZ + rearZ) * 0.5f;
                mb.Cylinder(Frame, new Vector3(x - 0.1f, carrierY, z), carrierR, 0.2f, 8, AxisX);
                Box(mb, Frame, new Vector3(x - side * 0.12f, carrierY - 0.06f, z), new Vector3(0.06f, 0.12f, 0.1f));
            }
            // Рама гусеницы между звёздочкой и ленивцем.
            float frameTop = carrierY - carrierR - 0.06f, frameBottom = rollerY + 0.02f;
            Box(mb, Paint, new Vector3(x, (frameTop + frameBottom) * 0.5f, (frontZ + rearZ) * 0.5f + 0.05f),
                new Vector3(0.32f, frameTop - frameBottom, frontZ - rearZ - 0.5f));
        }

        // ---------- ЭО-4121 ----------

        /// <summary>
        /// Гусеничный экскаватор ЭО-4121 (~20 т): колея 2,4 м, башмак 0,6 м, длина гусеницы 4,26 м; поворотная
        /// платформа 2,8 × 3,6 с кабиной слева спереди; стрела-«банан» 5,2 м, рукоять 2,6 м, ковш ~1 м³ шириной 1,1 м.
        /// </summary>
        public static ExcavatorRig Excavator()
        {
            const float gauge = 2.4f, shoe = 0.6f, frontZ = 1.75f, rearZ = -1.75f, axleY = 0.42f, radius = 0.38f, pitch = 0.2f;
            const float boomLength = 5.2f, stickLength = 2.6f, bucketLength = 1.25f;
            var palette = Palette(M.Plain("Construction_EO_Yellow", new Color(0.96f, 0.6f, 0.07f), 0.45f),
                M.Plain("Construction_EO_Grey", new Color(0.3f, 0.31f, 0.32f), 0.4f, 0.2f), RimDark);
            var root = new GameObject("Excavator_EO4121");
            var renderers = new List<Renderer>();
            float tx = gauge * 0.5f;

            // Ходовая: гусеничные тележки, центральная рама, опорно-поворотное устройство.
            var mb = new MeshBuilder();
            for (int s = -1; s <= 1; s += 2)
                Undercarriage(mb, s * tx, frontZ, rearZ, axleY, radius, 6, 2, 0.12f);
            Box(mb, Frame, new Vector3(0f, 0.6f, 0f), new Vector3(1.7f, 0.5f, 1.9f));
            Box(mb, Frame, new Vector3(0f, 0.52f, 0f), new Vector3(2.2f, 0.3f, 0.8f));
            for (int s = -1; s <= 1; s += 2)
                Beam(mb, Frame, new Vector3(s * 0.8f, 0.75f, 0.9f), new Vector3(s * 1.0f, 0.5f, 1.3f), 0.25f, 0.2f);
            mb.Cylinder(Frame, new Vector3(0f, 0.85f, 0f), 0.95f, 0.15f, 16);

            var lod1 = new MeshBuilder();
            for (int s = -1; s <= 1; s += 2)
                Box(lod1, Track, new Vector3(s * tx, axleY, (frontZ + rearZ) * 0.5f), new Vector3(shoe, 2f * axleY, frontZ - rearZ + 2f * radius));
            Box(lod1, Frame, new Vector3(0f, 0.6f, 0f), new Vector3(1.8f, 0.5f, 1.9f));
            lod1.Cylinder(Frame, new Vector3(0f, 0.85f, 0f), 0.95f, 0.15f, 10);

            var body = Body(root.transform, "Construction_Excavator", palette, mb, lod1, 0.12f, 0.008f);
            var linkMesh = TrackLinkMesh("Construction_TrackLink", shoe, axleY - radius, out var linkMats);
            var left = BuildTrack(root.transform, "TrackL", -tx, linkMesh, linkMats, frontZ, rearZ, axleY, radius, pitch);
            var right = BuildTrack(root.transform, "TrackR", tx, linkMesh, linkMats, frontZ, rearZ, axleY, radius, pitch);

            // Звенья рабочего оборудования.
            var turret = Marker(root.transform, "Turret", new Vector3(0f, 1.0f, 0f));
            var boom = Marker(turret, "Boom", new Vector3(0.25f, 0.9f, 1.1f));
            var stick = Marker(boom, "Stick", new Vector3(0f, 0f, boomLength));
            var bucket = Marker(stick, "Bucket", new Vector3(0f, 0f, stickLength));

            renderers.Add(Attach(turret, ExcavatorTurret(), "Construction_Excavator_Turret", palette));
            renderers.Add(Attach(boom, ExcavatorBoom(), "Construction_Excavator_Boom", palette));
            renderers.Add(Attach(stick, ExcavatorStick(), "Construction_Excavator_Stick", palette));
            renderers.Add(Attach(bucket, ExcavatorBucket(), "Construction_Excavator_Bucket", palette));

            var cameraTarget = Marker(turret, "CameraTarget", new Vector3(-0.6f, 2.2f, 0.8f));
            var tip = Marker(bucket, "BucketTip", new Vector3(0f, 0f, bucketLength));
            var mouth = Marker(bucket, "BucketMouth", new Vector3(0f, -0.3f, 0.65f));
            var fill = Marker(bucket, "BucketFill", new Vector3(0f, 0.45f, 0.62f));
            fill.localRotation = Quaternion.Euler(180f, 0f, 0f);

            var rams = new[]
            {
                Ram("EO", "Boom", turret, new Vector3(0.25f, 0.35f, 1.7f), boom, new Vector3(0f, -0.35f, 2.1f), 2, 0.7f, 0.11f, 0.065f, palette, renderers),
                Ram("EO", "Stick", boom, new Vector3(0f, 0.75f, 2.4f), stick, new Vector3(0f, 0.45f, -0.55f), 2, 0.7f, 0.1f, 0.06f, palette, renderers),
                Ram("EO", "Bucket", stick, new Vector3(0f, 0.4f, 0.4f), bucket, new Vector3(0f, 0.55f, 0.15f), 2, 0.7f, 0.085f, 0.05f, palette, renderers),
            };
            AddToLods(body, renderers.ToArray());

            BuildingFactory.AddBox(root, new Vector3(0f, 0.43f, 0f), new Vector3(3.0f, 0.85f, 4.4f));
            BuildingFactory.AddBox(turret.gameObject, new Vector3(0f, 0.95f, -0.1f), new Vector3(2.8f, 1.9f, 3.8f));
            BuildingFactory.AddBox(boom.gameObject, new Vector3(0f, 0.25f, 2.6f), new Vector3(0.5f, 0.7f, 5.0f));
            BuildingFactory.AddBox(stick.gameObject, new Vector3(0f, 0f, 1.15f), new Vector3(0.4f, 0.55f, 2.9f));
            BuildingFactory.AddBox(bucket.gameObject, new Vector3(0f, 0.7f, 0.55f), new Vector3(1.1f, 0.08f, 1.1f));
            for (int s = -1; s <= 1; s += 2)
                BuildingFactory.AddBox(bucket.gameObject, new Vector3(s * 0.55f, 0.37f, 0.6f), new Vector3(0.06f, 0.75f, 1.2f));

            return new ExcavatorRig
            {
                root = root, turret = turret, boom = boom, stick = stick, bucket = bucket, bucketTip = tip, bucketMouth = mouth,
                bucketFill = fill, cameraTarget = cameraTarget, boomLength = boomLength, stickLength = stickLength,
                bucketLength = bucketLength, left = left, right = right, gauge = gauge, rams = rams,
            };
        }

        /// <summary>Поворотная платформа: настил, противовес, капот двигателя, бак, кабина слева, кронштейны стрелы и цилиндра.</summary>
        static MeshBuilder ExcavatorTurret()
        {
            var t = new MeshBuilder();
            t.Cylinder(Frame, Vector3.zero, 0.9f, 0.08f, 16);
            Box(t, Paint, new Vector3(0f, 0.19f, -0.1f), new Vector3(2.8f, 0.22f, 3.6f));
            // Противовес со скосом сверху.
            Box(t, Paint, new Vector3(0f, 0.77f, -1.75f), new Vector3(2.8f, 0.94f, 0.5f));
            Box(t, Paint, new Vector3(0f, 1.27f, -1.7f), new Vector3(2.6f, 0.08f, 0.42f));
            for (int s = -1; s <= 1; s += 2)
                Box(t, Tail, new Vector3(s * 1.2f, 1.0f, -2.005f), new Vector3(0.14f, 0.08f, 0.02f));
            // Капот двигателя с жалюзи справа, воздушный фильтр и выхлоп.
            Box(t, Paint, new Vector3(0.2f, 0.85f, -0.75f), new Vector3(2.4f, 1.1f, 1.5f));
            Box(t, Paint2, new Vector3(0.35f, 1.41f, -0.8f), new Vector3(1.6f, 0.03f, 1.1f));
            for (int i = 0; i < 6; i++)
                Box(t, Frame, new Vector3(1.402f, 0.85f, -1.32f + i * 0.22f), new Vector3(0.01f, 0.6f, 0.08f));
            t.Cylinder(Frame, new Vector3(0.4f, 1.4f, -0.3f), 0.13f, 0.3f, 8);
            Rod(t, Frame, new Vector3(0.95f, 1.4f, -0.35f), new Vector3(0.95f, 2.05f, -0.35f), 0.05f, 8);
            // Поручни по правому краю капота.
            foreach (float z in new[] { -1.35f, -0.15f })
                Rod(t, Warn, new Vector3(1.36f, 1.4f, z), new Vector3(1.36f, 1.75f, z), 0.02f, 4);
            Rod(t, Warn, new Vector3(1.36f, 1.75f, -1.37f), new Vector3(1.36f, 1.75f, -0.13f), 0.02f, 4);
            // Гидробак и ящик справа спереди.
            Box(t, Paint, new Vector3(1.0f, 0.8f, 0.9f), new Vector3(0.75f, 1.0f, 1.2f));
            t.Cylinder(Frame, new Vector3(1.0f, 1.3f, 1.1f), 0.1f, 0.06f, 8);
            // Кабина машиниста слева спереди: верх ≈ 3,05 м от земли, фары на крыше.
            GlassCab(t, new Vector3(-0.8f, 0.3f, 1.1f), 0.95f, 0.95f, 1.6f, 0.55f, 1.1f, 0.04f, 0.1f);
            for (int s = -1; s <= 1; s += 2)
                Headlight(t, new Vector3(-0.8f + s * 0.3f, 2.0f, 1.92f), 0.06f);
            Box(t, Frame, new Vector3(-1.3f, 0.32f, 0.55f), new Vector3(0.2f, 0.04f, 0.3f));
            // Кронштейн пяты стрелы и палец.
            for (int s = -1; s <= 1; s += 2)
                Box(t, Paint, new Vector3(0.25f + s * 0.27f, 0.7f, 1.1f), new Vector3(0.06f, 0.85f, 0.7f));
            Rod(t, Steel, new Vector3(-0.08f, 0.9f, 1.1f), new Vector3(0.58f, 0.9f, 1.1f), 0.07f, 8);
            // Кронштейн цилиндра стрелы на передней кромке.
            for (int s = -1; s <= 1; s += 2)
                Box(t, Paint, new Vector3(0.25f + s * 0.14f, 0.38f, 1.7f), new Vector3(0.05f, 0.26f, 0.3f));
            Rod(t, Steel, new Vector3(0.07f, 0.35f, 1.7f), new Vector3(0.43f, 0.35f, 1.7f), 0.045f, 6);
            return t;
        }

        /// <summary>Стрела-«банан»: коробка переменного сечения, изогнутая вверх, бобышки шарниров, кронштейны цилиндров, рукава.</summary>
        static MeshBuilder ExcavatorBoom()
        {
            var b = new MeshBuilder();
            Tube(b, Paint, new[]
            {
                new Vector3(0f, 0f, -0.15f), new Vector3(0f, 0.25f, 0.8f), new Vector3(0f, 0.5f, 2.08f),
                new Vector3(0f, 0.25f, 3.6f), new Vector3(0f, 0f, 5.25f),
            }, new[] { 0.42f, 0.45f, 0.45f, 0.45f, 0.4f }, new[] { 0.42f, 0.55f, 0.65f, 0.5f, 0.4f });
            Rod(b, Frame, new Vector3(-0.26f, 0f, 0f), new Vector3(0.26f, 0f, 0f), 0.15f, 10);
            Rod(b, Frame, new Vector3(-0.24f, 0f, 5.2f), new Vector3(0.24f, 0f, 5.2f), 0.13f, 10);
            // Кронштейн штока цилиндра стрелы (снизу) и гильзы цилиндра рукояти (сверху).
            for (int s = -1; s <= 1; s += 2)
            {
                Box(b, Paint, new Vector3(s * 0.13f, -0.1f, 2.1f), new Vector3(0.05f, 0.6f, 0.35f));
                Box(b, Paint, new Vector3(s * 0.13f, 0.7f, 2.4f), new Vector3(0.05f, 0.3f, 0.35f));
            }
            Rod(b, Steel, new Vector3(-0.17f, -0.35f, 2.1f), new Vector3(0.17f, -0.35f, 2.1f), 0.045f, 6);
            Rod(b, Steel, new Vector3(-0.17f, 0.75f, 2.4f), new Vector3(0.17f, 0.75f, 2.4f), 0.045f, 6);
            // Рукава гидравлики по правому боку.
            Rod(b, Frame, new Vector3(0.24f, 0.15f, 0.4f), new Vector3(0.24f, 0.55f, 2.1f), 0.025f, 4);
            Rod(b, Frame, new Vector3(0.24f, 0.55f, 2.1f), new Vector3(0.24f, 0.15f, 4.8f), 0.025f, 4);
            return b;
        }

        /// <summary>Рукоять: коробка с «пяткой» за шарниром, бобышки, кронштейны цилиндров.</summary>
        static MeshBuilder ExcavatorStick()
        {
            var s = new MeshBuilder();
            Tube(s, Paint, new[] { new Vector3(0f, 0.12f, -0.7f), new Vector3(0f, 0.02f, 0.3f), new Vector3(0f, 0f, 2.72f) },
                new[] { 0.35f, 0.35f, 0.33f }, new[] { 0.5f, 0.55f, 0.35f });
            Rod(s, Frame, new Vector3(-0.2f, 0f, 0f), new Vector3(0.2f, 0f, 0f), 0.13f, 10);
            Rod(s, Frame, new Vector3(-0.19f, 0f, 2.6f), new Vector3(0.19f, 0f, 2.6f), 0.11f, 10);
            for (int k = -1; k <= 1; k += 2)
            {
                Box(s, Paint, new Vector3(k * 0.12f, 0.38f, -0.55f), new Vector3(0.05f, 0.3f, 0.3f));
                Box(s, Paint, new Vector3(k * 0.12f, 0.33f, 0.4f), new Vector3(0.05f, 0.25f, 0.3f));
            }
            Rod(s, Steel, new Vector3(-0.16f, 0.45f, -0.55f), new Vector3(0.16f, 0.45f, -0.55f), 0.045f, 6);
            Rod(s, Steel, new Vector3(-0.16f, 0.4f, 0.4f), new Vector3(0.16f, 0.4f, 0.4f), 0.04f, 6);
            return s;
        }

        /// <summary>
        /// Ковш: спинка-дуга со стороны +Y от шарнира до кромки, щёки по бокам, зев открыт в −Y; на кромке 5 зубьев,
        /// кончик среднего — ровно в (0, 0, 1,25).
        /// </summary>
        static MeshBuilder ExcavatorBucket()
        {
            var b = new MeshBuilder();
            Vector2[] profile =
            {
                new(0f, 0f), new(-0.02f, 0.28f), new(0.1f, 0.55f), new(0.32f, 0.74f), new(0.6f, 0.8f),
                new(0.87f, 0.7f), new(1.04f, 0.5f), new(1.13f, 0.28f), new(1.17f, 0.14f),
            };
            const float hw = 0.55f;
            Sheet(b, Paint, Frame, profile, -hw, hw, new Vector3(0f, 0.38f, 0.6f));
            for (int s = -1; s <= 1; s += 2)
                Plate(b, Paint, s * hw, profile, new Vector2(0.6f, 0.38f));
            // Режущая кромка и зубья вдоль касательной к концу спинки.
            Vector3 edgeDir = new Vector3(0f, -0.17f, 0.13f);
            Box(b, Steel, new Vector3(0f, 0.15f, 1.15f), new Vector3(1.14f, 0.04f, 0.14f), Along(edgeDir));
            for (int i = 0; i < 5; i++)
            {
                float x = -0.44f + 0.22f * i;
                Beam(b, Steel, new Vector3(x, 0.17f, 1.12f), new Vector3(x, 0f, 1.25f), 0.09f, 0.05f);
            }
            // Проушины шарнира и тяги, пальцы.
            for (int s = -1; s <= 1; s += 2)
            {
                Box(b, Paint, new Vector3(s * 0.2f, 0.05f, 0.02f), new Vector3(0.05f, 0.3f, 0.3f));
                Box(b, Paint, new Vector3(s * 0.12f, 0.52f, 0.15f), new Vector3(0.05f, 0.22f, 0.25f));
            }
            Rod(b, Steel, new Vector3(-0.24f, 0f, 0f), new Vector3(0.24f, 0f, 0f), 0.05f, 6);
            Rod(b, Steel, new Vector3(-0.16f, 0.55f, 0.15f), new Vector3(0.16f, 0.55f, 0.15f), 0.04f, 6);
            return b;
        }

        // ---------- Т-130 ----------

        /// <summary>
        /// Гусеничный бульдозер Т-130 (~14 т): колея 1,88 м, башмак 0,5 м; капот с радиатором спереди, кабина над задней
        /// частью, бак и рыхлитель сзади. Отвал 3,2 × 1,1 м на толкающих брусьях, поднимается двумя цилиндрами.
        /// </summary>
        public static BulldozerRig Bulldozer()
        {
            const float gauge = 1.88f, shoe = 0.5f, frontZ = 1.25f, rearZ = -1.35f, axleY = 0.42f, radius = 0.4f, pitch = 0.2f;
            var palette = Palette(M.Plain("Construction_T130_Yellow", new Color(0.95f, 0.74f, 0.1f), 0.45f),
                M.Plain("Construction_T130_Dark", new Color(0.22f, 0.22f, 0.22f), 0.4f, 0.2f), RimDark);
            var root = new GameObject("Bulldozer_T130");
            var renderers = new List<Renderer>();
            float tx = gauge * 0.5f;

            var mb = new MeshBuilder();
            for (int s = -1; s <= 1; s += 2)
            {
                Undercarriage(mb, s * tx, frontZ, rearZ, axleY, radius, 5, 2, 0.13f);
                // Полки над гусеницами, цапфы толкающих брусьев, кронштейны цилиндров подъёма.
                Box(mb, Paint, new Vector3(s * tx, 0.9f, -0.1f), new Vector3(shoe + 0.08f, 0.04f, 3.1f));
                Rod(mb, Frame, new Vector3(s * 1.0f, 0.55f, -0.3f), new Vector3(s * 1.22f, 0.55f, -0.3f), 0.09f, 8);
                Box(mb, Frame, new Vector3(s * 0.68f, 1.55f, 1.55f), new Vector3(0.24f, 0.18f, 0.18f));
                Rod(mb, Steel, new Vector3(s * 0.62f, 1.55f, 1.55f), new Vector3(s * 0.84f, 1.55f, 1.55f), 0.04f, 6);
            }
            // Корпус между гусеницами.
            Box(mb, Frame, new Vector3(0f, 0.6f, -0.1f), new Vector3(1.2f, 0.6f, 3.0f));
            // Капот, радиатор с решёткой и облицовкой.
            Box(mb, Paint, new Vector3(0f, 1.32f, 0.88f), new Vector3(1.1f, 0.85f, 1.45f));
            Box(mb, Paint, new Vector3(0f, 1.76f, 0.88f), new Vector3(0.95f, 0.04f, 1.4f));
            for (int s = -1; s <= 1; s += 2)
            for (int i = 0; i < 5; i++)
                Box(mb, Frame, new Vector3(s * 0.552f, 1.35f, 0.4f + i * 0.2f), new Vector3(0.01f, 0.45f, 0.07f));
            Box(mb, Paint, new Vector3(0f, 1.3f, 1.62f), new Vector3(1.2f, 0.95f, 0.06f));
            Box(mb, Frame, new Vector3(0f, 1.3f, 1.655f), new Vector3(0.95f, 0.75f, 0.02f));
            for (int i = 0; i < 6; i++)
                Box(mb, Paint2, new Vector3(0f, 0.98f + i * 0.13f, 1.67f), new Vector3(0.92f, 0.035f, 0.02f));
            for (int s = -1; s <= 1; s += 2)
                Headlight(mb, new Vector3(s * 0.45f, 1.88f, 1.55f), 0.07f);
            // Выхлопная труба и воздухоочиститель на капоте.
            Rod(mb, Frame, new Vector3(0.3f, 1.75f, 1.0f), new Vector3(0.3f, 2.6f, 1.0f), 0.06f, 8);
            mb.Cylinder(Frame, new Vector3(-0.3f, 1.75f, 0.9f), 0.11f, 0.45f, 8);
            mb.Cylinder(Steel, new Vector3(-0.3f, 2.2f, 0.9f), 0.16f, 0.1f, 10);
            // Кабина с каркасом над задней частью (крыша ≈ 2,94 м).
            GlassCab(mb, new Vector3(0f, 0.92f, -0.55f), 1.6f, 1.6f, 1.45f, 0.65f, 1.25f, 0.05f, 0.12f);
            for (int s = -1; s <= 1; s += 2)
            {
                Headlight(mb, new Vector3(s * 0.55f, 2.75f, 0.2f), 0.06f);
                Headlight(mb, new Vector3(s * 0.55f, 2.75f, -1.3f), 0.06f, -1f);
            }
            // Топливный бак, фонари.
            Box(mb, Paint, new Vector3(0f, 1.2f, -1.5f), new Vector3(1.3f, 0.6f, 0.4f));
            mb.Cylinder(Frame, new Vector3(0.4f, 1.5f, -1.5f), 0.07f, 0.06f, 8);
            for (int s = -1; s <= 1; s += 2)
                Box(mb, Tail, new Vector3(s * 0.55f, 1.2f, -1.705f), new Vector3(0.12f, 0.08f, 0.02f));
            // Рыхлитель-клык сзади (поднят): рама, тяги, балка, стойка с наконечником.
            Box(mb, Frame, new Vector3(0f, 0.75f, -1.75f), new Vector3(1.2f, 0.28f, 0.3f));
            for (int s = -1; s <= 1; s += 2)
                Beam(mb, Frame, new Vector3(s * 0.4f, 0.65f, -1.85f), new Vector3(s * 0.35f, 0.85f, -2.3f), 0.1f, 0.12f);
            Box(mb, Paint, new Vector3(0f, 0.85f, -2.35f), new Vector3(1.0f, 0.22f, 0.22f));
            Beam(mb, Paint, new Vector3(0f, 1.0f, -2.38f), new Vector3(0f, 0.35f, -2.55f), 0.09f, 0.28f);
            Beam(mb, Steel, new Vector3(0f, 0.38f, -2.55f), new Vector3(0f, 0.22f, -2.42f), 0.09f, 0.1f);

            var lod1 = new MeshBuilder();
            for (int s = -1; s <= 1; s += 2)
                Box(lod1, Track, new Vector3(s * tx, axleY, (frontZ + rearZ) * 0.5f), new Vector3(shoe, 2f * axleY, frontZ - rearZ + 2f * radius));
            Box(lod1, Frame, new Vector3(0f, 0.6f, -0.1f), new Vector3(1.2f, 0.6f, 3.0f));
            Box(lod1, Paint, new Vector3(0f, 1.32f, 0.9f), new Vector3(1.1f, 0.85f, 1.5f));
            Box(lod1, Paint, new Vector3(0f, 1.245f, -0.55f), new Vector3(1.6f, 0.65f, 1.45f));
            Box(lod1, Glass, new Vector3(0f, 2.195f, -0.55f), new Vector3(1.58f, 1.25f, 1.43f));
            Box(lod1, Paint2, new Vector3(0f, 2.88f, -0.55f), new Vector3(1.7f, 0.12f, 1.55f));
            Box(lod1, Paint, new Vector3(0f, 1.2f, -1.5f), new Vector3(1.3f, 0.6f, 0.4f));

            var body = Body(root.transform, "Construction_Bulldozer", palette, mb, lod1, 0.12f, 0.008f);
            var linkMesh = TrackLinkMesh("Construction_TrackLink_Dozer", shoe, axleY - radius, out var linkMats);
            var left = BuildTrack(root.transform, "TrackL", -tx, linkMesh, linkMats, frontZ, rearZ, axleY, radius, pitch);
            var right = BuildTrack(root.transform, "TrackR", tx, linkMesh, linkMats, frontZ, rearZ, axleY, radius, pitch);

            // Толкающие брусья (Blade) и отвал (BladeTilt).
            var blade = Marker(root.transform, "Blade", new Vector3(0f, 0.55f, -0.3f));
            var bladeTilt = Marker(blade, "BladeTilt", new Vector3(0f, 0f, 2.95f));
            var arms = new MeshBuilder();
            for (int s = -1; s <= 1; s += 2)
            {
                Beam(arms, Paint, new Vector3(s * 1.27f, 0f, -0.05f), new Vector3(s * 1.27f, -0.25f, 2.77f), 0.14f, 0.22f);
                Rod(arms, Frame, new Vector3(s * 1.18f, 0f, 0f), new Vector3(s * 1.38f, 0f, 0f), 0.12f, 10);
                Beam(arms, Frame, new Vector3(s * 1.25f, -0.13f, 1.3f), new Vector3(s * 0.6f, -0.3f, 2.74f), 0.08f, 0.08f);
            }
            renderers.Add(Attach(blade, arms, "Construction_Bulldozer_Arms", palette));
            renderers.Add(Attach(bladeTilt, DozerBlade(), "Construction_Bulldozer_Blade", palette));
            var edge = Marker(bladeTilt, "BladeEdge", new Vector3(0f, -0.55f, 0.15f));
            var cameraTarget = Marker(root.transform, "CameraTarget", new Vector3(0f, 2.2f, -0.4f));

            var rams = new[]
            {
                Ram("T130", "BladeL", root.transform, new Vector3(-0.75f, 1.55f, 1.55f), bladeTilt, new Vector3(-0.75f, 0.35f, -0.2f), 2, 0.7f, 0.09f, 0.055f, palette, renderers),
                Ram("T130", "BladeR", root.transform, new Vector3(0.75f, 1.55f, 1.55f), bladeTilt, new Vector3(0.75f, 0.35f, -0.2f), 2, 0.7f, 0.09f, 0.055f, palette, renderers),
            };
            AddToLods(body, renderers.ToArray());

            BuildingFactory.AddBox(root, new Vector3(0f, 1.05f, -0.05f), new Vector3(2.4f, 2.1f, 3.4f));
            BuildingFactory.AddBox(bladeTilt.gameObject, Vector3.zero, new Vector3(3.2f, 1.1f, 0.35f));

            return new BulldozerRig
            {
                root = root, blade = blade, bladeTilt = bladeTilt, bladeEdge = edge, cameraTarget = cameraTarget,
                left = left, right = right, gauge = gauge, rams = rams,
            };
        }

        /// <summary>Отвал: изогнутый лист 3,2 × 1,1 (вогнут вперёд), нож внизу спереди, боковые щёки, рёбра и кронштейны сзади.</summary>
        static MeshBuilder DozerBlade()
        {
            var b = new MeshBuilder();
            Vector2[] profile = { new(0.15f, -0.55f), new(0f, -0.35f), new(-0.08f, -0.12f), new(-0.08f, 0.12f), new(-0.02f, 0.35f), new(0.1f, 0.55f) };
            const float hw = 1.6f;
            Sheet(b, Paint, Paint, profile, -hw, hw, new Vector3(0f, 0f, -3f));
            // Нож, угловые ножи, верхний козырёк.
            Beam(b, Steel, new Vector3(-hw, -0.49f, 0.125f), new Vector3(hw, -0.49f, 0.125f), 0.05f, 0.12f);
            for (int s = -1; s <= 1; s += 2)
                Box(b, Steel, new Vector3(s * 1.5f, -0.44f, 0.1f), new Vector3(0.2f, 0.2f, 0.06f));
            Beam(b, Paint2, new Vector3(-hw, 0.55f, 0.09f), new Vector3(hw, 0.55f, 0.09f), 0.12f, 0.05f);
            // Боковые щёки: профиль листа + задняя кромка.
            var outline = new List<Vector2>(profile) { new(-0.3f, 0.45f), new(-0.3f, -0.45f) };
            for (int s = -1; s <= 1; s += 2)
                Plate(b, Paint, s * hw, outline.ToArray(), new Vector2(-0.16f, 0f));
            // Задние балки и рёбра.
            Beam(b, Paint, new Vector3(-1.5f, 0.25f, -0.16f), new Vector3(1.5f, 0.25f, -0.16f), 0.14f, 0.22f);
            Beam(b, Paint, new Vector3(-1.5f, -0.3f, -0.12f), new Vector3(1.5f, -0.3f, -0.12f), 0.14f, 0.2f);
            for (int i = 0; i < 5; i++)
                Box(b, Paint, new Vector3(-1.2f + 0.6f * i, 0f, -0.17f), new Vector3(0.06f, 0.95f, 0.1f));
            // Кронштейны штоков цилиндров и толкающих брусьев.
            for (int s = -1; s <= 1; s += 2)
            {
                Box(b, Frame, new Vector3(s * 0.75f, 0.33f, -0.24f), new Vector3(0.16f, 0.16f, 0.16f));
                Box(b, Frame, new Vector3(s * 1.27f, -0.25f, -0.22f), new Vector3(0.2f, 0.24f, 0.2f));
            }
            return b;
        }

        // ---------- КамАЗ-5511 ----------

        /// <summary>
        /// Самосвал КамАЗ-5511 (6×4): кабина над двигателем, база 2,84 + 1,32 м (центр тележки — z = 0), колёса R 0,53,
        /// задние сдвоенные. Кузов 4,5 × 2,3 м опрокидывается назад телескопическим цилиндром, задний борт откидной.
        /// </summary>
        public static DumpTruckRig DumpTruck()
        {
            const float r = 0.53f;
            var palette = Palette(M.Plain("Construction_KamAZ_Orange", new Color(0.93f, 0.42f, 0.08f), 0.5f),
                M.Plain("Construction_KamAZ_BedGrey", new Color(0.42f, 0.44f, 0.45f), 0.35f, 0.25f),
                M.Plain("Construction_KamAZ_Rim", new Color(0.62f, 0.62f, 0.6f), 0.35f, 0.3f),
                M.Plain("Construction_Chrome_Light", new Color(0.85f, 0.85f, 0.83f), 0.6f, 0.5f));
            var root = new GameObject("DumpTruck_KamAZ5511");
            var renderers = new List<Renderer>();

            var mb = new MeshBuilder();
            // Рама, поперечины, мосты, рессоры.
            for (int s = -1; s <= 1; s += 2)
            {
                Box(mb, Frame, new Vector3(s * 0.45f, 0.97f, 1.45f), new Vector3(0.12f, 0.26f, 7.0f));
                Box(mb, Frame, new Vector3(s * 0.45f, 0.72f, 3.5f), new Vector3(0.09f, 0.08f, 1.4f));
                Box(mb, Frame, new Vector3(s * 0.45f, 0.78f, 0f), new Vector3(0.1f, 0.1f, 1.6f));
            }
            foreach (float z in new[] { -2.0f, -1.2f, 0f, 2.6f, 4.8f })
                Box(mb, Frame, new Vector3(0f, 0.97f, z), new Vector3(0.9f, 0.2f, 0.1f));
            Box(mb, Frame, new Vector3(0f, r, 3.5f), new Vector3(1.75f, 0.14f, 0.14f));
            foreach (float z in new[] { -0.66f, 0.66f })
            {
                Box(mb, Frame, new Vector3(0f, r, z), new Vector3(1.55f, 0.18f, 0.18f));
                Box(mb, Frame, new Vector3(0f, r, z), new Vector3(0.45f, 0.38f, 0.38f));
            }
            Box(mb, Frame, new Vector3(0f, 1.0f, 4.1f), new Vector3(0.9f, 0.55f, 1.5f));
            // Кабина над двигателем (z 3,1…5,0): низ, верх с остеклением, крыша с фонарями.
            Box(mb, Paint, new Vector3(0f, 1.65f, 4.05f), new Vector3(2.5f, 0.9f, 1.9f));
            Box(mb, Paint, new Vector3(0f, 2.475f, 4.02f), new Vector3(2.44f, 0.75f, 1.84f));
            Box(mb, Paint, new Vector3(0f, 2.925f, 3.98f), new Vector3(2.36f, 0.15f, 1.8f));
            Box(mb, Glass, new Vector3(0f, 2.47f, 4.945f), new Vector3(2.2f, 0.62f, 0.02f));
            Box(mb, Paint, new Vector3(0f, 2.47f, 4.955f), new Vector3(0.06f, 0.64f, 0.02f));
            Box(mb, Glass, new Vector3(0f, 2.5f, 3.095f), new Vector3(1.0f, 0.4f, 0.02f));
            for (int s = -1; s <= 1; s += 2)
            {
                Box(mb, Glass, new Vector3(s * 1.225f, 2.5f, 4.45f), new Vector3(0.02f, 0.55f, 0.8f));
                Box(mb, Frame, new Vector3(s * 1.252f, 1.65f, 3.8f), new Vector3(0.01f, 0.85f, 0.02f));
                // Зеркала, ступени, подножка.
                Rod(mb, Frame, new Vector3(s * 1.24f, 2.3f, 4.7f), new Vector3(s * 1.5f, 2.35f, 4.85f), 0.015f, 4);
                Box(mb, Frame, new Vector3(s * 1.52f, 2.25f, 4.85f), new Vector3(0.04f, 0.35f, 0.18f));
                Box(mb, Frame, new Vector3(s * 1.15f, 0.62f, 4.3f), new Vector3(0.25f, 0.04f, 0.35f));
                Box(mb, Frame, new Vector3(s * 1.15f, 0.95f, 4.3f), new Vector3(0.25f, 0.04f, 0.35f));
                // Крылья передних колёс.
                FenderArc(mb, Frame, new Vector3(s * 1.0f, r, 3.5f), 0.62f, 0.42f, 15f, 165f, 7);
            }
            for (int i = -1; i <= 1; i++)
                Box(mb, Lamp, new Vector3(i * 0.3f, 3.01f, 4.82f), new Vector3(0.14f, 0.05f, 0.06f));
            // Облицовка: решётка с горизонтальными планками и эмблема.
            Box(mb, Frame, new Vector3(0f, 1.72f, 5.005f), new Vector3(1.6f, 0.5f, 0.02f));
            for (int i = 0; i < 4; i++)
                Box(mb, Accent, new Vector3(0f, 1.53f + i * 0.125f, 5.02f), new Vector3(1.55f, 0.05f, 0.02f));
            Box(mb, Accent, new Vector3(0f, 2.02f, 5.01f), new Vector3(0.55f, 0.08f, 0.02f));
            // Бампер с фарами и указателями.
            Box(mb, Frame, new Vector3(0f, 0.9f, 5.08f), new Vector3(2.5f, 0.4f, 0.2f));
            for (int s = -1; s <= 1; s += 2)
            {
                Headlight(mb, new Vector3(s * 0.85f, 0.95f, 5.2f), 0.09f);
                Box(mb, Lamp, new Vector3(s * 1.12f, 0.95f, 5.185f), new Vector3(0.14f, 0.08f, 0.02f));
            }
            // Площадка за кабиной, воздухозаборник, бак, аккумуляторы.
            Box(mb, Frame, new Vector3(0f, 1.14f, 2.8f), new Vector3(2.2f, 0.04f, 0.55f));
            Rod(mb, Frame, new Vector3(1.05f, 1.16f, 2.95f), new Vector3(1.05f, 2.9f, 2.95f), 0.1f, 8);
            Box(mb, Steel, new Vector3(-1.0f, 0.85f, 2.0f), new Vector3(0.45f, 0.5f, 1.0f));
            Box(mb, Frame, new Vector3(1.0f, 0.82f, 2.0f), new Vector3(0.4f, 0.4f, 0.6f));
            // Крылья задней тележки и брызговики.
            for (int s = -1; s <= 1; s += 2)
            {
                Box(mb, Frame, new Vector3(s * 0.93f, 1.17f, 0f), new Vector3(0.66f, 0.04f, 2.6f));
                Box(mb, Tire, new Vector3(s * 0.93f, 0.55f, -1.32f), new Vector3(0.6f, 0.55f, 0.02f));
                // Шарниры кузова, задний бампер, фонари.
                Box(mb, Frame, new Vector3(s * 0.45f, 1.27f, -1.9f), new Vector3(0.14f, 0.3f, 0.25f));
                Beam(mb, Frame, new Vector3(s * 0.45f, 0.9f, -2.0f), new Vector3(s * 0.45f, 0.55f, -2.3f), 0.08f, 0.08f);
                Box(mb, Tail, new Vector3(s * 0.85f, 0.63f, -2.37f), new Vector3(0.2f, 0.08f, 0.03f));
            }
            Box(mb, Frame, new Vector3(0f, 0.55f, -2.3f), new Vector3(2.0f, 0.12f, 0.12f));
            // Опора гидроцилиндра кузова.
            Box(mb, Frame, new Vector3(0f, 0.88f, 1.35f), new Vector3(0.9f, 0.14f, 0.22f));

            var lod1 = new MeshBuilder();
            Box(lod1, Frame, new Vector3(0f, 0.95f, 1.45f), new Vector3(0.9f, 0.3f, 7.0f));
            Box(lod1, Paint, new Vector3(0f, 1.65f, 4.05f), new Vector3(2.5f, 0.9f, 1.9f));
            Box(lod1, Paint, new Vector3(0f, 2.475f, 4.02f), new Vector3(2.44f, 0.75f, 1.84f));
            Box(lod1, Glass, new Vector3(0f, 2.47f, 4.1f), new Vector3(2.46f, 0.62f, 1.7f));
            Box(lod1, Paint, new Vector3(0f, 2.925f, 3.98f), new Vector3(2.36f, 0.15f, 1.8f));
            Box(lod1, Frame, new Vector3(0f, 0.9f, 5.08f), new Vector3(2.5f, 0.4f, 0.2f));
            for (int s = -1; s <= 1; s += 2)
                Box(lod1, Frame, new Vector3(s * 0.93f, 1.17f, 0f), new Vector3(0.66f, 0.04f, 2.6f));

            var body = Body(root.transform, "Construction_DumpTruck", palette, mb, lod1, 0.12f, 0.008f);

            // Колёса: FL, FR, ML, MR, RL, RR.
            var front = WheelMesh("Construction_KamAZ_WheelFront", palette, out var frontMats, r, 0.3f, 10, 0.03f, 0.3f);
            var rear = WheelMesh("Construction_KamAZ_WheelRear", palette, out var rearMats, r, 0.26f, 10, 0.03f, 0.3f, 0.05f);
            var wheelRenderers = new[]
            {
                MeshChild(root.transform, "Wheel_FL", new Vector3(-1.0f, r, 3.5f), front, frontMats),
                MeshChild(root.transform, "Wheel_FR", new Vector3(1.0f, r, 3.5f), front, frontMats),
                MeshChild(root.transform, "Wheel_ML", new Vector3(-0.93f, r, 0.66f), rear, rearMats),
                MeshChild(root.transform, "Wheel_MR", new Vector3(0.93f, r, 0.66f), rear, rearMats),
                MeshChild(root.transform, "Wheel_RL", new Vector3(-0.93f, r, -0.66f), rear, rearMats),
                MeshChild(root.transform, "Wheel_RR", new Vector3(0.93f, r, -0.66f), rear, rearMats),
            };
            renderers.AddRange(wheelRenderers);
            var wheels = new Transform[wheelRenderers.Length];
            for (int i = 0; i < wheels.Length; i++) wheels[i] = wheelRenderers[i].transform;

            // Кузов и задний борт.
            var bed = Marker(root.transform, "Bed", new Vector3(0f, 1.45f, -1.9f));
            var tailgate = Marker(bed, "Tailgate", new Vector3(0f, 1.05f, -0.15f));
            renderers.Add(Attach(bed, DumpBed(), "Construction_DumpTruck_Bed", palette));
            var gate = new MeshBuilder();
            Box(gate, Paint2, new Vector3(0f, -0.475f, 0f), new Vector3(2.24f, 0.95f, 0.08f));
            foreach (float y in new[] { -0.15f, -0.5f, -0.85f })
                Box(gate, Paint2, new Vector3(0f, y, -0.06f), new Vector3(2.24f, 0.06f, 0.05f));
            Rod(gate, Frame, new Vector3(-1.1f, 0f, 0f), new Vector3(1.1f, 0f, 0f), 0.04f, 6);
            for (int s = -1; s <= 1; s += 2)
                Box(gate, Frame, new Vector3(s * 0.9f, -0.88f, -0.07f), new Vector3(0.08f, 0.14f, 0.05f));
            renderers.Add(Attach(tailgate, gate, "Construction_DumpTruck_Tailgate", palette));

            var bedFill = Marker(bed, "BedFill", new Vector3(0f, 0.12f, 2.1f));
            var bedLip = Marker(bed, "BedLip", new Vector3(0f, 0.2f, -0.35f));
            var cameraTarget = Marker(root.transform, "CameraTarget", new Vector3(0f, 2.6f, 2.0f));

            var rams = new[]
            {
                Ram("KamAZ", "Bed", root.transform, new Vector3(0f, 0.95f, 1.35f), bed, new Vector3(0f, -0.05f, 2.65f), 4, 1f, 0.13f, 0.07f, palette, renderers),
            };
            AddToLods(body, renderers.ToArray());

            BuildingFactory.AddBox(root, new Vector3(0f, 0.95f, 1.3f), new Vector3(2.4f, 1.0f, 7.6f));
            BuildingFactory.AddBox(root, new Vector3(0f, 2.0f, 4.0f), new Vector3(2.5f, 1.9f, 2.0f));
            BuildingFactory.AddBox(bed.gameObject, new Vector3(0f, -0.03f, 2.1f), new Vector3(2.3f, 0.3f, 4.5f));
            for (int s = -1; s <= 1; s += 2)
                BuildingFactory.AddBox(bed.gameObject, new Vector3(s * 1.15f, 0.6f, 2.1f), new Vector3(0.08f, 0.95f, 4.5f));
            BuildingFactory.AddBox(bed.gameObject, new Vector3(0f, 0.7f, 4.3f), new Vector3(2.3f, 1.15f, 0.1f));
            BuildingFactory.AddBox(tailgate.gameObject, new Vector3(0f, -0.48f, 0f), new Vector3(2.3f, 0.95f, 0.08f));

            return new DumpTruckRig
            {
                root = root, bed = bed, tailgate = tailgate, bedFill = bedFill, bedLip = bedLip, cameraTarget = cameraTarget,
                wheels = wheels, wheelRadius = r, rams = rams, fillSize = new Vector2(2.2f, 4.3f),
            };
        }

        /// <summary>Кузов в координатах Bed: пол z −0,15…4,35 (верх y 0,12), борта до 1,07, передний борт до 1,25 с козырьком до z 5,0.</summary>
        static MeshBuilder DumpBed()
        {
            var b = new MeshBuilder();
            Box(b, Paint2, new Vector3(0f, 0.06f, 2.1f), new Vector3(2.3f, 0.12f, 4.5f));
            for (int i = 0; i < 5; i++)
                Box(b, Paint2, new Vector3(0f, -0.04f, 0.2f + i * 1.0f), new Vector3(2.3f, 0.08f, 0.08f));
            for (int s = -1; s <= 1; s += 2)
            {
                Box(b, Frame, new Vector3(s * 0.45f, -0.1f, 2.1f), new Vector3(0.14f, 0.2f, 4.5f));
                Box(b, Paint2, new Vector3(s * 1.11f, 0.595f, 2.1f), new Vector3(0.08f, 0.95f, 4.5f));
                Box(b, Paint2, new Vector3(s * 1.13f, 1.08f, 2.1f), new Vector3(0.12f, 0.08f, 4.5f));
                Box(b, Paint2, new Vector3(s * 1.15f, 0.16f, 2.1f), new Vector3(0.1f, 0.1f, 4.5f));
                foreach (float z in new[] { 0.6f, 1.6f, 2.6f, 3.6f })
                    Box(b, Paint2, new Vector3(s * 1.17f, 0.6f, z), new Vector3(0.04f, 0.95f, 0.08f));
                Box(b, Paint2, new Vector3(s * 1.13f, 0.6f, -0.1f), new Vector3(0.1f, 0.98f, 0.1f));
                Box(b, Frame, new Vector3(s * 1.12f, 1.05f, -0.2f), new Vector3(0.12f, 0.1f, 0.12f));
                Box(b, Frame, new Vector3(s * 0.45f, -0.14f, 0f), new Vector3(0.18f, 0.18f, 0.18f));
                // Косынки козырька.
                Beam(b, Paint2, new Vector3(s * 1.1f, 0.95f, 4.36f), new Vector3(s * 1.1f, 1.23f, 4.95f), 0.05f, 0.05f);
            }
            Box(b, Paint2, new Vector3(0f, 0.685f, 4.3f), new Vector3(2.3f, 1.13f, 0.1f));
            foreach (float x in new[] { -0.7f, 0f, 0.7f })
                Box(b, Paint2, new Vector3(x, 0.68f, 4.38f), new Vector3(0.08f, 1.1f, 0.06f));
            Box(b, Paint2, new Vector3(0f, 1.25f, 4.65f), new Vector3(2.3f, 0.05f, 0.7f));
            Box(b, Frame, new Vector3(0f, -0.12f, 2.65f), new Vector3(0.3f, 0.16f, 0.25f));
            return b;
        }

        // ---------- КС-3577 ----------

        /// <summary>
        /// Автокран КС-3577 (16 т) на шасси МАЗ-5334: кабина МАЗ над передним мостом, четыре выносные опоры, поворотная
        /// платформа с кабиной крановщика слева и лебёдкой сзади, трёхсекционная телескопическая стрела (до ~21 м).
        /// </summary>
        public static CraneRig TruckCrane()
        {
            const float r = 0.55f, section3Length = 8.4f;
            var palette = Palette(M.Plain("Construction_KS_Yellow", new Color(0.95f, 0.74f, 0.1f), 0.45f),
                M.Plain("Construction_MAZ_Green", new Color(0.16f, 0.4f, 0.38f), 0.5f), RimDark,
                M.Plain("Construction_Chrome_Light", new Color(0.85f, 0.85f, 0.83f), 0.6f, 0.5f));
            var root = new GameObject("TruckCrane_KS3577");
            var renderers = new List<Renderer>();

            var mb = new MeshBuilder();
            // Рама, мосты, рессоры.
            for (int s = -1; s <= 1; s += 2)
            {
                Box(mb, Frame, new Vector3(s * 0.45f, 1.05f, 1.65f), new Vector3(0.12f, 0.28f, 7.7f));
                Box(mb, Frame, new Vector3(s * 0.45f, 0.8f, 3.95f), new Vector3(0.09f, 0.08f, 1.4f));
                Box(mb, Frame, new Vector3(s * 0.45f, 0.82f, 0f), new Vector3(0.1f, 0.1f, 1.5f));
            }
            Box(mb, Frame, new Vector3(0f, r, 3.95f), new Vector3(1.75f, 0.14f, 0.14f));
            Box(mb, Frame, new Vector3(0f, r, 0f), new Vector3(1.55f, 0.18f, 0.18f));
            Box(mb, Frame, new Vector3(0f, r, 0f), new Vector3(0.45f, 0.4f, 0.4f));
            Box(mb, Frame, new Vector3(0f, 1.05f, 4.6f), new Vector3(0.9f, 0.55f, 1.3f));
            // Надрамник крана, настил над задними колёсами, опорно-поворотный круг.
            Box(mb, Paint, new Vector3(0f, 1.3f, -0.3f), new Vector3(1.2f, 0.22f, 3.9f));
            Box(mb, Paint, new Vector3(0f, 1.27f, -0.45f), new Vector3(2.4f, 0.05f, 3.4f));
            mb.Cylinder(Frame, new Vector3(0f, 1.41f, -0.4f), 0.85f, 0.14f, 16);
            // Коробы выносных опор (балки выдвигаются из них).
            foreach (float z in new[] { 2.55f, -1.55f })
            {
                Box(mb, Paint, new Vector3(0f, 0.9f, z), new Vector3(2.1f, 0.3f, 0.3f));
                for (int s = -1; s <= 1; s += 2)
                    Box(mb, Warn, new Vector3(s * 1.04f, 0.9f, z), new Vector3(0.04f, 0.32f, 0.32f));
            }
            // Задний бампер, фонари, ящики.
            Box(mb, Paint, new Vector3(0f, 0.8f, -2.3f), new Vector3(2.4f, 0.22f, 0.15f));
            for (int s = -1; s <= 1; s += 2)
            {
                Box(mb, Tail, new Vector3(s * 0.95f, 0.8f, -2.385f), new Vector3(0.2f, 0.1f, 0.02f));
                Box(mb, Frame, new Vector3(s * 0.95f, 0.85f, 1.25f), new Vector3(0.45f, 0.45f, 1.1f));
            }
            // Ложемент (стойка под стрелу) за кабиной.
            for (int s = -1; s <= 1; s += 2)
                Beam(mb, Paint, new Vector3(s * 0.4f, 1.2f, 3.75f), new Vector3(s * 0.32f, 2.82f, 3.75f), 0.1f, 0.1f);
            Box(mb, Paint, new Vector3(0f, 2.82f, 3.75f), new Vector3(0.9f, 0.08f, 0.25f));
            Box(mb, Tire, new Vector3(0f, 2.875f, 3.75f), new Vector3(0.7f, 0.03f, 0.2f));
            // Кабина МАЗ (z 4,0…5,6, крыша 2,9): низ, остекление, крыша, облицовка с вертикальной решёткой и круглыми фарами.
            Box(mb, Paint2, new Vector3(0f, 1.75f, 4.8f), new Vector3(2.4f, 0.9f, 1.6f));
            Box(mb, Paint2, new Vector3(0f, 2.5f, 4.77f), new Vector3(2.36f, 0.6f, 1.54f));
            Box(mb, Paint2, new Vector3(0f, 2.85f, 4.78f), new Vector3(2.3f, 0.1f, 1.55f));
            Box(mb, Glass, new Vector3(0f, 2.5f, 5.545f), new Vector3(2.1f, 0.5f, 0.02f));
            Box(mb, Paint2, new Vector3(0f, 2.5f, 5.555f), new Vector3(0.07f, 0.52f, 0.02f));
            Box(mb, Glass, new Vector3(0f, 2.5f, 3.995f), new Vector3(0.9f, 0.35f, 0.02f));
            Box(mb, Frame, new Vector3(0f, 1.72f, 5.605f), new Vector3(0.9f, 0.7f, 0.02f));
            for (int i = 0; i < 7; i++)
                Box(mb, Accent, new Vector3(-0.39f + i * 0.13f, 1.72f, 5.62f), new Vector3(0.04f, 0.66f, 0.02f));
            for (int s = -1; s <= 1; s += 2)
            {
                Box(mb, Glass, new Vector3(s * 1.185f, 2.52f, 5.0f), new Vector3(0.02f, 0.45f, 0.8f));
                Headlight(mb, new Vector3(s * 0.85f, 1.55f, 5.62f), 0.1f);
                Box(mb, Lamp, new Vector3(s * 0.85f, 1.82f, 5.605f), new Vector3(0.14f, 0.06f, 0.02f));
                Rod(mb, Frame, new Vector3(s * 1.2f, 2.35f, 5.3f), new Vector3(s * 1.45f, 2.4f, 5.45f), 0.015f, 4);
                Box(mb, Frame, new Vector3(s * 1.47f, 2.3f, 5.45f), new Vector3(0.04f, 0.33f, 0.17f));
                Box(mb, Frame, new Vector3(s * 1.1f, 0.95f, 4.45f), new Vector3(0.25f, 0.04f, 0.35f));
                FenderArc(mb, Frame, new Vector3(s * 1.0f, r, 3.95f), 0.64f, 0.42f, 15f, 165f, 7);
            }
            Box(mb, Frame, new Vector3(0f, 0.85f, 5.7f), new Vector3(2.4f, 0.3f, 0.2f));

            var lod1 = new MeshBuilder();
            Box(lod1, Frame, new Vector3(0f, 1.05f, 1.65f), new Vector3(0.9f, 0.3f, 7.7f));
            Box(lod1, Paint, new Vector3(0f, 1.27f, -0.45f), new Vector3(2.4f, 0.1f, 3.4f));
            Box(lod1, Paint2, new Vector3(0f, 1.75f, 4.8f), new Vector3(2.4f, 0.9f, 1.6f));
            Box(lod1, Glass, new Vector3(0f, 2.5f, 4.8f), new Vector3(2.38f, 0.5f, 1.52f));
            Box(lod1, Paint2, new Vector3(0f, 2.8f, 4.78f), new Vector3(2.3f, 0.2f, 1.55f));
            foreach (float z in new[] { 2.55f, -1.55f })
                Box(lod1, Paint, new Vector3(0f, 0.9f, z), new Vector3(2.1f, 0.3f, 0.3f));

            var body = Body(root.transform, "Construction_TruckCrane", palette, mb, lod1, 0.12f, 0.008f);

            // Колёса: FL, FR, RL, RR.
            var front = WheelMesh("Construction_MAZ_WheelFront", palette, out var frontMats, r, 0.3f, 10, 0.03f, 0.32f);
            var rear = WheelMesh("Construction_MAZ_WheelRear", palette, out var rearMats, r, 0.28f, 10, 0.03f, 0.32f, 0.05f);
            var wheelRenderers = new[]
            {
                MeshChild(root.transform, "Wheel_FL", new Vector3(-1.0f, r, 3.95f), front, frontMats),
                MeshChild(root.transform, "Wheel_FR", new Vector3(1.0f, r, 3.95f), front, frontMats),
                MeshChild(root.transform, "Wheel_RL", new Vector3(-0.95f, r, 0f), rear, rearMats),
                MeshChild(root.transform, "Wheel_RR", new Vector3(0.95f, r, 0f), rear, rearMats),
            };
            renderers.AddRange(wheelRenderers);
            var wheels = new Transform[wheelRenderers.Length];
            for (int i = 0; i < wheels.Length; i++) wheels[i] = wheelRenderers[i].transform;

            // Выносные опоры: FL, FR, RL, RR. Балка уходит наружу на 1,3 м, внутрь — хвост 1,45 м (скрыт в коробе даже при выдвижке 1,4).
            var outriggers = new Transform[4];
            var jacks = new Transform[4];
            var jackMb = new MeshBuilder();
            jackMb.Cylinder(Steel, new Vector3(0f, -0.3f, 0f), 0.07f, 0.7f, 8);
            jackMb.Cylinder(Frame, new Vector3(0f, -0.35f, 0f), 0.2f, 0.05f, 12);
            Box(jackMb, Frame, new Vector3(0f, -0.29f, 0f), new Vector3(0.12f, 0.06f, 0.12f));
            var jackMesh = M.SaveMesh(jackMb.BuildCompact("Construction_Crane_Jack", palette, out var jackMats), "Construction_Crane_Jack");
            string[] names = { "FL", "FR", "RL", "RR" };
            for (int i = 0; i < 4; i++)
            {
                float s = i % 2 == 0 ? -1f : 1f, z = i < 2 ? 2.55f : -1.55f;
                var outrigger = Marker(root.transform, "Outrigger_" + names[i], new Vector3(s * 1.05f, 0.9f, z));
                var beam = new MeshBuilder();
                Box(beam, Paint, new Vector3(s * (1.3f - 1.45f) * 0.5f, 0f, 0f), new Vector3(2.75f, 0.22f, 0.22f));
                Box(beam, Warn, new Vector3(s * 1.28f, 0f, 0f), new Vector3(0.04f, 0.23f, 0.23f));
                beam.Cylinder(Paint, new Vector3(s * 1.2f, -0.25f, 0f), 0.1f, 0.6f, 10);
                renderers.Add(Attach(outrigger, beam, "Construction_Crane_Outrigger" + (s < 0f ? "L" : "R"), palette));
                var jack = MeshChild(outrigger, "Jack_" + names[i], new Vector3(s * 1.2f, 0f, 0f), jackMesh, jackMats);
                renderers.Add(jack);
                outriggers[i] = outrigger;
                jacks[i] = jack.transform;
            }

            // Поворотная платформа, стрела из трёх секций.
            var turret = Marker(root.transform, "Turret", new Vector3(0f, 1.55f, -0.4f));
            var boom = Marker(turret, "Boom", new Vector3(0f, 0.8f, -0.9f));
            var section2 = Marker(boom, "BoomSection2", new Vector3(0f, 0f, 0.6f));
            var section3 = Marker(section2, "BoomSection3", new Vector3(0f, 0f, 0.6f));
            var boomHead = Marker(section3, "BoomHead", new Vector3(0f, -0.15f, 8.55f));
            renderers.Add(Attach(turret, CraneTurret(), "Construction_TruckCrane_Turret", palette));

            var main = new MeshBuilder();
            Box(main, Paint, new Vector3(0f, 0f, 4.45f), new Vector3(0.62f, 0.72f, 9.5f));
            Box(main, Paint, new Vector3(0f, 0f, 9.1f), new Vector3(0.68f, 0.78f, 0.2f));
            Rod(main, Frame, new Vector3(-0.4f, 0f, 0f), new Vector3(0.4f, 0f, 0f), 0.2f, 10);
            for (int s = -1; s <= 1; s += 2)
                Box(main, Paint, new Vector3(s * 0.12f, -0.42f, 3.4f), new Vector3(0.05f, 0.2f, 0.3f));
            Rod(main, Steel, new Vector3(-0.16f, -0.42f, 3.4f), new Vector3(0.16f, -0.42f, 3.4f), 0.045f, 6);
            renderers.Add(Attach(boom, main, "Construction_TruckCrane_Boom1", palette));

            var mid = new MeshBuilder();
            Box(mid, Paint, new Vector3(0f, 0f, 4.4f), new Vector3(0.5f, 0.58f, 8.8f));
            Box(mid, Paint, new Vector3(0f, 0f, 8.725f), new Vector3(0.54f, 0.62f, 0.15f));
            renderers.Add(Attach(section2, mid, "Construction_TruckCrane_Boom2", palette));

            var top = new MeshBuilder();
            Box(top, Paint, new Vector3(0f, 0f, 4.2f), new Vector3(0.4f, 0.46f, 8.4f));
            for (int s = -1; s <= 1; s += 2)
                Box(top, Paint, new Vector3(s * 0.16f, 0.02f, 8.55f), new Vector3(0.04f, 0.5f, 0.45f));
            top.Cylinder(Frame, new Vector3(-0.12f, 0.07f, 8.55f), 0.22f, 0.24f, 12, AxisX);
            Rod(top, Steel, new Vector3(-0.2f, 0.07f, 8.55f), new Vector3(0.2f, 0.07f, 8.55f), 0.04f, 6);
            for (int i = 0; i < 3; i++)
                Box(top, i % 2 == 0 ? Warn : Accent, new Vector3(0f, 0f, 7.85f + i * 0.18f), new Vector3(0.41f, 0.47f, 0.18f));
            renderers.Add(Attach(section3, top, "Construction_TruckCrane_Boom3", palette));

            var cameraTarget = Marker(turret, "CameraTarget", new Vector3(-0.9f, 1.6f, 0.6f));
            var rams = new[]
            {
                Ram("KS", "Luff", turret, new Vector3(0f, 0.35f, 0.9f), boom, new Vector3(0f, -0.42f, 3.4f), 2, 0.7f, 0.13f, 0.08f, palette, renderers),
            };
            AddToLods(body, renderers.ToArray());

            BuildingFactory.AddBox(root, new Vector3(0f, 1.05f, 1.9f), new Vector3(2.5f, 1.5f, 9.0f));
            BuildingFactory.AddBox(root, new Vector3(0f, 2.2f, 4.8f), new Vector3(2.5f, 1.4f, 1.6f));
            BuildingFactory.AddBox(turret.gameObject, new Vector3(0f, 0.7f, -0.3f), new Vector3(2.4f, 1.4f, 3.0f));

            return new CraneRig
            {
                root = root, turret = turret, boom = boom, section2 = section2, section3 = section3, boomHead = boomHead,
                cameraTarget = cameraTarget, wheels = wheels, wheelRadius = r, outriggers = outriggers, jacks = jacks,
                section3Length = section3Length, rams = rams,
            };
        }

        /// <summary>Поворотная платформа крана: настил, кабина крановщика слева, механизм справа, лебёдка и противовес сзади.</summary>
        static MeshBuilder CraneTurret()
        {
            var t = new MeshBuilder();
            t.Cylinder(Frame, Vector3.zero, 0.85f, 0.08f, 16);
            Box(t, Paint, new Vector3(0f, 0.2f, -0.3f), new Vector3(2.4f, 0.25f, 3.0f));
            // Кабина крановщика.
            GlassCab(t, new Vector3(-0.9f, 0.33f, 0.45f), 0.6f, 0.6f, 1.3f, 0.45f, 1.0f, 0.03f, 0.08f);
            Headlight(t, new Vector3(-0.9f, 1.75f, 1.12f), 0.06f);
            // Кожух механизмов справа.
            Box(t, Paint, new Vector3(0.82f, 0.72f, -0.4f), new Vector3(0.75f, 0.8f, 1.6f));
            for (int i = 0; i < 5; i++)
                Box(t, Frame, new Vector3(1.202f, 0.72f, -0.9f + i * 0.25f), new Vector3(0.01f, 0.45f, 0.08f));
            Rod(t, Frame, new Vector3(0.95f, 1.12f, -0.9f), new Vector3(0.95f, 1.6f, -0.9f), 0.04f, 6);
            // Кронштейн пяты стрелы.
            for (int s = -1; s <= 1; s += 2)
                Box(t, Paint, new Vector3(s * 0.36f, 0.68f, -0.9f), new Vector3(0.06f, 0.75f, 0.7f));
            // Кронштейн цилиндра подъёма.
            for (int s = -1; s <= 1; s += 2)
                Box(t, Paint, new Vector3(s * 0.15f, 0.38f, 0.9f), new Vector3(0.05f, 0.25f, 0.3f));
            Rod(t, Steel, new Vector3(-0.19f, 0.35f, 0.9f), new Vector3(0.19f, 0.35f, 0.9f), 0.045f, 6);
            // Лебёдка: барабан с ребордами и канатом.
            t.Cylinder(Steel, new Vector3(-0.45f, 0.85f, -1.45f), 0.22f, 0.9f, 12, AxisX);
            for (int s = -1; s <= 1; s += 2)
            {
                t.Cylinder(Paint, new Vector3(s * 0.47f - 0.03f, 0.85f, -1.45f), 0.3f, 0.06f, 12, AxisX);
                Box(t, Paint, new Vector3(s * 0.55f, 0.6f, -1.45f), new Vector3(0.06f, 0.5f, 0.4f));
            }
            // Противовес.
            Box(t, Paint2, new Vector3(0f, 0.55f, -1.7f), new Vector3(2.2f, 0.5f, 0.2f));
            Box(t, Paint, new Vector3(0f, 0.6f, -1.65f), new Vector3(2.3f, 0.12f, 0.32f));
            for (int s = -1; s <= 1; s += 2)
                Box(t, Warn, new Vector3(s * 0.9f, 0.55f, -1.805f), new Vector3(0.3f, 0.12f, 0.02f));
            return t;
        }

        // ---------- Мелочи ----------

        /// <summary>Крюковая обойма: щёки с блоком, траверса, крюк. Начало — точка крепления каната, низ крюка на y ≈ −0,9.</summary>
        public static GameObject CraneHook()
        {
            var palette = new[] { M.Plain("Construction_KS_Yellow", new Color(0.95f, 0.74f, 0.1f), 0.45f), FrameMat, SteelMat };
            var mb = new MeshBuilder();
            Box(mb, 2, new Vector3(0f, -0.04f, 0f), new Vector3(0.08f, 0.08f, 0.05f));
            for (int s = -1; s <= 1; s += 2)
                Box(mb, 0, new Vector3(0f, -0.33f, s * 0.105f), new Vector3(0.35f, 0.5f, 0.04f));
            mb.Cylinder(1, new Vector3(0f, -0.3f, -0.085f), 0.14f, 0.17f, 12, AxisZ);
            Box(mb, 1, new Vector3(0f, -0.11f, 0f), new Vector3(0.3f, 0.06f, 0.18f));
            Box(mb, 1, new Vector3(0f, -0.55f, 0f), new Vector3(0.3f, 0.06f, 0.18f));
            mb.Cylinder(2, new Vector3(0f, -0.66f, 0f), 0.05f, 0.08f, 8);
            // Крюк: хвостовик и дуга радиуса 0,075 вокруг (0,075; −0,8) от 180° через низ до 390°.
            Beam(mb, 2, new Vector3(0f, -0.64f, 0f), new Vector3(0f, -0.8f, 0f), 0.045f, 0.045f);
            var c = new Vector3(0.075f, -0.8f, 0f);
            const float rc = 0.075f;
            for (int i = 0; i < 7; i++)
            {
                float a0 = (180f + 30f * i) * Mathf.Deg2Rad, a1 = (180f + 30f * (i + 1)) * Mathf.Deg2Rad;
                Vector3 p0 = c + new Vector3(Mathf.Cos(a0), Mathf.Sin(a0), 0f) * rc, p1 = c + new Vector3(Mathf.Cos(a1), Mathf.Sin(a1), 0f) * rc;
                Vector3 d = (p1 - p0).normalized * 0.01f;
                Beam(mb, 2, p0 - d, p1 + d, 0.045f, 0.045f);
            }
            var go = new GameObject("CraneHook");
            Attach(go.transform, mb, "Construction_CraneHook", palette);
            BuildingFactory.AddBox(go, new Vector3(0f, -0.45f, 0f), new Vector3(0.4f, 0.9f, 0.3f));
            return go;
        }

        /// <summary>Отрезок каната: цилиндр радиуса radius от y = 0 до y = −1 (runtime растягивает localScale.y).</summary>
        public static GameObject RopeSegment(string name, float radius)
        {
            string meshName = $"Construction_Rope_{Mathf.RoundToInt(radius * 1000f)}mm";
            var mb = new MeshBuilder();
            mb.Cylinder(0, Vector3.zero, radius, 1f, 6, Quaternion.Euler(180f, 0f, 0f), false);
            var go = new GameObject(name);
            Attach(go.transform, mb, meshName, new[] { M.Plain("Construction_Rope", new Color(0.17f, 0.17f, 0.17f), 0.45f, 0.7f) });
            return go;
        }

        /// <summary>
        /// Деревянный поддон 1,2 × 0,14 × 1,0 со штабелем кирпича 1,05 × 0,9 × 0,95 и стальной обвязкой; начало — центр низа.
        /// variant % 2: 0 — красный кирпич, 1 — белый силикатный.
        /// </summary>
        public static GameObject BrickPallet(int variant)
        {
            int v = ((variant % 2) + 2) % 2;
            var palette = new[]
            {
                M.Textured("Construction_Pallet_Wood", "brown_planks_05", 1.2f, new Color(0.95f, 0.85f, 0.7f)),
                v == 0 ? M.Brick : M.Plain("Construction_Brick_Silicate", new Color(0.88f, 0.86f, 0.8f), 0.15f),
                M.Plain("Construction_Strap", new Color(0.5f, 0.53f, 0.58f), 0.5f, 0.6f),
            };
            var mb = new MeshBuilder();
            // Поддон: нижние доски, шашки, поперечные доски, настил.
            foreach (float z in new[] { -0.44f, 0f, 0.44f })
                Box(mb, 0, new Vector3(0f, 0.011f, z), new Vector3(1.2f, 0.022f, 0.12f));
            foreach (float x in new[] { -0.54f, 0f, 0.54f })
            {
                foreach (float z in new[] { -0.44f, 0f, 0.44f })
                    Box(mb, 0, new Vector3(x, 0.061f, z), new Vector3(0.12f, 0.078f, 0.12f));
                Box(mb, 0, new Vector3(x, 0.111f, 0f), new Vector3(0.12f, 0.022f, 1.0f));
            }
            foreach (float z in new[] { -0.43f, -0.215f, 0f, 0.215f, 0.43f })
                Box(mb, 0, new Vector3(0f, 0.131f, z), new Vector3(1.2f, 0.018f, 0.14f));
            // Штабель слоями по 0,15 м.
            for (int i = 0; i < 6; i++)
                mb.Box(1, new Vector3(0f, 0.14f + 0.0725f + i * 0.15f, 0f), new Vector3(1.05f, 0.145f, 0.95f));
            // Обвязка: две ленты вдоль X и одна вдоль Z.
            foreach (float z in new[] { -0.3f, 0.3f })
                mb.Box(2, new Vector3(0f, 0.5925f, z), new Vector3(1.065f, 0.915f, 0.03f));
            mb.Box(2, new Vector3(0f, 0.5925f, 0f), new Vector3(0.03f, 0.915f, 0.965f));

            var lod1 = new MeshBuilder();
            Box(lod1, 0, new Vector3(0f, 0.07f, 0f), new Vector3(1.2f, 0.14f, 1.0f));
            lod1.Box(1, new Vector3(0f, 0.59f, 0f), new Vector3(1.05f, 0.9f, 0.95f));

            var go = BuildingFactory.Assemble($"Construction_BrickPallet_{v}", palette, mb, lod1, 0.12f, 0.01f);
            go.name = $"BrickPallet_{variant}";
            BuildingFactory.AddBox(go, new Vector3(0f, 0.52f, 0f), new Vector3(1.2f, 1.04f, 1.0f));
            int k = 0;
            foreach (float z in new[] { -0.42f, 0.42f })
            foreach (float x in new[] { -0.5f, 0.5f })
                Marker(go.transform, "SlingPoint_" + k++, new Vector3(x, 1.04f, z));
            return go;
        }

        /// <summary>«Комок» сыпучего груза: икосфера одного подразделения радиуса 0,1 с детерминированным шумом ±15 %.</summary>
        public static Mesh GranuleMesh()
        {
            float g = (1f + Mathf.Sqrt(5f)) * 0.5f;
            var verts = new List<Vector3>
            {
                new(-1, g, 0), new(1, g, 0), new(-1, -g, 0), new(1, -g, 0),
                new(0, -1, g), new(0, 1, g), new(0, -1, -g), new(0, 1, -g),
                new(g, 0, -1), new(g, 0, 1), new(-g, 0, -1), new(-g, 0, 1),
            };
            for (int i = 0; i < verts.Count; i++) verts[i] = verts[i].normalized;
            int[] faces =
            {
                0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
                3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1,
            };
            var midpoints = new Dictionary<long, int>();
            int Mid(int a, int b)
            {
                long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (midpoints.TryGetValue(key, out int index)) return index;
                verts.Add(((verts[a] + verts[b]) * 0.5f).normalized);
                midpoints[key] = verts.Count - 1;
                return verts.Count - 1;
            }
            var tris = new List<int>();
            for (int f = 0; f < faces.Length; f += 3)
            {
                int a = faces[f], b = faces[f + 1], c = faces[f + 2];
                int ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
                tris.AddRange(new[] { a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca });
            }
            for (int i = 0; i < verts.Count; i++)
            {
                Vector3 p = verts[i];
                float h = Mathf.Abs(Mathf.Sin(Vector3.Dot(p, new Vector3(12.9898f, 78.233f, 37.719f))) * 43758.5453f) % 1f;
                verts[i] = p * (0.1f * (1f + 0.3f * (h - 0.5f)));
            }
            var mesh = new Mesh { name = "Construction_Granule" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return M.SaveMesh(mesh, "Construction_Granule");
        }
    }
}
