using System.Collections.Generic;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Процедурная техника деревни: МТЗ-82, К-700, ЗИЛ-130 и Ан-2 в реальных размерах (метры).
    /// Неподвижные детали собраны в «Body» (LOD0 + LOD1), колёса и винт — отдельные объекты, которые крутит runtime-код
    /// вокруг локальной оси X (колёса) или Z (винт). Возвращается несохранённый объект сцены: компоненты поведения
    /// и Rigidbody добавит вызывающий код, он же сохранит префаб.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class VehicleFactory
    {
        // Индексы палитры (= подмеши MeshBuilder). У каждой машины свои материалы на этих местах.
        internal const int Paint = 0, Paint2 = 1, Frame = 2, Glass = 3, Tire = 4, Rim = 5, Lamp = 6, Tail = 7, Steel = 8, Wood = 9, Accent = 10, Warn = 11;

        /// <summary>Поворот, переводящий ось цилиндра MeshBuilder (Y) в X: колёса, оси, штанги.</summary>
        internal static readonly Quaternion AxisX = Quaternion.Euler(0f, 0f, -90f);
        /// <summary>Поворот, переводящий ось цилиндра (Y) в Z: фары, капоты, кок винта.</summary>
        internal static readonly Quaternion AxisZ = Quaternion.Euler(90f, 0f, 0f);

        // ---------- Материалы ----------

        internal static Material FrameMat => M.Plain("Vehicle_Frame", new Color(0.13f, 0.13f, 0.14f), 0.35f, 0.4f);
        internal static Material GlassMat => M.Plain("Vehicle_Glass", new Color(0.1f, 0.14f, 0.18f), 0.95f);
        internal static Material TireMat => M.Plain("Vehicle_Tire", new Color(0.05f, 0.05f, 0.05f), 0.25f);
        internal static Material LampMat => M.Plain("Vehicle_Headlight", new Color(1f, 0.97f, 0.88f), 0.85f);
        internal static Material TailMat => M.Plain("Vehicle_Taillight", new Color(0.7f, 0.05f, 0.04f), 0.7f);
        internal static Material SteelMat => M.Plain("Vehicle_Steel", new Color(0.62f, 0.63f, 0.65f), 0.6f, 0.8f);
        internal static Material RimLight => M.Plain("Vehicle_Rim_Light", new Color(0.82f, 0.82f, 0.78f), 0.4f, 0.3f);
        internal static Material WarnMat => M.Plain("Vehicle_Warn_Yellow", new Color(0.95f, 0.78f, 0.1f), 0.4f);

        internal static Material[] Palette(Material paint, Material paint2, Material rim, Material wood = null, Material accent = null) =>
            new[] { paint, paint2, FrameMat, GlassMat, TireMat, rim, LampMat, TailMat, SteelMat, wood ?? paint2, accent ?? paint, WarnMat };

        // ---------- Детали ----------

        internal static void Box(MeshBuilder mb, int sub, Vector3 center, Vector3 size, Quaternion rotation = default) =>
            mb.Box(sub, center, size, rotation, 1f, true);

        /// <summary>Поворот, направляющий локальную Z вдоль dir (для вертикальных dir «верх» берём по Z, чтобы LookRotation не вырождался).</summary>
        internal static Quaternion Along(Vector3 dir) =>
            Quaternion.LookRotation(dir, Mathf.Abs(Vector3.Dot(dir.normalized, Vector3.up)) > 0.99f ? Vector3.forward : Vector3.up);

        /// <summary>Брусок сечением w×h между точками a и b: центр — середина отрезка, длина — |b − a|.</summary>
        internal static void Beam(MeshBuilder mb, int sub, Vector3 a, Vector3 b, float w, float h)
        {
            Vector3 d = b - a;
            Box(mb, sub, (a + b) * 0.5f, new Vector3(w, h, d.magnitude), Along(d));
        }

        /// <summary>Труба радиуса r от a до b: ось цилиндра (Y) поворачиваем на направление b − a.</summary>
        internal static void Rod(MeshBuilder mb, int sub, Vector3 a, Vector3 b, float r, int segments = 8)
        {
            Vector3 d = b - a;
            mb.Cylinder(sub, a, r, d.magnitude, segments, Quaternion.FromToRotation(Vector3.up, d), true);
        }

        /// <summary>Круглая фара в плоскости XY, светит вдоль +Z (dir = −1 — назад).</summary>
        internal static void Headlight(MeshBuilder mb, Vector3 center, float r, float dir = 1f, int lens = Lamp)
        {
            var rot = dir > 0 ? AxisZ : Quaternion.Euler(-90f, 0f, 0f);
            mb.Cylinder(Frame, center - Vector3.forward * (0.06f * dir), r * 1.15f, 0.06f, 10, rot);
            mb.Cylinder(lens, center, r, 0.012f, 10, rot);
        }

        /// <summary>
        /// Крыло-дуга над колесом: n брусков по окружности радиуса rad вокруг оси колеса (параллельной X).
        /// Угол отсчитывается от +Z (вперёд) к +Y (вверх): точка = ось + rad·(0, sin a, cos a), касательная (0, cos a, −sin a).
        /// </summary>
        internal static void FenderArc(MeshBuilder mb, int sub, Vector3 axle, float rad, float width, float fromDeg, float toDeg, int n, float thick = 0.03f)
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

        /// <summary>Четырёхугольник, повёрнутый лицом наружу от точки inside (порядок обхода выбирается по знаку скалярного произведения).</summary>
        internal static void QuadOut(MeshBuilder mb, int sub, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 inside)
        {
            Vector3 n = Vector3.Cross(b - a, d - a);
            if (Vector3.Dot(n, (a + b + c + d) * 0.25f - inside) < 0f) mb.Quad(sub, d, c, b, a);
            else mb.Quad(sub, a, b, c, d);
        }

        internal static void TriOut(MeshBuilder mb, int sub, Vector3 a, Vector3 b, Vector3 c, Vector3 inside)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (Vector3.Dot(n, (a + b + c) / 3f - inside) < 0f) mb.Tri(sub, a, c, b);
            else mb.Tri(sub, a, b, c);
        }

        /// <summary>Пластина толщиной thick по четырёхугольнику a-b-c-d (оперение, лобовое стекло).</summary>
        internal static void Slab(MeshBuilder mb, int sub, Vector3 a, Vector3 b, Vector3 c, Vector3 d, float thick)
        {
            Vector3 o = Vector3.Cross(b - a, d - a).normalized * (thick * 0.5f);
            Vector3[] top = { a + o, b + o, c + o, d + o }, bottom = { a - o, b - o, c - o, d - o };
            Vector3 center = (a + b + c + d) * 0.25f;
            QuadOut(mb, sub, top[0], top[1], top[2], top[3], center);
            QuadOut(mb, sub, bottom[0], bottom[1], bottom[2], bottom[3], center);
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4;
                QuadOut(mb, sub, bottom[i], top[i], top[j], bottom[j], center);
            }
        }

        // ---------- Колёса ----------

        /// <summary>
        /// Шина с ободом, центр в начале координат, ось вращения — X. Грунтозацепы — поперечные бруски по окружности
        /// (поворот вокруг X на 360°·i/lugs), «ёлочка» у тракторов — две половинки, развёрнутые на ±30° вокруг радиуса.
        /// Крест на диске и грунтозацепы делают вращение заметным.
        /// </summary>
        internal static void Tyre(MeshBuilder mb, float cx, float r, float w, int lugs, float lugH, bool chevron, float rimR, int segments)
        {
            float core = r - lugH;
            mb.Cylinder(Tire, new Vector3(cx - w * 0.5f, 0f, 0f), core, w, segments, AxisX);
            mb.Cylinder(Rim, new Vector3(cx - w * 0.5f - 0.01f, 0f, 0f), rimR, w + 0.02f, segments, AxisX);
            mb.Cylinder(Steel, new Vector3(cx - w * 0.5f - 0.04f, 0f, 0f), rimR * 0.3f, w + 0.08f, 8, AxisX);
            for (int side = -1; side <= 1; side += 2)
            for (int k = 0; k < 2; k++)
                Box(mb, Frame, new Vector3(cx + side * (w * 0.5f + 0.02f), 0f, 0f), new Vector3(0.02f, rimR * 1.7f, rimR * 0.16f),
                    Quaternion.AngleAxis(45f + 90f * k, Vector3.right));
            if (lugH <= 0f) return;
            float lugT = Mathf.Max(0.04f, r * 0.1f);
            for (int i = 0; i < lugs; i++)
            {
                var rot = Quaternion.AngleAxis(360f * i / lugs, Vector3.right);
                float radius = core + lugH * 0.5f - 0.005f;
                if (chevron)
                    for (int s = -1; s <= 1; s += 2)
                        Box(mb, Tire, rot * new Vector3(cx + s * w * 0.25f, radius, 0f), new Vector3(w * 0.52f, lugH, lugT),
                            rot * Quaternion.AngleAxis(s * 30f, Vector3.up));
                else
                    Box(mb, Tire, rot * new Vector3(cx, radius, 0f), new Vector3(w * 0.96f, lugH, lugT), rot);
            }
        }

        /// <summary>Меш колеса (dualGap > 0 — сдвоенные шины грузовика симметрично от центра).</summary>
        internal static Mesh WheelMesh(string name, Material[] palette, out Material[] materials, float r, float w, int lugs, float lugH,
            bool chevron, float rimR, float dualGap = 0f, int segments = 20)
        {
            var mb = new MeshBuilder();
            if (dualGap > 0f)
            {
                float offset = (w + dualGap) * 0.5f;
                Tyre(mb, -offset, r, w, lugs, lugH, chevron, rimR, segments);
                Tyre(mb, offset, r, w, lugs, lugH, chevron, rimR, segments);
            }
            else Tyre(mb, 0f, r, w, lugs, lugH, chevron, rimR, segments);
            return M.SaveMesh(mb.BuildCompact(name, palette, out materials), name);
        }

        internal static Renderer MeshChild(Transform parent, string name, Vector3 localPosition, Mesh mesh, Material[] materials)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            return renderer;
        }

        internal static Transform Marker(Transform parent, string name, Vector3 localPosition)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.localPosition = localPosition;
            return t;
        }

        /// <summary>Четыре колеса машины: задние на z = 0, передние на z = база; центр на высоте радиуса — колесо стоит на земле.</summary>
        internal static Renderer[] Wheels(Transform root, Mesh front, Material[] frontMats, float frontR, float frontTrack,
            Mesh rear, Material[] rearMats, float rearR, float rearTrack, float wheelBase) => new[]
        {
            MeshChild(root, "Wheel_FL", new Vector3(-frontTrack * 0.5f, frontR, wheelBase), front, frontMats),
            MeshChild(root, "Wheel_FR", new Vector3(frontTrack * 0.5f, frontR, wheelBase), front, frontMats),
            MeshChild(root, "Wheel_RL", new Vector3(-rearTrack * 0.5f, rearR, 0f), rear, rearMats),
            MeshChild(root, "Wheel_RR", new Vector3(rearTrack * 0.5f, rearR, 0f), rear, rearMats),
        };

        /// <summary>Добавляет рендереры колёс (винта, плуга) во все уровни LODGroup тела, чтобы они переключались и отсекались вместе.</summary>
        internal static void AddToLods(GameObject body, params Renderer[] extra)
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

        internal static GameObject Body(Transform root, string name, Material[] palette, MeshBuilder lod0, MeshBuilder lod1, float lod1Height, float cullHeight)
        {
            var body = BuildingFactory.Assemble(name, palette, lod0, lod1, lod1Height, cullHeight);
            body.name = "Body";
            body.transform.SetParent(root, false);
            return body;
        }

        /// <summary>Кабина-«аквариум»: нижняя панель, остекление со стойками по углам и у дверей, крыша с козырьком.</summary>
        internal static void GlassCab(MeshBuilder mb, Vector3 floor, float panelWidth, float width, float length, float panelH, float glassH, float overhang, float roofThick)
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

        // ---------- Плуг ----------

        /// <summary>
        /// Навесной плуг (используется FieldMachineFactory.MountedPlough). Пивот — точка навески: оси пальцев нижних тяг
        /// на высоте pivot.y, верхняя тяга — (0; 0,55·scale; −0,05·scale) от пивота; земля на y = −pivot.y.
        /// Корпуса стоят уступом: каждый следующий на spacing правее и на step дальше назад, поэтому их стойки
        /// лежат на одной прямой — главной балке рамы. Отвал развёрнут на 40° (оборачивает пласт вправо) и наклонён назад.
        /// </summary>
        internal static GameObject Plough(Transform root, string meshName, Vector3 pivot, int bodies, float spacing, float step, float scale, out Renderer renderer)
        {
            var palette = Palette(M.Plain("Vehicle_Plough_Blue", new Color(0.18f, 0.3f, 0.52f), 0.35f), FrameMat, RimLight);
            var mb = new MeshBuilder();
            float ground = -pivot.y, s = scale;
            float frameY = ground + 0.75f * s;
            float x0 = -(bodies - 1) * spacing * 0.5f, z0 = -0.5f * s;
            Vector3 BodyAt(int i) => new(x0 + i * spacing, frameY, z0 - i * step);

            // Главная балка — по прямой через стойки корпусов, с запасом на концах.
            Vector3 first = BodyAt(0), last = BodyAt(bodies - 1), dir = (last - first) / Mathf.Max(1, bodies - 1);
            Beam(mb, Paint, first - dir * 0.5f, last + dir * 0.4f, 0.12f * s, 0.12f * s);

            // Навесное устройство: передний брус, нижние пальцы и верхний треугольник.
            float half = 0.36f * s, top = 0.55f * s;
            Vector3 crossL = new(-half - 0.05f, frameY, -0.3f * s), crossR = new(half + 0.05f, frameY, -0.3f * s);
            Beam(mb, Paint, crossL, crossR, 0.1f * s, 0.1f * s);
            Vector3 apex = new(0f, top, -0.05f * s);
            for (int side = -1; side <= 1; side += 2)
            {
                var pin = new Vector3(side * half, 0f, 0f);
                Rod(mb, Steel, pin + Vector3.left * 0.1f, pin + Vector3.right * 0.1f, 0.025f * s, 6);
                Beam(mb, Paint, pin, new Vector3(side * (half + 0.05f), frameY, -0.3f * s), 0.06f * s, 0.06f * s);
                Beam(mb, Paint, apex, new Vector3(side * half * 0.8f, frameY, -0.3f * s), 0.06f * s, 0.06f * s);
            }
            Beam(mb, Paint, apex, first - dir * 0.2f + Vector3.forward * 0.05f, 0.06f * s, 0.06f * s);
            Beam(mb, Paint, first - dir * 0.5f, crossR, 0.08f * s, 0.08f * s);

            var share = Quaternion.Euler(0f, 40f, 0f);
            for (int i = 0; i < bodies; i++)
            {
                Vector3 b = BodyAt(i);
                float x = b.x, z = b.z;
                // Стойка корпуса от балки вниз.
                float standBottom = ground + 0.28f * s;
                Box(mb, Paint, new Vector3(x, (frameY + standBottom) * 0.5f, z), new Vector3(0.08f * s, frameY - standBottom, 0.12f * s));
                // Отвал: нижняя часть наклонена назад на 20°, верхняя закручена сильнее (55°) — грубая «винтовая» поверхность.
                Box(mb, Steel, new Vector3(x + 0.03f * s, ground + 0.17f * s, z + 0.1f * s), new Vector3(spacing * 1.05f, 0.26f * s, 0.035f * s),
                    share * Quaternion.Euler(-20f, 0f, 0f));
                Box(mb, Steel, new Vector3(x + 0.12f * s, ground + 0.36f * s, z - 0.06f * s), new Vector3(spacing * 0.9f, 0.18f * s, 0.03f * s),
                    Quaternion.Euler(0f, 55f, 0f) * Quaternion.Euler(-10f, 0f, 0f));
                // Лемех — плоский нож у самой земли (низ ровно на y = ground).
                Box(mb, Steel, new Vector3(x - 0.02f * s, ground + 0.02f * s, z + 0.2f * s), new Vector3(spacing * 1.1f, 0.04f * s, 0.14f * s), share);
                // Полевая доска слева от корпуса.
                Box(mb, Frame, new Vector3(x - spacing * 0.35f, ground + 0.08f * s, z - 0.08f * s), new Vector3(0.03f * s, 0.12f * s, 0.5f * s));
            }

            // Опорное колесо слева в середине рамы.
            int mid = (bodies - 1) / 2;
            Vector3 beamMid = BodyAt(mid);
            float wheelR = 0.28f * s;
            var wheelCenter = new Vector3(x0 - spacing * 0.9f, ground + wheelR, beamMid.z - 0.2f * s);
            mb.Cylinder(Tire, wheelCenter + Vector3.left * 0.07f * s, wheelR, 0.14f * s, 14, AxisX);
            mb.Cylinder(Rim, wheelCenter + Vector3.left * 0.08f * s, wheelR * 0.55f, 0.16f * s, 10, AxisX);
            Beam(mb, Paint, beamMid, new Vector3(wheelCenter.x + 0.1f * s, frameY, wheelCenter.z), 0.07f * s, 0.07f * s);
            Beam(mb, Paint, new Vector3(wheelCenter.x + 0.1f * s, frameY, wheelCenter.z), wheelCenter + Vector3.right * 0.1f * s, 0.06f * s, 0.06f * s);

            var mesh = M.SaveMesh(mb.BuildCompact(meshName, palette, out var materials), meshName);
            renderer = MeshChild(root, "Plough", pivot, mesh, materials);
            var plough = renderer.gameObject;

            // Комья летят из-за отвалов вверх-назад и вправо — в сторону оборота пласта.
            var clods = Fx(plough.transform, "ClodsFx", new Vector3((x0 + BodyAt(bodies - 1).x) * 0.5f + 0.2f * s, ground + 0.3f, beamMid.z - 0.3f),
                200, new Vector2(1f, 1.6f), new Vector2(2f, 3.5f), new Vector2(0.07f, 0.18f), new Color(0.26f, 0.18f, 0.11f, 1f), 1f);
            var shape = clods.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(bodies * spacing, 0.3f, 0.1f);
            shape.rotation = new Vector3(-55f, 160f, 0f);
            shape.randomDirectionAmount = 0.3f;
            FadeOut(clods, 1f, 0.85f);
            return plough;
        }

        // ---------- Частицы ----------

        /// <summary>Мягкая круглая точка 64×64: альфа спадает от центра к краю по smoothstep.</summary>
        internal static Texture2D SoftDot()
        {
            const string path = M.TexturesFolder + "/Vehicle_SoftDot.png";
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(M.TexturesFolder);
                const int size = 64;
                var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
                var pixels = new Color[size * size];
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float d = new Vector2(x + 0.5f - size * 0.5f, y + 0.5f - size * 0.5f).magnitude / (size * 0.5f);
                    float a = Mathf.Clamp01(1f - d);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, a * a * (3f - 2f * a));
                }
                tex.SetPixels(pixels);
                tex.Apply();
                File.WriteAllBytes(path, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(path);
                var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                importer.alphaIsTransparency = true;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.mipmapEnabled = true;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        /// <summary>Общий материал частиц: URP Particles/Unlit, прозрачный с альфа-смешиванием, цвет задают сами частицы.</summary>
        internal static Material ParticleMaterial()
        {
            const string path = M.MaterialsFolder + "/Vehicle_Particle.mat";
            var shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != shader) mat.shader = shader;
            mat.SetTexture("_BaseMap", SoftDot());
            mat.SetColor("_BaseColor", Color.white);
            mat.SetFloat("_Surface", 1f);
            mat.SetFloat("_Blend", 0f);
            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (mat.HasProperty("_SrcBlendAlpha")) mat.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            if (mat.HasProperty("_DstBlendAlpha")) mat.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            mat.SetFloat("_ZWrite", 0f);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            mat.DisableKeyword("_ALPHAMODULATE_ON");
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.renderQueue = (int)RenderQueue.Transparent;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>
        /// Система частиц Shuriken в мировом пространстве: эмиссия выключена (rateOverTime = 0) — её включает runtime-код,
        /// когда машина едет, пашет или опрыскивает. Размер, время жизни и скорость — случайные в диапазонах [x, y].
        /// </summary>
        internal static ParticleSystem Fx(Transform parent, string name, Vector3 localPosition, int maxParticles, Vector2 lifetime, Vector2 speed,
            Vector2 size, Color color, float gravity)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.maxParticles = maxParticles;
            main.startLifetime = new ParticleSystem.MinMaxCurve(lifetime.x, lifetime.y);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speed.x, speed.y);
            main.startSize = new ParticleSystem.MinMaxCurve(size.x, size.y);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, 2f * Mathf.PI);
            main.startColor = color;
            main.gravityModifier = gravity;
            var emission = ps.emission;
            emission.rateOverTime = 0f;
            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = ParticleMaterial();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return ps;
        }

        /// <summary>Затухание альфы за жизнь частицы (быстрое появление, плавный уход) и рост размера в grow раз.</summary>
        internal static void FadeOut(ParticleSystem ps, float grow, float fadeStart = 0.15f)
        {
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, Mathf.Min(0.1f, fadeStart)), new GradientAlphaKey(1f, fadeStart), new GradientAlphaKey(0f, 1f) });
            col.color = new ParticleSystem.MinMaxGradient(gradient);
            if (grow <= 1f) return;
            var sol = ps.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f / grow, 1f, 1f));
        }

        /// <summary>Пыль из-под колёс: бурые клубы 1–3 м, медленно расплываются и почти не падают.</summary>
        internal static ParticleSystem DustFx(Transform point, float width)
        {
            var ps = Fx(point, "DustFx", Vector3.zero, 300, new Vector2(2f, 3f), new Vector2(0.3f, 1.2f), new Vector2(1f, 3f),
                new Color(0.55f, 0.45f, 0.32f, 0.45f), 0.03f);
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(width, 0.2f, 0.5f);
            shape.rotation = new Vector3(-30f, 180f, 0f);
            shape.randomDirectionAmount = 0.5f;
            FadeOut(ps, 2f);
            return ps;
        }

        /// <summary>Выхлоп: тёмно-серый дымок вверх узким конусом.</summary>
        internal static ParticleSystem ExhaustFx(Transform point)
        {
            var ps = Fx(point, "ExhaustFx", Vector3.zero, 120, new Vector2(1.5f, 2.5f), new Vector2(1.5f, 2.5f), new Vector2(0.25f, 0.45f),
                new Color(0.2f, 0.2f, 0.2f, 0.55f), -0.05f);
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 10f;
            shape.radius = 0.05f;
            shape.rotation = new Vector3(-90f, 0f, 0f);
            FadeOut(ps, 4f, 0.2f);
            return ps;
        }

        internal static void GroundMarkers(Transform root, Vector3 exhaust, Vector3 dust, float dustWidth)
        {
            ExhaustFx(Marker(root, "Exhaust", exhaust));
            DustFx(Marker(root, "DustPoint", dust), dustWidth);
        }

        // ---------- МТЗ-82 ----------

        /// <summary>
        /// Колёсный трактор МТЗ-82 «Беларус»: длина ≈ 3,95 м, ширина 1,96 м, высота по кабине 2,86 м, база 2,45 м.
        /// Задние колёса R 0,77 (колея 1,56), передние R 0,5 (колея 1,44). Сзади трёхточечная навеска без орудия
        /// (орудия — отдельные модели FieldMachineFactory): маркер «Hitch3P» — концы нижних тяг (0; 0,6; −0,9),
        /// «Drawbar» — серьга прицепного устройства (0; 0,48; −1,25).
        /// </summary>
        public static GameObject TractorMtz()
        {
            const float rearR = 0.77f, rearW = 0.4f, rearTrack = 1.56f, frontR = 0.5f, frontW = 0.25f, frontTrack = 1.44f, wheelBase = 2.45f;
            var palette = Palette(M.Plain("Vehicle_MTZ_Red", new Color(0.72f, 0.11f, 0.08f), 0.45f),
                M.Plain("Vehicle_MTZ_Roof", new Color(0.93f, 0.93f, 0.9f), 0.4f), RimLight);
            var root = new GameObject("Tractor_MTZ82");
            float rx = rearTrack * 0.5f;

            var mb = new MeshBuilder();
            // Остов: задний мост, коробка передач, двигатель, передний брус — тёмный чугун.
            Box(mb, Frame, new Vector3(0f, rearR, 0f), new Vector3(1.2f, 0.36f, 0.5f));
            Box(mb, Frame, new Vector3(0f, 0.8f, 0.45f), new Vector3(0.8f, 0.6f, 1.3f));
            Box(mb, Frame, new Vector3(0f, 0.85f, 1.75f), new Vector3(0.6f, 0.5f, 1.3f));
            Box(mb, Frame, new Vector3(0f, 0.62f, 2.6f), new Vector3(0.5f, 0.3f, 0.6f));
            Box(mb, Frame, new Vector3(0f, frontR, wheelBase), new Vector3(1.2f, 0.14f, 0.16f));
            // Капот со скруглённым верхом и жалюзи по бокам.
            Box(mb, Paint, new Vector3(0f, 1.3f, 1.85f), new Vector3(0.74f, 0.5f, 1.9f));
            Box(mb, Paint, new Vector3(0f, 1.57f, 1.85f), new Vector3(0.6f, 0.06f, 1.9f));
            for (int side = -1; side <= 1; side += 2)
            for (int i = 0; i < 6; i++)
                Box(mb, Frame, new Vector3(side * 0.372f, 1.3f, 1.95f + i * 0.12f), new Vector3(0.01f, 0.28f, 0.05f));
            // Решётка радиатора, фары, передние грузы.
            Box(mb, Steel, new Vector3(0f, 1.25f, 2.82f), new Vector3(0.68f, 0.5f, 0.04f));
            for (int i = 0; i < 5; i++)
                Box(mb, Frame, new Vector3(0f, 1.06f + i * 0.085f, 2.85f), new Vector3(0.66f, 0.025f, 0.02f));
            for (int side = -1; side <= 1; side += 2)
                Headlight(mb, new Vector3(side * 0.24f, 1.45f, 2.87f), 0.08f);
            Box(mb, Frame, new Vector3(0f, 0.72f, 2.93f), new Vector3(0.9f, 0.34f, 0.14f));
            // Крылья: маленькие над передними колёсами, большие над задними.
            for (int side = -1; side <= 1; side += 2)
            {
                FenderArc(mb, Paint, new Vector3(side * frontTrack * 0.5f, frontR, wheelBase), frontR + 0.08f, frontW + 0.08f, 25f, 155f, 6);
                FenderArc(mb, Paint, new Vector3(side * rx, rearR, 0f), rearR + 0.1f, rearW + 0.12f, -5f, 185f, 12);
                Box(mb, Tail, new Vector3(side * (rx + 0.12f), rearR + 0.15f, -0.88f), new Vector3(0.1f, 0.08f, 0.04f));
            }
            // Кабина: нижняя панель между крыльями, остекление над ними, светлая крыша.
            GlassCab(mb, new Vector3(0f, 1.1f, -0.03f), 1.1f, 1.32f, 1.34f, 0.6f, 0.98f, 0.06f, 0.12f);
            Box(mb, Paint2, new Vector3(0f, 2.86f, -0.03f), new Vector3(1.2f, 0.06f, 1.2f));
            for (int side = -1; side <= 1; side += 2)
            {
                Headlight(mb, new Vector3(side * 0.5f, 2.74f, 0.72f), 0.06f);
                Headlight(mb, new Vector3(side * 0.5f, 2.74f, -0.78f), 0.06f, -1f);
            }
            // Выхлопная труба справа и воздухозаборник слева перед кабиной.
            Rod(mb, Frame, new Vector3(0.24f, 1.55f, 0.85f), new Vector3(0.24f, 2.95f, 0.85f), 0.05f);
            Rod(mb, Frame, new Vector3(-0.24f, 1.55f, 0.85f), new Vector3(-0.24f, 2.2f, 0.85f), 0.07f);
            mb.Cylinder(Steel, new Vector3(-0.24f, 2.2f, 0.85f), 0.11f, 0.14f, 10);
            // Ступени слева, топливный бак справа (между колёсами).
            for (int i = 0; i < 2; i++)
                Box(mb, Frame, new Vector3(-0.68f, 0.5f + i * 0.42f, 0.92f), new Vector3(0.32f, 0.04f, 0.22f));
            Beam(mb, Frame, new Vector3(-0.82f, 0.48f, 0.92f), new Vector3(-0.72f, 1.15f, 0.92f), 0.04f, 0.04f);
            Box(mb, Paint, new Vector3(0.58f, 1.0f, 1.0f), new Vector3(0.32f, 0.4f, 0.36f));
            // Задняя навеска: нижние тяги до точки навески (y 0,6, z −0,9), верхняя тяга и рычаги подъёма.
            Vector3 pivot = new(0f, 0.6f, -0.9f);
            for (int side = -1; side <= 1; side += 2)
            {
                Beam(mb, Frame, new Vector3(side * 0.3f, 0.72f, -0.3f), pivot + new Vector3(side * 0.36f, 0f, 0f), 0.06f, 0.06f);
                Beam(mb, Frame, new Vector3(side * 0.35f, 1.15f, -0.3f), new Vector3(side * 0.37f, 1.2f, -0.68f), 0.05f, 0.08f);
                Beam(mb, Frame, new Vector3(side * 0.38f, 1.2f, -0.65f), new Vector3(side * 0.38f, 0.66f, -0.68f), 0.04f, 0.04f);
            }
            Beam(mb, Frame, new Vector3(0f, 1.2f, -0.35f), pivot + new Vector3(0f, 0.55f, -0.05f), 0.06f, 0.06f);
            // Прицепное устройство под задним мостом: тяговый брус и вилка серьги (палец — вертикальный).
            Vector3 drawbar = new(0f, 0.48f, -1.25f);
            Beam(mb, Frame, new Vector3(0f, 0.56f, -0.2f), drawbar + new Vector3(0f, 0f, 0.08f), 0.12f, 0.06f);
            Box(mb, Frame, drawbar, new Vector3(0.14f, 0.1f, 0.12f));
            Rod(mb, Steel, drawbar + Vector3.down * 0.08f, drawbar + Vector3.up * 0.08f, 0.02f, 6);

            var lod1 = new MeshBuilder();
            Box(lod1, Frame, new Vector3(0f, 0.8f, 1.2f), new Vector3(0.8f, 0.6f, 3.4f));
            Box(lod1, Paint, new Vector3(0f, 1.32f, 1.85f), new Vector3(0.74f, 0.56f, 1.9f));
            Box(lod1, Paint, new Vector3(0f, 1.4f, -0.03f), new Vector3(1.1f, 0.6f, 1.34f));
            Box(lod1, Glass, new Vector3(0f, 2.19f, -0.03f), new Vector3(1.32f, 0.98f, 1.34f));
            Box(lod1, Paint2, new Vector3(0f, 2.74f, -0.03f), new Vector3(1.44f, 0.12f, 1.46f));
            for (int side = -1; side <= 1; side += 2)
                Box(lod1, Paint, new Vector3(side * rx, rearR * 2f + 0.1f, 0f), new Vector3(0.52f, 0.05f, 1.6f));

            var body = Body(root.transform, "Vehicle_MTZ", palette, mb, lod1, 0.12f, 0.008f);
            var front = WheelMesh("Vehicle_MTZ_WheelFront", palette, out var frontMats, frontR, frontW, 16, 0.03f, false, 0.3f);
            var rear = WheelMesh("Vehicle_MTZ_WheelRear", palette, out var rearMats, rearR, rearW, 22, 0.05f, true, 0.48f, 0f, 24);
            AddToLods(body, Wheels(root.transform, front, frontMats, frontR, frontTrack, rear, rearMats, rearR, rearTrack, wheelBase));

            Marker(root.transform, "Hitch3P", pivot);
            Marker(root.transform, "Drawbar", drawbar);
            GroundMarkers(root.transform, new Vector3(0.24f, 2.95f, 0.85f), new Vector3(0f, 0.05f, -1.1f), 1.8f);
            BuildingFactory.AddBox(root, new Vector3(0f, 0.825f, 1.025f), new Vector3(1.96f, 1.65f, 3.95f));
            BuildingFactory.AddBox(root, new Vector3(0f, 2.255f, -0.03f), new Vector3(1.44f, 1.21f, 1.46f));
            return root;
        }

        // ---------- К-700 ----------

        /// <summary>
        /// Шарнирно-сочленённый трактор К-700 «Кировец»: две полурамы с вертикальным шарниром посередине базы (3,2 м),
        /// кабина на передней полураме, капот двигателя — на задней. Четыре одинаковых колеса R 0,9 × 0,6, колея 2,11 м;
        /// длина ≈ 7,35 м, высота 3,62 м. Сзади навеска без орудия: маркер «Hitch3P» — концы нижних тяг (0; 0,6; −1,6),
        /// «Drawbar» — серьга тягово-сцепного устройства за задней полурамой (0; 0,55; −1,95).
        /// </summary>
        public static GameObject TractorK700()
        {
            const float r = 0.9f, w = 0.6f, track = 2.11f, wheelBase = 3.2f, joint = 1.6f;
            var palette = Palette(M.Plain("Vehicle_K700_Yellow", new Color(0.95f, 0.64f, 0.08f), 0.45f),
                M.Plain("Vehicle_K700_Roof", new Color(0.9f, 0.9f, 0.86f), 0.4f), RimLight);
            var root = new GameObject("Tractor_K700");
            float x = track * 0.5f;

            var mb = new MeshBuilder();
            // Полурамы, мосты и шарнир сочленения.
            Box(mb, Frame, new Vector3(0f, 0.95f, -0.15f), new Vector3(0.9f, 0.5f, 3.3f));
            Box(mb, Frame, new Vector3(0f, 0.95f, 3.4f), new Vector3(0.9f, 0.5f, 3.4f));
            Box(mb, Frame, new Vector3(0f, r, 0f), new Vector3(1.7f, 0.36f, 0.45f));
            Box(mb, Frame, new Vector3(0f, r, wheelBase), new Vector3(1.7f, 0.36f, 0.45f));
            mb.Cylinder(Steel, new Vector3(0f, 0.55f, joint), 0.2f, 0.85f, 10);
            Box(mb, Frame, new Vector3(0f, 0.72f, joint), new Vector3(0.55f, 0.1f, 0.55f));
            Box(mb, Frame, new Vector3(0f, 1.25f, joint), new Vector3(0.55f, 0.1f, 0.55f));
            // Капот двигателя на задней полураме; решётка радиатора сзади.
            Box(mb, Paint, new Vector3(0f, 1.85f, 0.1f), new Vector3(1.3f, 1.3f, 2.7f));
            Box(mb, Paint, new Vector3(0f, 2.54f, 0.1f), new Vector3(1.12f, 0.08f, 2.7f));
            for (int side = -1; side <= 1; side += 2)
            for (int i = 0; i < 8; i++)
                Box(mb, Frame, new Vector3(side * 0.652f, 1.95f, -0.9f + i * 0.22f), new Vector3(0.01f, 0.6f, 0.07f));
            Box(mb, Steel, new Vector3(0f, 1.85f, -1.27f), new Vector3(1.2f, 1.1f, 0.04f));
            for (int i = 0; i < 7; i++)
                Box(mb, Frame, new Vector3(0f, 1.4f + i * 0.15f, -1.3f), new Vector3(1.15f, 0.03f, 0.02f));
            for (int side = -1; side <= 1; side += 2)
                Box(mb, Tail, new Vector3(side * 0.66f, 1.3f, -1.3f), new Vector3(0.12f, 0.1f, 0.04f));
            // Баки между колёсами, выхлоп и воздухоочиститель над капотом.
            for (int side = -1; side <= 1; side += 2)
                Box(mb, Paint, new Vector3(side * 0.8f, 1.15f, 1.2f), new Vector3(0.4f, 0.55f, 0.5f));
            Rod(mb, Frame, new Vector3(0.45f, 2.5f, 1.2f), new Vector3(0.45f, 3.45f, 1.2f), 0.07f);
            mb.Cylinder(Frame, new Vector3(0.45f, 2.6f, 1.2f), 0.13f, 0.45f, 10);
            Rod(mb, Frame, new Vector3(-0.45f, 2.5f, 1.2f), new Vector3(-0.45f, 3.0f, 1.2f), 0.09f);
            mb.Cylinder(Steel, new Vector3(-0.45f, 3.0f, 1.2f), 0.14f, 0.16f, 10);
            // Кабина на подставке над передним мостом, впереди — короткий нос с фарами и бампер.
            Box(mb, Frame, new Vector3(0f, 1.575f, 3.55f), new Vector3(1.0f, 0.75f, 1.4f));
            GlassCab(mb, new Vector3(0f, 1.95f, 3.55f), 1.9f, 1.9f, 1.6f, 0.4f, 1.1f, 0.06f, 0.17f);
            for (int side = -1; side <= 1; side += 2)
            {
                Headlight(mb, new Vector3(side * 0.65f, 3.5f, 4.45f), 0.07f);
                Headlight(mb, new Vector3(side * 0.65f, 3.5f, 2.65f), 0.07f, -1f);
            }
            Box(mb, Paint, new Vector3(0f, 1.55f, 4.85f), new Vector3(1.2f, 0.7f, 1.0f));
            Box(mb, Steel, new Vector3(0f, 1.5f, 5.36f), new Vector3(0.9f, 0.45f, 0.03f));
            for (int i = 0; i < 4; i++)
                Box(mb, Frame, new Vector3(0f, 1.34f + i * 0.11f, 5.38f), new Vector3(0.85f, 0.025f, 0.02f));
            for (int side = -1; side <= 1; side += 2)
                Headlight(mb, new Vector3(side * 0.47f, 1.78f, 5.37f), 0.09f);
            Box(mb, Frame, new Vector3(0f, 1.0f, 5.4f), new Vector3(1.6f, 0.25f, 0.2f));
            // Крылья над всеми колёсами.
            for (int side = -1; side <= 1; side += 2)
            {
                FenderArc(mb, Paint, new Vector3(side * x, r, 0f), r + 0.12f, w + 0.1f, 10f, 170f, 12);
                FenderArc(mb, Paint, new Vector3(side * x, r, wheelBase), r + 0.12f, w + 0.1f, 10f, 170f, 12);
            }
            // Лестница в кабину слева между колёсами.
            for (int side = -1; side <= 1; side += 2)
                Beam(mb, Frame, new Vector3(-0.98f, 0.42f, 2.05f + side * 0.13f), new Vector3(-0.98f, 1.95f, 2.12f + side * 0.13f), 0.04f, 0.04f);
            for (int i = 0; i < 4; i++)
                Box(mb, Frame, new Vector3(-0.98f, 0.5f + i * 0.45f, 2.08f), new Vector3(0.36f, 0.04f, 0.3f));
            Rod(mb, Steel, new Vector3(-1.1f, 1.2f, 2.2f), new Vector3(-1.0f, 2.6f, 2.75f), 0.02f, 6);
            // Задняя навеска и тягово-сцепное: точка навески (y 0,6, z −1,6).
            Vector3 pivot = new(0f, 0.6f, -1.6f);
            for (int side = -1; side <= 1; side += 2)
            {
                Beam(mb, Frame, new Vector3(side * 0.35f, 0.78f, -1.1f), pivot + new Vector3(side * 0.47f, 0f, 0f), 0.08f, 0.08f);
                Beam(mb, Frame, new Vector3(side * 0.4f, 1.3f, -1.1f), new Vector3(side * 0.48f, 1.35f, -1.45f), 0.06f, 0.1f);
                Beam(mb, Frame, new Vector3(side * 0.49f, 1.35f, -1.42f), new Vector3(side * 0.49f, 0.68f, -1.45f), 0.05f, 0.05f);
            }
            Beam(mb, Frame, new Vector3(0f, 1.3f, -1.2f), pivot + new Vector3(0f, 0.55f * 1.3f, -0.05f * 1.3f), 0.08f, 0.08f);
            Box(mb, Frame, new Vector3(0f, 0.95f, -1.78f), new Vector3(0.6f, 0.3f, 0.15f));
            // Серьга под брусом ТСУ: щека вниз и вилка с вертикальным пальцем.
            Vector3 drawbar = new(0f, 0.55f, -1.95f);
            Box(mb, Frame, new Vector3(0f, 0.7f, -1.83f), new Vector3(0.22f, 0.36f, 0.06f));
            Box(mb, Frame, drawbar + new Vector3(0f, 0f, 0.05f), new Vector3(0.18f, 0.1f, 0.2f));
            Rod(mb, Steel, drawbar + Vector3.down * 0.09f, drawbar + Vector3.up * 0.09f, 0.025f, 6);

            var lod1 = new MeshBuilder();
            Box(lod1, Frame, new Vector3(0f, 0.95f, 1.7f), new Vector3(0.9f, 0.5f, 7.1f));
            Box(lod1, Paint, new Vector3(0f, 1.9f, 0.1f), new Vector3(1.3f, 1.4f, 2.7f));
            Box(lod1, Frame, new Vector3(0f, 1.575f, 3.55f), new Vector3(1.0f, 0.75f, 1.4f));
            Box(lod1, Paint, new Vector3(0f, 2.15f, 3.55f), new Vector3(1.9f, 0.4f, 1.6f));
            Box(lod1, Glass, new Vector3(0f, 2.9f, 3.55f), new Vector3(1.88f, 1.1f, 1.58f));
            Box(lod1, Paint2, new Vector3(0f, 3.535f, 3.55f), new Vector3(2.02f, 0.17f, 1.72f));
            Box(lod1, Paint, new Vector3(0f, 1.55f, 4.85f), new Vector3(1.2f, 0.7f, 1.0f));
            for (int side = -1; side <= 1; side += 2)
            {
                Box(lod1, Paint, new Vector3(side * x, 2f * r + 0.12f, 0f), new Vector3(w + 0.1f, 0.06f, 1.8f));
                Box(lod1, Paint, new Vector3(side * x, 2f * r + 0.12f, wheelBase), new Vector3(w + 0.1f, 0.06f, 1.8f));
            }

            var body = Body(root.transform, "Vehicle_K700", palette, mb, lod1, 0.12f, 0.008f);
            var wheel = WheelMesh("Vehicle_K700_Wheel", palette, out var mats, r, w, 24, 0.06f, true, 0.5f, 0f, 24);
            AddToLods(body, Wheels(root.transform, wheel, mats, r, track, wheel, mats, r, track, wheelBase));

            Marker(root.transform, "Hitch3P", pivot);
            Marker(root.transform, "Drawbar", drawbar);

            GroundMarkers(root.transform, new Vector3(0.45f, 3.45f, 1.2f), new Vector3(0f, 0.05f, -1.3f), 2.6f);
            BuildingFactory.AddBox(root, new Vector3(0f, 0.975f, 1.825f), new Vector3(2.85f, 1.95f, 7.35f));
            BuildingFactory.AddBox(root, new Vector3(0f, 2.785f, 3.55f), new Vector3(2.02f, 1.67f, 1.72f));
            BuildingFactory.AddBox(root, new Vector3(0f, 2.275f, 0.1f), new Vector3(1.3f, 0.65f, 2.7f));
            return root;
        }

        // ---------- ЗИЛ-130 ----------

        /// <summary>
        /// Бортовой ЗИЛ-130 с надставными бортами для зерна: длина ≈ 6,74 м, база 3,8 м, колёса R 0,5
        /// (задние сдвоенные), высота кабины 2,4 м, кузов 3,95 × 2,32 м с полом на высоте 1,36 м.
        /// </summary>
        public static GameObject GrainTruck()
        {
            const float r = 0.5f, w = 0.26f, frontTrack = 1.8f, rearTrack = 1.79f, wheelBase = 3.8f;
            const float bedFloor = 1.36f, bedFront = 2.2f, bedRear = -1.75f, bedWidth = 2.32f, sideTop = 1.96f, extTop = 2.42f;
            var palette = Palette(M.Plain("Vehicle_ZIL_Blue", new Color(0.3f, 0.52f, 0.74f), 0.5f),
                M.Plain("Vehicle_ZIL_Grille", new Color(0.86f, 0.87f, 0.85f), 0.5f, 0.4f),
                M.Plain("Vehicle_ZIL_Rim", new Color(0.28f, 0.33f, 0.3f), 0.35f),
                M.Textured("Vehicle_Bed_Planks", "brown_planks_05", 2f, new Color(0.72f, 0.72f, 0.68f)),
                M.Textured("Vehicle_Bed_Planks_New", "brown_planks_05", 2f, new Color(1f, 0.9f, 0.76f)));
            var root = new GameObject("Truck_ZIL130");
            float bedZ = (bedFront + bedRear) * 0.5f, bedLen = bedFront - bedRear;

            var mb = new MeshBuilder();
            // Рама, мосты, рессоры.
            for (int side = -1; side <= 1; side += 2)
            {
                Box(mb, Frame, new Vector3(side * 0.45f, 0.85f, 1.55f), new Vector3(0.1f, 0.22f, 6.55f));
                Box(mb, Frame, new Vector3(side * 0.45f, 0.67f, 0f), new Vector3(0.08f, 0.1f, 1.3f));
                Box(mb, Frame, new Vector3(side * 0.45f, 0.68f, wheelBase), new Vector3(0.08f, 0.1f, 1.1f));
            }
            Box(mb, Frame, new Vector3(0f, r, 0f), new Vector3(1.5f, 0.2f, 0.25f));
            Box(mb, Frame, new Vector3(0f, r, 0f), new Vector3(0.45f, 0.4f, 0.4f));
            Box(mb, Frame, new Vector3(0f, 0.55f, wheelBase), new Vector3(1.6f, 0.12f, 0.12f));
            Box(mb, Frame, new Vector3(0f, 0.95f, 4.0f), new Vector3(0.7f, 0.5f, 1.2f));
            // Округлый капот: цилиндр вдоль Z, сужающийся к решётке, на коробе.
            mb.Cylinder(Paint, new Vector3(0f, 1.02f, 3.45f), 0.55f, 1.4f, 18, AxisZ, true, 1f, 0.5f);
            Box(mb, Paint, new Vector3(0f, 0.87f, 4.15f), new Vector3(1.1f, 0.3f, 1.4f));
            // Широкая светлая решётка и фары в крыльях.
            Box(mb, Paint2, new Vector3(0f, 1.0f, 4.87f), new Vector3(1.05f, 0.5f, 0.04f));
            for (int i = 0; i < 6; i++)
                Box(mb, Frame, new Vector3(0f, 0.8f + i * 0.08f, 4.895f), new Vector3(1.0f, 0.03f, 0.02f));
            // Крылья: дуга над колесом, верхняя полка до кабины, передняя панель с фарой, вставка к капоту.
            for (int side = -1; side <= 1; side += 2)
            {
                float fx = side * 0.85f;
                FenderArc(mb, Paint, new Vector3(side * frontTrack * 0.5f, r, wheelBase), 0.62f, 0.38f, 0f, 180f, 10);
                Box(mb, Paint, new Vector3(fx, 1.16f, 4.0f), new Vector3(0.38f, 0.08f, 1.7f));
                Box(mb, Paint, new Vector3(fx, 0.92f, 4.72f), new Vector3(0.38f, 0.5f, 0.28f));
                Box(mb, Paint, new Vector3(side * 0.6f, 1.0f, 4.0f), new Vector3(0.14f, 0.26f, 1.7f));
                Headlight(mb, new Vector3(fx, 1.0f, 4.87f), 0.1f);
            }
            Box(mb, Frame, new Vector3(0f, 0.62f, 4.93f), new Vector3(2.3f, 0.18f, 0.12f));
            // Кабина: низ (двери), верх с боковыми стёклами, наклонное лобовое стекло, крыша.
            Box(mb, Paint, new Vector3(0f, 1.415f, 2.9f), new Vector3(2.0f, 0.73f, 1.1f));
            Box(mb, Paint, new Vector3(0f, 2.05f, 2.75f), new Vector3(1.9f, 0.54f, 0.8f));
            Box(mb, Glass, new Vector3(0f, 2.06f, 2.82f), new Vector3(1.92f, 0.36f, 0.55f));
            Box(mb, Glass, new Vector3(0f, 2.06f, 2.345f), new Vector3(0.9f, 0.3f, 0.02f));
            Box(mb, Paint, new Vector3(0f, 2.36f, 2.77f), new Vector3(1.96f, 0.08f, 0.88f));
            // Лобовое стекло — пластина от верха кабины (z 3,15, y 2,32) вниз-вперёд к капоту (z 3,45, y 1,78), боковины — треугольники.
            Vector3 up = Vector3.Cross(Vector3.right, new Vector3(0f, -0.54f, 0.3f)).normalized;
            Slab(mb, Paint, new Vector3(-0.95f, 1.78f, 3.45f), new Vector3(-0.95f, 2.32f, 3.15f), new Vector3(0.95f, 2.32f, 3.15f),
                new Vector3(0.95f, 1.78f, 3.45f), 0.04f);
            Vector3 glassOff = -up * 0.025f;
            Slab(mb, Glass, new Vector3(-0.88f, 1.82f, 3.42f) + glassOff, new Vector3(-0.88f, 2.28f, 3.17f) + glassOff,
                new Vector3(0.88f, 2.28f, 3.17f) + glassOff, new Vector3(0.88f, 1.82f, 3.42f) + glassOff, 0.02f);
            for (int side = -1; side <= 1; side += 2)
            {
                var inside = new Vector3(0f, 2f, 3.2f);
                TriOut(mb, Paint, new Vector3(side * 0.95f, 2.32f, 3.15f), new Vector3(side * 0.95f, 1.78f, 3.15f), new Vector3(side * 0.95f, 1.78f, 3.45f), inside);
                // Зеркало, подножка.
                Rod(mb, Frame, new Vector3(side * 0.98f, 1.9f, 3.3f), new Vector3(side * 1.18f, 2.0f, 3.3f), 0.015f, 6);
                Box(mb, Frame, new Vector3(side * 1.2f, 2.0f, 3.3f), new Vector3(0.04f, 0.26f, 0.16f));
                Box(mb, Frame, new Vector3(side * 0.95f, 0.62f, 2.85f), new Vector3(0.25f, 0.04f, 0.35f));
            }
            // Бак справа под кузовом, глушитель и выхлопная труба перед задними колёсами.
            Box(mb, Frame, new Vector3(0.72f, 0.8f, 1.95f), new Vector3(0.35f, 0.38f, 0.7f));
            mb.Cylinder(Frame, new Vector3(0.62f, 0.68f, 0.8f), 0.11f, 0.7f, 10, AxisZ);
            Rod(mb, Frame, new Vector3(0.62f, 0.68f, 0.85f), new Vector3(0.82f, 0.52f, 0.72f), 0.04f, 6);
            // Кузов: надрамник, поперечины, пол, борта со стойками, надставки для зерна.
            for (int side = -1; side <= 1; side += 2)
                Box(mb, Frame, new Vector3(side * 0.45f, 1.08f, bedZ), new Vector3(0.12f, 0.24f, bedLen));
            for (float z = bedRear + 0.2f; z < bedFront; z += 0.6f)
                Box(mb, Frame, new Vector3(0f, 1.24f, z), new Vector3(bedWidth, 0.08f, 0.1f));
            Box(mb, Wood, new Vector3(0f, bedFloor - 0.04f, bedZ), new Vector3(bedWidth, 0.08f, bedLen));
            BedWalls(mb, Wood, bedFloor, sideTop, bedFront, bedRear, bedWidth);
            BedWalls(mb, Accent, sideTop + 0.03f, extTop, bedFront, bedRear, bedWidth);
            foreach (float z in new[] { bedRear + 0.03f, -0.4f, 0.85f, bedFront - 0.03f })
            for (int side = -1; side <= 1; side += 2)
                Box(mb, Frame, new Vector3(side * (bedWidth * 0.5f + 0.02f), (bedFloor + extTop) * 0.5f, z), new Vector3(0.05f, extTop - bedFloor, 0.06f));
            for (int side = -1; side <= 1; side += 2)
            {
                Box(mb, Frame, new Vector3(side * (bedWidth * 0.5f - 0.3f), (bedFloor + extTop) * 0.5f, bedRear - 0.02f), new Vector3(0.06f, extTop - bedFloor, 0.04f));
                Box(mb, Tire, new Vector3(side * 0.9f, 0.4f, -0.62f), new Vector3(0.36f, 0.4f, 0.01f));
                Box(mb, Tail, new Vector3(side * 0.95f, 0.85f, bedRear + 0.02f), new Vector3(0.14f, 0.1f, 0.05f));
            }
            Box(mb, Frame, new Vector3(0f, 0.85f, bedRear + 0.03f), new Vector3(1.0f, 0.12f, 0.12f));

            var lod1 = new MeshBuilder();
            Box(lod1, Frame, new Vector3(0f, 0.9f, 1.55f), new Vector3(0.9f, 0.35f, 6.55f));
            Box(lod1, Paint, new Vector3(0f, 1.1f, 4.15f), new Vector3(1.9f, 0.9f, 1.45f));
            Box(lod1, Paint, new Vector3(0f, 1.6f, 2.9f), new Vector3(2.0f, 1.1f, 1.1f));
            Box(lod1, Glass, new Vector3(0f, 2.06f, 2.9f), new Vector3(1.92f, 0.36f, 1.0f));
            Box(lod1, Paint, new Vector3(0f, 2.36f, 2.8f), new Vector3(1.96f, 0.1f, 0.9f));
            Box(lod1, Wood, new Vector3(0f, bedFloor - 0.04f, bedZ), new Vector3(bedWidth, 0.08f, bedLen));
            BedWalls(lod1, Wood, bedFloor, extTop, bedFront, bedRear, bedWidth);

            var body = Body(root.transform, "Vehicle_ZIL", palette, mb, lod1, 0.12f, 0.008f);
            var front = WheelMesh("Vehicle_ZIL_WheelFront", palette, out var frontMats, r, w, 18, 0.015f, false, 0.3f);
            var rear = WheelMesh("Vehicle_ZIL_WheelRear", palette, out var rearMats, r, w, 18, 0.015f, false, 0.3f, 0.05f);
            AddToLods(body, Wheels(root.transform, front, frontMats, r, frontTrack, rear, rearMats, r, rearTrack, wheelBase));

            Marker(root.transform, "Bed", new Vector3(0f, bedFloor, bedZ));
            GroundMarkers(root.transform, new Vector3(0.82f, 0.52f, 0.72f), new Vector3(0f, 0.05f, -0.9f), 2.2f);
            BuildingFactory.AddBox(root, new Vector3(0f, 0.775f, 1.615f), new Vector3(2.4f, 1.55f, 6.73f));
            BuildingFactory.AddBox(root, new Vector3(0f, (1.55f + extTop) * 0.5f, bedZ), new Vector3(bedWidth + 0.08f, extTop - 1.55f, bedLen));
            BuildingFactory.AddBox(root, new Vector3(0f, (1.55f + 2.4f) * 0.5f, 2.875f), new Vector3(2.0f, 2.4f - 1.55f, 1.15f));
            return root;
        }

        /// <summary>Четыре борта кузова (доски толщиной 5 см) между высотами y0 и y1.</summary>
        static void BedWalls(MeshBuilder mb, int sub, float y0, float y1, float front, float rear, float width)
        {
            float h = y1 - y0, y = (y0 + y1) * 0.5f, len = front - rear, z = (front + rear) * 0.5f;
            for (int side = -1; side <= 1; side += 2)
                Box(mb, sub, new Vector3(side * (width * 0.5f - 0.025f), y, z), new Vector3(0.05f, h, len));
            Box(mb, sub, new Vector3(0f, y, front - 0.025f), new Vector3(width - 0.1f, h, 0.05f));
            Box(mb, sub, new Vector3(0f, y, rear + 0.025f), new Vector3(width - 0.1f, h, 0.05f));
        }

        // ---------- Ан-2 ----------

        /// <summary>Сечение фюзеляжа: центр (z, y), полуширина hw, полувысота hh.</summary>
        readonly struct Station
        {
            public readonly float z, y, hw, hh;
            public Station(float z, float y, float hw, float hh) { this.z = z; this.y = y; this.hw = hw; this.hh = hh; }
        }

        /// <summary>
        /// Контур сечения из 12 точек: «скруглённый» прямоугольник со срезанными углами (доля c), бока разбиты на три
        /// полосы, средняя (от −0,22·hh до −0,02·hh) — цветная полоса вдоль борта.
        /// </summary>
        static Vector3[] Ring(Station s)
        {
            const float c = 0.55f;
            var p = new Vector2[]
            {
                new(s.hw, -s.hh * c), new(s.hw, -s.hh * 0.22f), new(s.hw, -s.hh * 0.02f), new(s.hw, s.hh * c),
                new(s.hw * c, s.hh), new(-s.hw * c, s.hh), new(-s.hw, s.hh * c), new(-s.hw, -s.hh * 0.02f),
                new(-s.hw, -s.hh * 0.22f), new(-s.hw, -s.hh * c), new(-s.hw * c, -s.hh), new(s.hw * c, -s.hh),
            };
            var ring = new Vector3[p.Length];
            for (int i = 0; i < p.Length; i++) ring[i] = new Vector3(p[i].x, s.y + p[i].y, s.z);
            return ring;
        }

        /// <summary>Фюзеляж-«лофт»: соседние сечения соединены четырёхугольниками; material(сегмент, грань) выбирает подмеш.</summary>
        static void Loft(MeshBuilder mb, Station[] stations, System.Func<int, int, int> material)
        {
            for (int s = 0; s + 1 < stations.Length; s++)
            {
                Vector3[] a = Ring(stations[s]), b = Ring(stations[s + 1]);
                var inside = new Vector3(0f, (stations[s].y + stations[s + 1].y) * 0.5f, (stations[s].z + stations[s + 1].z) * 0.5f);
                for (int f = 0; f < a.Length; f++)
                {
                    int g = (f + 1) % a.Length;
                    QuadOut(mb, material(s, f), a[f], a[g], b[g], b[f], inside);
                }
            }
            // Торцы: веер треугольников.
            foreach (int end in new[] { 0, stations.Length - 1 })
            {
                var ring = Ring(stations[end]);
                var center = new Vector3(0f, stations[end].y, stations[end].z);
                var inside = center + Vector3.forward * (end == 0 ? -0.1f : 0.1f);
                for (int f = 0; f < ring.Length; f++)
                    TriOut(mb, Paint, center, ring[f], ring[(f + 1) % ring.Length], inside);
            }
        }

        /// <summary>
        /// Плоскость крыла от xIn до xOut: коробка + цилиндрическая передняя кромка + элерон/закрылок темнее;
        /// последние 0,6 м — красная законцовка.
        /// </summary>
        static void Wing(MeshBuilder mb, float xIn, float xOut, float y, float zLE, float chord, float thick)
        {
            float tip = xOut - Mathf.Sign(xOut - xIn) * 0.6f;
            WingPart(mb, Paint, Paint2, xIn, tip, y, zLE, chord, thick);
            WingPart(mb, Accent, Accent, tip, xOut, y, zLE, chord, thick);
        }

        static void WingPart(MeshBuilder mb, int sub, int flapSub, float xa, float xb, float y, float zLE, float chord, float thick)
        {
            float span = Mathf.Abs(xb - xa), cx = (xa + xb) * 0.5f, r = thick * 0.5f;
            float zFront = zLE - r, zTE = zLE - chord, zFlap = zTE + 0.5f;
            mb.Cylinder(sub, new Vector3(Mathf.Min(xa, xb), y, zFront), r, span, 10, AxisX);
            Box(mb, sub, new Vector3(cx, y, (zFront + zFlap) * 0.5f), new Vector3(span, thick, zFront - zFlap));
            Box(mb, flapSub, new Vector3(cx, y - thick * 0.1f, (zFlap + zTE) * 0.5f), new Vector3(span * 0.98f, thick * 0.55f, zFlap - zTE));
        }

        /// <summary>
        /// Биплан Ан-2 в лётном положении (ось фюзеляжа горизонтальна), корень — на земле между основными колёсами.
        /// Длина 12,4 м, размах 18,2 / 14,2 м, винт Ø 3,6 м, колея 3,45 м. Хвостовое колесо (z = −7,9) висит
        /// на высоте 7,9·tg 11° ≈ 1,54 м: поворот носом вверх на 11° вокруг корня ставит самолёт на три точки.
        /// </summary>
        public static GameObject An2()
        {
            const float mainR = 0.4f, mainW = 0.26f, track = 3.45f, tailR = 0.2f, tailW = 0.12f, tailZ = -7.9f, parkAngle = 11f;
            const float propY = 2.15f, propZ = 3.62f;
            var palette = Palette(M.Plain("Vehicle_An2_Silver", new Color(0.78f, 0.8f, 0.8f), 0.5f, 0.35f),
                M.Plain("Vehicle_An2_Grey", new Color(0.5f, 0.52f, 0.53f), 0.45f, 0.45f), RimLight,
                null, M.Plain("Vehicle_An2_Red", new Color(0.74f, 0.1f, 0.1f), 0.45f));
            var root = new GameObject("Plane_An2");
            float tailWheelY = -tailZ * Mathf.Tan(parkAngle * Mathf.Deg2Rad) + tailR;

            var stations = new[]
            {
                new Station(2.9f, propY, 0.62f, 0.62f),
                new Station(2.2f, 2.2f, 0.82f, 0.92f),
                new Station(1.3f, 2.15f, 0.85f, 0.95f),
                new Station(-2.6f, 2.1f, 0.83f, 0.9f),
                new Station(-5.6f, 2.3f, 0.5f, 0.55f),
                new Station(-8.15f, 2.5f, 0.17f, 0.3f),
                new Station(-8.45f, 2.55f, 0.07f, 0.15f),
            };
            // Грани кольца: 1 и 7 — полоса; 2–6 — верх. Сегмент 0 — лобовое остекление, 1 — боковое остекление кабины лётчиков.
            int Skin(int seg, int face)
            {
                if (seg == 0 && face >= 3 && face <= 5) return Glass;
                if (seg == 1 && (face == 2 || face == 3 || face == 5 || face == 6)) return Glass;
                return face == 1 || face == 7 ? Accent : Paint;
            }

            var mb = new MeshBuilder();
            Loft(mb, stations, Skin);
            // Окна салона по бортам (плоские борта: полуширина линейно меняется между сечениями 2 и 3) и дверь слева.
            for (int i = 0; i < 6; i++)
            {
                float z = 0.6f - i * 0.55f;
                float hw = Mathf.Lerp(0.85f, 0.83f, (1.3f - z) / 3.9f);
                for (int side = -1; side <= 1; side += 2)
                {
                    if (side < 0 && i == 5) continue;
                    Box(mb, Glass, new Vector3(side * hw, 2.38f, z), new Vector3(0.02f, 0.3f, 0.3f));
                }
            }
            Box(mb, Paint2, new Vector3(-0.835f, 1.95f, -2.15f), new Vector3(0.02f, 1.2f, 0.72f));
            // Капот мотора, тёмный лоб и 9 цилиндров звезды по кругу (через 40°).
            mb.Cylinder(Paint2, new Vector3(0f, propY, 2.8f), 0.74f, 0.7f, 18, AxisZ, false, 1f, 0.72f);
            mb.Cylinder(Frame, new Vector3(0f, propY, 3.47f), 0.72f, 0.02f, 18, AxisZ);
            mb.Cylinder(Steel, new Vector3(0f, propY, 3.42f), 0.22f, 0.18f, 12, AxisZ);
            for (int i = 0; i < 9; i++)
            {
                float a = i * 40f * Mathf.Deg2Rad;
                var dir = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                mb.Cylinder(Steel, new Vector3(0f, propY, 3.52f) + dir * 0.2f, 0.075f, 0.42f, 8, Quaternion.FromToRotation(Vector3.up, dir));
            }
            Vector3 exhaust = new(0.68f, 1.55f, 2.3f);
            Rod(mb, Frame, new Vector3(0.6f, 1.8f, 2.95f), exhaust, 0.06f);
            // Крылья: верхнее над кабиной (на обтекателе), нижнее — у низа фюзеляжа.
            const float upperY = 3.36f, upperLE = 1.0f, upperChord = 2.45f, lowerY = 1.36f, lowerLE = 0.55f, lowerChord = 2.0f;
            Box(mb, Paint, new Vector3(0f, 3.15f, -0.2f), new Vector3(0.7f, 0.25f, 2.2f));
            for (int side = -1; side <= 1; side += 2)
            {
                Wing(mb, 0f, side * 9.1f, upperY, upperLE, upperChord, 0.24f);
                Wing(mb, side * 0.7f, side * 7.1f, lowerY, lowerLE, lowerChord, 0.2f);
                // N-образные стойки: передняя, задняя и диагональ.
                float sx = side * 4.6f, yl = lowerY + 0.1f, yu = upperY - 0.12f;
                Beam(mb, Paint, new Vector3(sx, yl, 0.2f), new Vector3(sx, yu, 0.55f), 0.06f, 0.16f);
                Beam(mb, Paint, new Vector3(sx, yl, -0.95f), new Vector3(sx, yu, -0.8f), 0.06f, 0.16f);
                Beam(mb, Paint, new Vector3(sx, yl, 0.2f), new Vector3(sx, yu, -0.8f), 0.05f, 0.12f);
                // Расчалки: несущие (от корня нижнего крыла к верху стойки) и противонесущие (от корня верхнего к низу стойки).
                foreach (float z in new[] { 0.25f, -0.9f })
                {
                    Rod(mb, Steel, new Vector3(side * 0.85f, lowerY, z), new Vector3(sx, upperY - 0.05f, z + 0.25f), 0.012f, 4);
                    Rod(mb, Steel, new Vector3(side * 0.6f, upperY - 0.05f, z + 0.3f), new Vector3(sx, lowerY + 0.05f, z - 0.05f), 0.012f, 4);
                }
                // Основная стойка шасси: амортизатор к нижнему крылу и V-подкос к фюзеляжу.
                float wx = side * track * 0.5f, ix = side * (track * 0.5f - mainW * 0.5f - 0.06f);
                Rod(mb, Paint2, new Vector3(ix, mainR, 0f), new Vector3(side * 1.5f, lowerY - 0.1f, 0.1f), 0.07f);
                Rod(mb, Paint2, new Vector3(ix, mainR + 0.02f, 0f), new Vector3(side * 0.55f, 1.22f, 0.35f), 0.04f, 6);
                Rod(mb, Paint2, new Vector3(ix, mainR + 0.02f, 0f), new Vector3(side * 0.55f, 1.22f, -0.35f), 0.04f, 6);
                Rod(mb, Steel, new Vector3(ix - side * 0.08f, mainR, 0f), new Vector3(wx, mainR, 0f), 0.05f, 6);
                // Стабилизатор и подкос к нему.
                Slab(mb, Paint, new Vector3(side * 0.15f, 2.6f, -6.95f), new Vector3(side * 3.6f, 2.6f, -7.45f),
                    new Vector3(side * 3.6f, 2.6f, -8.3f), new Vector3(side * 0.15f, 2.6f, -8.3f), 0.1f);
                Rod(mb, Paint2, new Vector3(side * 0.25f, 2.15f, -7.3f), new Vector3(side * 2.0f, 2.55f, -7.6f), 0.025f, 6);
            }
            // Киль (серебристый) и руль направления (красный).
            Slab(mb, Paint, new Vector3(0f, 2.75f, -6.0f), new Vector3(0f, 4.4f, -7.2f), new Vector3(0f, 4.35f, -7.95f), new Vector3(0f, 2.75f, -7.85f), 0.12f);
            Slab(mb, Accent, new Vector3(0f, 2.45f, -7.85f), new Vector3(0f, 4.35f, -7.95f), new Vector3(0f, 4.2f, -8.45f), new Vector3(0f, 2.45f, -8.55f), 0.1f);
            // Вилка хвостового колеса до низа фюзеляжа.
            for (int side = -1; side <= 1; side += 2)
                Beam(mb, Frame, new Vector3(side * 0.09f, tailWheelY, tailZ), new Vector3(side * 0.06f, 2.17f, tailZ + 0.15f), 0.03f, 0.05f);
            // Опрыскиватель: труба от бака в салоне к штанге под задней кромкой нижнего крыла, подвесы и форсунки.
            const float boomY = 1.05f, boomZ = -1.35f, boomHalf = 6.9f;
            Rod(mb, Steel, new Vector3(-boomHalf, boomY, boomZ), new Vector3(boomHalf, boomY, boomZ), 0.03f, 6);
            Rod(mb, Steel, new Vector3(0f, 1.2f, -0.9f), new Vector3(0f, boomY, boomZ), 0.05f, 6);
            foreach (float hx in new[] { 1.2f, 3.0f, 4.8f, 6.6f })
            for (int side = -1; side <= 1; side += 2)
                Beam(mb, Frame, new Vector3(side * hx, lowerY - 0.1f, -1.2f), new Vector3(side * hx, boomY, boomZ), 0.03f, 0.03f);
            for (float nx = -boomHalf + 0.3f; nx < boomHalf; nx += 0.6f)
                Box(mb, Frame, new Vector3(nx, boomY - 0.06f, boomZ), new Vector3(0.03f, 0.08f, 0.03f));

            var lod1 = new MeshBuilder();
            Loft(lod1, stations, (seg, face) => seg == 0 && face >= 3 && face <= 5 ? Glass : face == 1 || face == 7 ? Accent : Paint);
            lod1.Cylinder(Paint2, new Vector3(0f, propY, 2.8f), 0.74f, 0.7f, 10, AxisZ, true);
            Box(lod1, Paint, new Vector3(0f, upperY, upperLE - upperChord * 0.5f), new Vector3(18.2f, 0.24f, upperChord));
            for (int side = -1; side <= 1; side += 2)
            {
                Box(lod1, Paint, new Vector3(side * 3.9f, lowerY, lowerLE - lowerChord * 0.5f), new Vector3(6.4f, 0.2f, lowerChord));
                Beam(lod1, Paint, new Vector3(side * 4.6f, lowerY, -0.3f), new Vector3(side * 4.6f, upperY, -0.15f), 0.06f, 1.1f);
                Beam(lod1, Paint2, new Vector3(side * 1.6f, mainR, 0f), new Vector3(side * 1.5f, lowerY, 0.1f), 0.12f, 0.12f);
                Slab(lod1, Paint, new Vector3(side * 0.15f, 2.6f, -6.95f), new Vector3(side * 3.6f, 2.6f, -7.45f),
                    new Vector3(side * 3.6f, 2.6f, -8.3f), new Vector3(side * 0.15f, 2.6f, -8.3f), 0.1f);
            }
            Slab(lod1, Paint, new Vector3(0f, 2.75f, -6.0f), new Vector3(0f, 4.4f, -7.2f), new Vector3(0f, 4.35f, -7.95f), new Vector3(0f, 2.75f, -7.85f), 0.12f);
            Slab(lod1, Accent, new Vector3(0f, 2.45f, -7.85f), new Vector3(0f, 4.35f, -7.95f), new Vector3(0f, 4.2f, -8.45f), new Vector3(0f, 2.45f, -8.55f), 0.1f);

            var body = Body(root.transform, "Vehicle_An2", palette, mb, lod1, 0.06f, 0.004f);

            // Винт: кок и 4 лопасти в плоскости XY с шагом 20°, жёлтые законцовки; ось вращения — локальная Z.
            var prop = new MeshBuilder();
            prop.Cylinder(Paint2, new Vector3(0f, 0f, -0.15f), 0.28f, 0.42f, 12, AxisZ, true, 1f, 0.03f);
            for (int k = 0; k < 4; k++)
            {
                var spin = Quaternion.AngleAxis(45f + 90f * k, Vector3.forward);
                var rot = spin * Quaternion.AngleAxis(20f, Vector3.up);
                Box(prop, Frame, spin * new Vector3(0f, 0.6f, 0f), new Vector3(0.26f, 0.8f, 0.05f), rot);
                Box(prop, Frame, spin * new Vector3(0f, 1.3f, 0f), new Vector3(0.21f, 0.6f, 0.045f), rot);
                Box(prop, Warn, spin * new Vector3(0f, 1.7f, 0f), new Vector3(0.19f, 0.2f, 0.046f), rot);
            }
            var propMesh = M.SaveMesh(prop.BuildCompact("Vehicle_An2_Prop", palette, out var propMats), "Vehicle_An2_Prop");
            var propRenderer = MeshChild(root.transform, "Prop", new Vector3(0f, propY, propZ), propMesh, propMats);

            var main = WheelMesh("Vehicle_An2_WheelMain", palette, out var mainMats, mainR, mainW, 12, 0.012f, false, 0.26f);
            var tail = WheelMesh("Vehicle_An2_WheelTail", palette, out var tailMats, tailR, tailW, 10, 0.01f, false, 0.12f, 0f, 14);
            AddToLods(body, propRenderer,
                MeshChild(root.transform, "Wheel_L", new Vector3(-track * 0.5f, mainR, 0f), main, mainMats),
                MeshChild(root.transform, "Wheel_R", new Vector3(track * 0.5f, mainR, 0f), main, mainMats),
                MeshChild(root.transform, "Wheel_Tail", new Vector3(0f, tailWheelY, tailZ), tail, tailMats));

            // Мгла опрыскивателя: широкая «полоса» 14 м поперёк, частицы медленно опускаются.
            var spray = Fx(Marker(root.transform, "SprayBoom", new Vector3(0f, boomY, boomZ)), "SprayFx", Vector3.zero, 400,
                new Vector2(4f, 5f), new Vector2(0.3f, 0.8f), new Vector2(1.5f, 3f), new Color(0.92f, 0.95f, 0.95f, 0.3f), 0.02f);
            var shape = spray.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(2f * boomHalf, 0.3f, 0.1f);
            shape.rotation = new Vector3(90f, 0f, 0f);
            shape.randomDirectionAmount = 0.2f;
            FadeOut(spray, 2.5f, 0.2f);
            GroundMarkers(root.transform, exhaust, new Vector3(0f, 0.05f, -2.5f), 6f);

            BuildingFactory.AddBox(root, new Vector3(0f, 2.1f, -2.3f), new Vector3(1.7f, 1.85f, 12.3f));
            BuildingFactory.AddBox(root, new Vector3(0f, upperY, upperLE - upperChord * 0.5f), new Vector3(18.2f, 0.24f, upperChord));
            BuildingFactory.AddBox(root, new Vector3(0f, lowerY, lowerLE - lowerChord * 0.5f), new Vector3(14.2f, 0.2f, lowerChord));
            return root;
        }
    }
}
