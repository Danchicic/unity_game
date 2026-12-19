using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Village.CameraRig;
using Village.Characters;
using Village.EditorTools.World;
using Village.Interior;
using B = Village.EditorTools.World.BuildingFactory;
using Debug = UnityEngine.Debug;
using F = Village.EditorTools.Interior.InteriorFactory;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.Interior
{
    /// <summary>
    /// Собирает сцену 02_House — горницу деревенской избы (практики 8–11) — с нуля, кодом.
    /// Комната собрана в точке HouseRoom.Origin (за краем карты деревни), чтобы её можно было догрузить в деревню
    /// аддитивно. Координаты ниже — локальные от корня: горница x −3…3, z −2,5…2,5, потолок 2,7 м, стены 0,2 м;
    /// сени x 3,2…5,4, z −0,2…2,5 (за дверью на востоке). Окна: два на юг (x = ±1,2) и одно на запад.
    /// Состав: печь (затопить E), стол, лавка, табуретки, кровать, буфет со стеклянными дверцами и шкаф (HingeJoint),
    /// мелкие предметы (Rigidbody 5 г – 3 кг, физматериалы), абажур и настольная лампа (выключатель у двери),
    /// напольный вентилятор с зоной ветра, жалюзи на южном окне, портал во двор в сенях.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class HouseSceneBuilder
    {
        public const string ScenePath = "Assets/Village/Scenes/02_House.unity";
        const string VillagerPrefabPath = M.PrefabsFolder + "/Villager.prefab";
        const float H = 2.7f, T = 0.2f;
        const float SillY = 0.85f, WindowTop = 1.95f;

        [MenuItem("Деревня/5. Собрать сцену 02_House", priority = 5)]
        public static void Build()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var timer = Stopwatch.StartNew();
            M.ResetCache();
            M.EnsureFolders();
            F.Begin();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("Горница (02_House)");
            root.transform.position = HouseRoom.Origin;
            var house = root.AddComponent<HouseRoom>();
            var rt = root.transform;

            var shell = Group(rt, "Изба (статика)");
            BuildShell(shell);
            BuildDecor(shell);
            var stove = BuildStove(shell);
            BuildYardMockup(Group(rt, "Двор-макет за окнами"));

            var furniture = Group(rt, "Мебель и предметы (Dynamic)");
            var items = new List<Grabbable>();
            var doors = new List<HingedDoor>();
            BuildFurniture(furniture, items, doors, out var lampLight, out var lampBulb);
            var entrance = BuildEntranceDoor(Group(rt, "Двери (HingeJoint)"));
            doors.Insert(0, entrance);

            var lights = Group(rt, "Свет");
            var (chandelier, bulb) = BuildChandelier(lights);
            var lightSwitch = BuildSwitch(lights, chandelier, bulb, lampLight, lampBulb);
            var windowLight = BuildWindowLight(lights);
            var hall = new GameObject("Лампочка в сенях (Point)").AddComponent<Light>();
            hall.transform.SetParent(lights, false);
            hall.transform.localPosition = new Vector3(4.3f, 2.4f, 1.15f);
            hall.type = LightType.Point;
            hall.color = new Color(1f, 0.85f, 0.65f);
            hall.intensity = 1.2f;
            hall.range = 4f;

            var fan = BuildFan(Group(rt, "Вентилятор"));
            var blinds = BuildBlinds(Group(rt, "Жалюзи"), windowLight);

            // Портал в сенях (лицо −X, в сени) и точка вида во двор-макет (лицо +X) — для автономного режима.
            var exit = F.Portal("Портал во двор", rt, 0.95f, 2.0f, "House");
            exit.transform.SetLocalPositionAndRotation(new Vector3(5.38f, 0f, 1.15f), Quaternion.LookRotation(Vector3.left));
            var yardView = new GameObject("Точка вида во двор (макет)").transform;
            yardView.SetParent(rt, false);
            yardView.SetLocalPositionAndRotation(new Vector3(5.62f, 0f, 1.15f), Quaternion.LookRotation(Vector3.right));

            // Системы: «навести/нажать», вид от 1-го лица, шпаргалка, сохранения.
            var sys = Group(rt, "Системы горницы").gameObject;
            var hands = new GameObject("Руки (кинематическое тело)");
            hands.transform.SetParent(sys.transform, false);
            var handsBody = hands.AddComponent<Rigidbody>();
            handsBody.isKinematic = true;
            handsBody.useGravity = false;
            handsBody.interpolation = RigidbodyInterpolation.Interpolate;
            var view = sys.AddComponent<InteriorView>();
            view.room = house;
            var interactor = sys.AddComponent<HouseInteractor>();
            interactor.room = house;
            interactor.fan = fan;
            interactor.blinds = blinds;
            interactor.view = view;
            interactor.hands = handsBody;
            sys.AddComponent<InteriorHud>().interactor = interactor;
            var state = sys.AddComponent<InteriorState>();
            state.roomRoot = rt;
            state.items = items.ToArray();
            state.doors = doors.ToArray();
            state.lightSwitch = lightSwitch;
            state.fan = fan;
            state.blinds = blinds;
            state.stove = stove;

            var rig = BuildStandaloneRig(rt, out var villager);
            house.exitPortal = exit;
            house.yardViewPoint = yardView;
            house.standaloneRig = rig;
            house.standaloneVillager = villager;
            house.interactor = interactor;
            house.view = view;
            house.bounds = new Bounds(rt.TransformPoint(new Vector3(1.2f, 1.35f, 0f)), new Vector3(8.8f, 3f, 5.4f));
            rig.SetActive(false);

            B.MarkStatic(shell.gameObject);
            EditorSceneManager.SaveScene(scene, ScenePath);
            MenuSceneBuilder.SyncBuildScenes();
            AssetDatabase.SaveAssets();
            Debug.Log($"[Village] Сцена 02_House собрана за {timer.Elapsed.TotalSeconds:0.0} с: {items.Count} физических предметов, {doors.Count} дверей");
        }

        static Transform Group(Transform parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        // ---------- Коробка избы ----------

        sealed class Shell
        {
            public readonly MeshBuilder mb = new();
            public GameObject colliders;

            public void Solid(int sub, Vector3 center, Vector3 size, PhysicsMaterial pm = null)
            {
                mb.Box(sub, center, size, default, 1f, true);
                F.Box(colliders, center, size, pm);
            }

            /// <summary>
            /// Стена от a до b вдоль X (alongX) или Z на постоянной координате fixedC с проёмами
            /// (x — центр, y — ширина, z — низ, w — верх): режем на куски «до проёма», «под», «над».
            /// </summary>
            public void Wall(bool alongX, float fixedC, float a, float b, params Vector4[] openings)
            {
                float cursor = a;
                foreach (var o in openings.OrderBy(o => o.x))
                {
                    float o0 = o.x - o.y * 0.5f, o1 = o.x + o.y * 0.5f;
                    Piece(alongX, fixedC, cursor, o0, 0f, H);
                    Piece(alongX, fixedC, o0, o1, 0f, o.z);
                    Piece(alongX, fixedC, o0, o1, o.w, H);
                    cursor = o1;
                }
                Piece(alongX, fixedC, cursor, b, 0f, H);
            }

            void Piece(bool alongX, float fixedC, float s0, float s1, float y0, float y1)
            {
                if (s1 - s0 < 0.001f || y1 - y0 < 0.001f) return;
                float along = (s0 + s1) * 0.5f, y = (y0 + y1) * 0.5f;
                Solid(0, alongX ? new Vector3(along, y, fixedC) : new Vector3(fixedC, y, along),
                    alongX ? new Vector3(s1 - s0, y1 - y0, T) : new Vector3(T, y1 - y0, s1 - s0));
            }
        }

        static void BuildShell(Transform parent)
        {
            var s = new Shell { colliders = new GameObject("Коллайдеры стен и пола") };
            s.colliders.transform.SetParent(parent, false);

            s.Solid(1, new Vector3(1.2f, -0.1f, 0f), new Vector3(8.8f, 0.2f, 5.4f), F.PhysFloor);   // пол
            s.Solid(2, new Vector3(1.2f, H + 0.1f, 0f), new Vector3(8.8f, 0.2f, 5.4f));             // потолок
            for (int i = -1; i <= 1; i++)                                                            // матицы
                s.mb.Box(2, new Vector3(i * 2f, H - 0.08f, 0f), new Vector3(0.16f, 0.16f, 5f));

            var south1 = new Vector4(-1.2f, 1f, SillY, WindowTop);
            var south2 = new Vector4(1.2f, 1f, SillY, WindowTop);
            var west = new Vector4(0.3f, 0.9f, SillY, WindowTop);
            var door = new Vector4(1.2f, 0.9f, 0f, 2f);
            s.Wall(true, -2.6f, -3.2f, 3.2f, south1, south2);     // юг горницы
            s.Wall(true, 2.6f, -3.2f, 5.6f);                      // север (горница и сени)
            s.Wall(false, -3.1f, -2.5f, 2.5f, west);              // запад
            s.Wall(false, 3.1f, -2.5f, 2.5f, door);               // восток: дверь в сени
            s.Wall(true, -0.3f, 3.2f, 5.6f);                      // юг сеней
            s.Wall(false, 5.5f, -0.2f, 2.5f);                     // восток сеней (портал)

            // Окна: наличники, подоконник, переплёт; стекло — отдельно (прозрачное, без теней).
            Window(s.mb, parent, true, -2.6f, 1f, south1, "Окно южное левое (жалюзи)");
            Window(s.mb, parent, true, -2.6f, 1f, south2, "Окно южное правое");
            Window(s.mb, parent, false, -3.1f, 1f, west, "Окно западное");
            // Наличники двери в сени с обеих сторон.
            foreach (float side in new[] { -1f, 1f })
            {
                float x = 3.1f + side * (T * 0.5f + 0.015f);
                s.mb.Box(3, new Vector3(x, 1f, 0.71f), new Vector3(0.03f, 2.04f, 0.08f));
                s.mb.Box(3, new Vector3(x, 1f, 1.69f), new Vector3(0.03f, 2.04f, 0.08f));
                s.mb.Box(3, new Vector3(x, 2.04f, 1.2f), new Vector3(0.03f, 0.08f, 1.06f));
            }
            // Плинтус по периметру горницы.
            s.mb.Box(1, new Vector3(0f, 0.05f, -2.49f), new Vector3(6f, 0.1f, 0.02f));
            s.mb.Box(1, new Vector3(0f, 0.05f, 2.49f), new Vector3(6f, 0.1f, 0.02f));

            var mesh = M.SaveMesh(s.mb.BuildCompact("House_Shell", new[] { F.Logs, F.Floor, F.Ceiling, M.Trim }, out var materials), "House_Shell");
            var go = new GameObject("Стены, пол, потолок");
            go.transform.SetParent(parent, false);
            go.transform.SetSiblingIndex(0);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = materials;
        }

        static void Window(MeshBuilder mb, Transform parent, bool alongX, float fixedC, float inward, Vector4 o, string name)
        {
            float w = o.y, h = o.w - o.z, cy = (o.z + o.w) * 0.5f;
            Vector3 P(float along, float y, float off) => alongX ? new Vector3(along, y, fixedC + off) : new Vector3(fixedC + off, y, along);
            Vector3 S(float along, float y, float depth) => alongX ? new Vector3(along, y, depth) : new Vector3(depth, y, along);
            float face = inward * (T * 0.5f + 0.015f);
            // Наличник (3) и подоконник.
            mb.Box(3, P(o.x - w * 0.5f - 0.04f, cy, face), S(0.08f, h + 0.16f, 0.03f));
            mb.Box(3, P(o.x + w * 0.5f + 0.04f, cy, face), S(0.08f, h + 0.16f, 0.03f));
            mb.Box(3, P(o.x, o.w + 0.05f, face), S(w + 0.16f, 0.1f, 0.03f));
            mb.Box(3, P(o.x, o.z - 0.02f, inward * (T * 0.5f + 0.06f)), S(w + 0.2f, 0.04f, 0.14f));
            // Переплёт: рамка и крест.
            mb.Box(3, P(o.x, cy, 0f), S(0.045f, h, 0.06f));
            mb.Box(3, P(o.x, o.z + h * 0.66f, 0f), S(w, 0.045f, 0.06f));
            mb.Box(3, P(o.x - w * 0.5f + 0.02f, cy, 0f), S(0.04f, h, 0.06f));
            mb.Box(3, P(o.x + w * 0.5f - 0.02f, cy, 0f), S(0.04f, h, 0.06f));
            mb.Box(3, P(o.x, o.z + 0.02f, 0f), S(w, 0.04f, 0.06f));
            mb.Box(3, P(o.x, o.w - 0.02f, 0f), S(w, 0.04f, 0.06f));

            var glass = F.Visual("Стекло: " + name, parent, $"House_Glass_{w:0.00}", new[] { F.ClearGlass }, g =>
                g.Box(0, Vector3.zero, new Vector3(w - 0.04f, h - 0.04f, 0.006f), default, 1f, true), false);
            glass.transform.localPosition = P(o.x, cy, -inward * 0.02f);
            glass.transform.localRotation = alongX ? Quaternion.identity : Quaternion.Euler(0f, 90f, 0f);
            glass.GetComponent<MeshRenderer>().receiveShadows = false;
            F.Box(glass, Vector3.zero, new Vector3(w - 0.04f, h - 0.04f, 0.02f), F.PhysGlass);
        }

        static void BuildDecor(Transform parent)
        {
            // Половик под столом, полка с иконой в красном углу (по диагонали от печи), вешалка в сенях.
            F.Visual("Половик", parent, "House_Rug", new[] { F.Rug }, mb =>
            {
                mb.Box(0, new Vector3(0.3f, 0.004f, -0.75f), new Vector3(2.3f, 0.008f, 1.3f));
                mb.Box(0, new Vector3(1.9f, 0.004f, 0.6f), new Vector3(0.9f, 0.008f, 1.6f));
            }, false);
            F.Visual("Красный угол", parent, "House_IconShelf", new[] { F.Wood, F.Lid, F.Fabric }, mb =>
            {
                mb.Box(0, new Vector3(2.78f, 1.85f, -2.28f), new Vector3(0.36f, 0.03f, 0.36f), Quaternion.Euler(0f, 45f, 0f));
                mb.Box(1, new Vector3(2.8f, 2.06f, -2.3f), new Vector3(0.22f, 0.28f, 0.02f), Quaternion.Euler(0f, 45f, 0f));
                mb.Box(2, new Vector3(2.75f, 1.8f, -2.25f), new Vector3(0.5f, 0.12f, 0.01f), Quaternion.Euler(0f, 45f, 0f));
            });
            F.Visual("Вешалка в сенях", parent, "House_Hooks", new[] { F.WoodDark, F.Fabric }, mb =>
            {
                mb.Box(0, new Vector3(4.3f, 1.75f, 2.48f), new Vector3(1.2f, 0.08f, 0.03f));
                mb.Box(1, new Vector3(4.0f, 1.3f, 2.4f), new Vector3(0.4f, 0.8f, 0.12f));
            });
            // Тумбочка у кровати — статика, на ней настольная лампа.
            F.Visual("Тумбочка", parent, "House_Nightstand", new[] { F.WoodDark }, mb =>
                mb.Box(0, new Vector3(0.45f, 0.275f, 2.25f), new Vector3(0.45f, 0.55f, 0.4f)));
            var col = new GameObject("Коллайдеры обстановки");
            col.transform.SetParent(parent, false);
            F.Box(col, new Vector3(0.45f, 0.275f, 2.25f), new Vector3(0.45f, 0.55f, 0.4f), F.PhysWood);
        }

        static StoveFire BuildStove(Transform parent)
        {
            var go = new GameObject("Русская печь (E — затопить)");
            go.transform.SetParent(parent, false);
            F.Visual("Вид", go.transform, "House_Stove", new[] { F.Whitewash, F.Soot, M.Brick }, mb =>
            {
                mb.Box(0, new Vector3(-2.275f, 0.85f, 1.725f), new Vector3(1.45f, 1.7f, 1.55f));
                mb.Box(0, new Vector3(-2.275f, 1.73f, 1.725f), new Vector3(1.5f, 0.06f, 1.6f));        // лежанка
                mb.Box(2, new Vector3(-2.6f, 2.2f, 2.2f), new Vector3(0.55f, 1.0f, 0.5f));             // труба к потолку
                mb.Box(0, new Vector3(-1.4f, 0.7f, 1.6f), new Vector3(0.3f, 0.06f, 0.62f));            // шесток
                mb.Box(1, new Vector3(-1.555f, 0.95f, 1.6f), new Vector3(0.02f, 0.42f, 0.52f));        // устье
                mb.Box(1, new Vector3(-1.555f, 0.35f, 2.1f), new Vector3(0.02f, 0.18f, 0.22f));        // печурка
            });
            var flame = F.Visual("Пламя", go.transform, "House_Flame", new[] { F.Flame }, mb =>
                mb.Box(0, new Vector3(-1.54f, 0.86f, 1.6f), new Vector3(0.004f, 0.18f, 0.38f)), false);
            F.Box(go, new Vector3(-2.275f, 0.85f, 1.725f), new Vector3(1.45f, 1.7f, 1.55f), F.PhysWood);
            F.Box(go, new Vector3(-2.6f, 2.2f, 2.2f), new Vector3(0.55f, 1.0f, 0.5f));
            F.Box(go, new Vector3(-1.4f, 0.7f, 1.6f), new Vector3(0.3f, 0.06f, 0.62f), F.PhysWood);

            var light = new GameObject("Огонь в печи (Point)").AddComponent<Light>();
            light.transform.SetParent(go.transform, false);
            light.transform.localPosition = new Vector3(-1.25f, 1.0f, 1.6f);
            light.type = LightType.Point;
            light.color = new Color(1f, 0.55f, 0.2f);
            light.range = 4.5f;
            light.shadows = LightShadows.None;

            var fire = go.AddComponent<StoveFire>();
            fire.title = "русская печь";
            fire.fireLight = light;
            fire.flame = flame.GetComponent<Renderer>();
            fire.lit = false;
            return fire;
        }

        // ---------- Мебель и предметы ----------

        static void BuildFurniture(Transform parent, List<Grabbable> items, List<HingedDoor> doors, out Light lampLight, out Renderer lampBulb)
        {
            items.Add(F.Table(parent, new Vector3(0.3f, 0f, -0.75f), 0f));
            items.Add(F.Bench(parent, "bench", new Vector3(0.3f, 0f, -1.55f), 0f));
            items.Add(F.Stool(parent, "stool1", new Vector3(0f, 0f, 0.1f), 10f));
            items.Add(F.Stool(parent, "stool2", new Vector3(0.75f, 0f, 0.1f), -8f));
            F.Bed(parent, new Vector3(1.975f, 0f, 2.03f), 0f);

            // На столе (столешница на 0,76 м): кружки, стаканчики, бумаги, газета, клубок, банка, яблоки.
            const float top = 0.761f;
            items.Add(F.Mug(parent, "mug1", new Vector3(0f, top, -0.55f), 30f, false));
            items.Add(F.Mug(parent, "mug2", new Vector3(0.6f, top, -0.98f), -60f, true));
            items.Add(F.PaperCup(parent, "papercup1", new Vector3(-0.15f, top, -0.95f)));
            items.Add(F.PaperCup(parent, "papercup2", new Vector3(-0.3f, top, -0.62f)));
            items.Add(F.Sheet(parent, "sheet1", new Vector3(-0.1f, top, -0.75f), 12f));
            items.Add(F.Sheet(parent, "sheet2", new Vector3(0.05f, top + 0.005f, -0.8f), -20f));
            items.Add(F.Sheet(parent, "sheet3", new Vector3(0.2f, top, -0.55f), 75f));
            items.Add(F.NewspaperItem(parent, "newspaper", new Vector3(0.45f, top, -0.7f), 15f));
            items.Add(F.YarnBall(parent, "yarn", new Vector3(-0.32f, top + 0.05f, -0.42f)));
            items.Add(F.JamJar(parent, "jar_table", new Vector3(0.82f, top, -0.55f)));
            items.Add(F.Apple(parent, "apple1", new Vector3(0.7f, top + 0.037f, -0.85f), false));
            items.Add(F.Apple(parent, "apple2", new Vector3(0.79f, top + 0.037f, -0.82f), true));
            items.Add(F.Apple(parent, "apple3", new Vector3(0.75f, top + 0.037f, -0.94f), false));
            items.Add(F.Apple(parent, "apple4", new Vector3(0.86f, top + 0.037f, -0.95f), false));
            // Чугунок на шестке печи, ведро в сенях, лампа на тумбочке.
            items.Add(F.Pot(parent, "pot", new Vector3(-1.4f, 0.731f, 1.6f)));
            items.Add(F.Bucket(parent, "bucket", new Vector3(4.0f, 0.001f, 2.05f)));
            var lamp = F.TableLamp(parent, "lamp", new Vector3(0.45f, 0.551f, 2.25f), out lampLight, out lampBulb);
            items.Add(lamp);

            // Буфет со стеклянными дверцами у северной стены (лицо на юг), внутри посуда.
            var buffet = F.MakeCabinet(parent, "buffet", "Буфет (стеклянные дверцы)", "буфет", new Vector3(-0.7f, 0f, 2.265f), 180f,
                1.2f, 0.45f, 1.9f, new[] { 0.75f, 1.3f }, true, 55f);
            items.Add(buffet.body.GetComponent<Grabbable>());
            doors.AddRange(buffet.doors);
            Vector3 InBuffet(Vector3 p) => parent.InverseTransformPoint(buffet.body.TransformPoint(p));
            items.Add(F.Plate(parent, "plate1", InBuffet(new Vector3(-0.3f, 0.081f, 0f)), buffet));
            items.Add(F.Plate(parent, "plate2", InBuffet(new Vector3(-0.3f, 0.103f, 0f)), buffet));
            items.Add(F.Plate(parent, "plate3", InBuffet(new Vector3(0.25f, 0.081f, 0f)), buffet));
            items.Add(F.Cup(parent, "cup1", InBuffet(new Vector3(-0.25f, 0.761f, 0.03f)), buffet));
            items.Add(F.Cup(parent, "cup2", InBuffet(new Vector3(0.2f, 0.761f, 0.03f)), buffet));
            items.Add(F.Mug(parent, "mug3", InBuffet(new Vector3(0f, 1.311f, 0.02f)), 90f, true, buffet));

            // Шкаф с деревянными дверцами у западной стены (лицо на восток): книги и варенье.
            var wardrobe = F.MakeCabinet(parent, "wardrobe", "Шкаф (деревянные дверцы)", "шкаф", new Vector3(-2.715f, 0f, -1.85f), 90f,
                1.0f, 0.55f, 1.95f, new[] { 0.9f, 1.45f }, false, 65f);
            items.Add(wardrobe.body.GetComponent<Grabbable>());
            doors.AddRange(wardrobe.doors);
            Vector3 InWardrobe(Vector3 p) => parent.InverseTransformPoint(wardrobe.body.TransformPoint(p));
            items.Add(F.Book(parent, "book1", InWardrobe(new Vector3(-0.3f, 0.911f, 0f)), F.BookRed, wardrobe));
            items.Add(F.Book(parent, "book2", InWardrobe(new Vector3(-0.25f, 0.911f, 0f)), F.BookGreen, wardrobe));
            items.Add(F.Book(parent, "book3", InWardrobe(new Vector3(-0.2f, 0.911f, 0f)), F.BookBlue, wardrobe));
            items.Add(F.JamJar(parent, "jar1", InWardrobe(new Vector3(0.1f, 1.461f, 0f)), wardrobe));
            items.Add(F.JamJar(parent, "jar2", InWardrobe(new Vector3(0.28f, 1.461f, 0.05f)), wardrobe));
            items.Add(F.JamJar(parent, "jar3", InWardrobe(new Vector3(0f, 0.081f, 0f)), wardrobe));
        }

        /// <summary>Дверь горница → сени: петли на южном краю, открывается в сени (+X), угол 0…100°.</summary>
        static HingedDoor BuildEntranceDoor(Transform parent)
        {
            const float w = 0.88f, h = 1.97f, t = 0.05f;
            var go = new GameObject("Дверь в сени (HingeJoint)");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(3.1f, 0.006f + h * 0.5f, 1.2f);
            F.Visual("Вид", go.transform, "House_EntranceDoor", new[] { M.Door, F.Chrome }, mb =>
            {
                mb.Box(0, Vector3.zero, new Vector3(t, h, w));
                for (int i = -1; i <= 1; i += 2)
                    mb.Box(0, new Vector3(i * (t * 0.5f + 0.008f), 0.45f, 0f), new Vector3(0.016f, 0.08f, w - 0.1f));
                for (int i = -1; i <= 1; i += 2)
                    mb.Box(1, new Vector3(i * (t * 0.5f + 0.03f), 0f, 0.33f), new Vector3(0.02f, 0.03f, 0.12f));
            });
            F.Box(go, Vector3.zero, new Vector3(t, h, w), F.PhysWood);
            var body = F.Body(go, 18f, false, 0.1f, 0.8f);
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            var hinge = go.AddComponent<HingeJoint>();
            hinge.anchor = new Vector3(t * 0.5f, 0f, -w * 0.5f);    // ребро со стороны сеней — полотно не задевает косяк
            hinge.axis = Vector3.up;
            hinge.useLimits = true;
            hinge.limits = new JointLimits { min = 0f, max = 100f };
            var door = go.AddComponent<HingedDoor>();
            door.title = "дверь в сени";
            door.openAngle = 95f;
            door.spring = 30f;
            door.damper = 6f;
            var audio = go.AddComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.spatialBlend = 1f;
            audio.maxDistance = 15f;
            return door;
        }

        // ---------- Свет ----------

        static (Light, Renderer) BuildChandelier(Transform parent)
        {
            var go = new GameObject("Абажур над столом");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0.3f, 0f, -0.75f);
            F.Visual("Вид", go.transform, "House_Chandelier", new[] { F.CastIron, F.Shade }, mb =>
            {
                mb.Cylinder(0, new Vector3(0f, 2.05f, 0f), 0.008f, 0.65f, 6);
                mb.Cylinder(0, new Vector3(0f, 2.04f, 0f), 0.06f, 0.03f, 10);
                mb.Cylinder(1, new Vector3(0f, 1.84f, 0f), 0.34f, 0.22f, 20, default, false, 1f, 0.1f);
            });
            var bulb = F.Visual("Лампочка", go.transform, "House_Bulb", new[] { F.Bulb }, mb =>
                mb.Ellipsoid(0, new Vector3(0f, 1.93f, 0f), Vector3.one * 0.05f, 5, 8), false).GetComponent<Renderer>();
            var light = new GameObject("Люстра (Point)").AddComponent<Light>();
            light.transform.SetParent(go.transform, false);
            light.transform.localPosition = new Vector3(0f, 1.9f, 0f);
            light.type = LightType.Point;
            light.range = 7f;
            light.intensity = 3.5f;
            light.shadows = LightShadows.Soft;
            light.shadowNearPlane = 0.1f;
            return (light, bulb);
        }

        static LightSwitch BuildSwitch(Transform parent, Light chandelier, Renderer bulb, Light lamp, Renderer lampBulb)
        {
            var go = new GameObject("Выключатель (E)");
            go.transform.SetParent(parent, false);
            go.transform.SetLocalPositionAndRotation(new Vector3(2.999f, 1.25f, 0.5f), Quaternion.LookRotation(Vector3.left));
            F.Visual("Рамка", go.transform, "House_SwitchPlate", new[] { M.PaintedWhite }, mb =>
                mb.Box(0, new Vector3(0f, 0f, 0.006f), new Vector3(0.08f, 0.12f, 0.012f)));
            var rocker = F.Visual("Клавиша", go.transform, "House_SwitchKey", new[] { F.SwitchKey }, mb =>
                mb.Box(0, Vector3.zero, new Vector3(0.05f, 0.075f, 0.014f)));
            rocker.transform.localPosition = new Vector3(0f, 0f, 0.016f);
            F.Box(go, new Vector3(0f, 0f, 0.02f), new Vector3(0.1f, 0.14f, 0.06f));
            var audio = go.AddComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.spatialBlend = 1f;
            var sw = go.AddComponent<LightSwitch>();
            sw.title = "выключатель";
            sw.ceilingLights = new[] { chandelier };
            sw.ceilingBulbs = new[] { bulb };
            sw.lampLight = lamp;
            sw.lampBulb = lampBulb;
            sw.rocker = rocker.transform;
            sw.mode = 1;
            return sw;
        }

        /// <summary>«Солнце в окне»: Spot снаружи южного окна с жалюзи, с мягкими тенями (полосы от ламелей).</summary>
        static Light BuildWindowLight(Transform parent)
        {
            var light = new GameObject("Свет из окна (Spot)").AddComponent<Light>();
            light.transform.SetParent(parent, false);
            var from = new Vector3(-1.6f, 3.3f, -5.2f);
            var to = new Vector3(-0.6f, 0f, -1.0f);
            light.transform.SetLocalPositionAndRotation(from, Quaternion.LookRotation(to - from));
            light.type = LightType.Spot;
            light.spotAngle = 42f;
            light.innerSpotAngle = 28f;
            light.range = 10f;
            light.intensity = 12f;
            light.color = new Color(1f, 0.95f, 0.85f);
            light.shadows = LightShadows.Soft;
            return light;
        }

        // ---------- Вентилятор ----------

        static FloorFan BuildFan(Transform parent)
        {
            var root = new GameObject("Вентилятор напольный (E, G, Shift+G)");
            root.transform.SetParent(parent, false);
            root.transform.SetLocalPositionAndRotation(new Vector3(-1.9f, 0f, -0.75f), Quaternion.Euler(0f, 90f, 0f));
            F.Visual("Подставка", root.transform, "House_FanBase", new[] { F.Plastic, F.Chrome }, mb =>
            {
                mb.Cylinder(0, Vector3.zero, 0.2f, 0.04f, 16);
                mb.Cylinder(1, new Vector3(0f, 0.04f, 0f), 0.014f, 0.9f, 8);
            });
            F.Box(root, new Vector3(0f, 0.02f, 0f), new Vector3(0.38f, 0.04f, 0.38f));
            F.Box(root, new Vector3(0f, 0.5f, 0f), new Vector3(0.05f, 0.9f, 0.05f));

            var head = new GameObject("Голова (поворот ±40°)");
            head.transform.SetParent(root.transform, false);
            head.transform.localPosition = new Vector3(0f, 1.02f, 0f);
            var headBody = head.AddComponent<Rigidbody>();       // кинематическое тело: триггер ветра едет с головой
            headBody.isKinematic = true;
            headBody.useGravity = false;
            var aim = new GameObject("Ось потока (наклон 6°)");
            aim.transform.SetParent(head.transform, false);
            aim.transform.localRotation = Quaternion.Euler(6f, 0f, 0f);
            var forward = Quaternion.Euler(90f, 0f, 0f);         // ось цилиндра Y → вперёд (+Z)
            F.Visual("Мотор и решётка", aim.transform, "House_FanHead", new[] { F.Plastic, F.Chrome }, mb =>
            {
                mb.Cylinder(0, new Vector3(0f, 0f, -0.2f), 0.075f, 0.17f, 14, forward);
                mb.Cylinder(1, new Vector3(0f, 0f, -0.04f), 0.21f, 0.15f, 24, forward, false);
                for (int i = 0; i < 6; i++)
                    mb.Box(1, new Vector3(0f, 0f, 0.105f), new Vector3(0.42f, 0.006f, 0.006f), Quaternion.Euler(0f, 0f, i * 30f));
                mb.Cylinder(0, new Vector3(0f, 0f, 0.1f), 0.04f, 0.012f, 12, forward);
            });
            F.Box(aim, new Vector3(0f, 0f, -0.05f), new Vector3(0.44f, 0.44f, 0.32f));

            var rotor = new GameObject("Крыльчатка");
            rotor.transform.SetParent(aim.transform, false);
            rotor.transform.localPosition = new Vector3(0f, 0f, 0.03f);
            F.Visual("Лопасти", rotor.transform, "House_FanRotor", new[] { F.Blade, F.Plastic }, mb =>
            {
                for (int i = 0; i < 3; i++)
                {
                    var q = Quaternion.Euler(0f, 0f, i * 120f);
                    mb.Box(0, q * new Vector3(0f, 0.1f, 0f), new Vector3(0.09f, 0.16f, 0.008f), q * Quaternion.Euler(0f, 22f, 0f));
                }
                mb.Cylinder(1, new Vector3(0f, 0f, -0.02f), 0.035f, 0.05f, 12, Quaternion.Euler(90f, 0f, 0f));
            });

            var ribbons = new Transform[3];
            for (int i = 0; i < 3; i++)
            {
                var r = F.Visual($"Ленточка {i + 1}", aim.transform, "House_FanRibbon", new[] { F.Ribbon }, mb =>
                    mb.Quad(0, new Vector3(0.012f, -0.28f, 0f), new Vector3(0.012f, 0f, 0f), new Vector3(-0.012f, 0f, 0f), new Vector3(-0.012f, -0.28f, 0f)), false);
                r.transform.localPosition = new Vector3((i - 1) * 0.1f, 0.19f, 0.115f);
                ribbons[i] = r.transform;
            }

            var air = new GameObject("Поток воздуха (триггер, конус 28°)");
            air.transform.SetParent(aim.transform, false);
            var sphere = air.AddComponent<SphereCollider>();
            sphere.isTrigger = true;
            sphere.radius = 3.5f;
            var flow = air.AddComponent<FanAirflow>();

            var fan = root.AddComponent<FloorFan>();
            fan.title = "вентилятор";
            fan.head = head.transform;
            fan.rotor = rotor.transform;
            fan.ribbons = ribbons;
            flow.fan = fan;
            var audio = root.AddComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.spatialBlend = 1f;
            return fan;
        }

        // ---------- Жалюзи ----------

        static Blinds BuildBlinds(Transform parent, Light windowLight)
        {
            const int n = 24;
            const float spacing = 0.045f, topY = 2.02f, width = 1.1f;
            var go = new GameObject("Жалюзи на южном окне (J)");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(-1.2f, 0f, -2.43f);
            F.Visual("Карниз", go.transform, "House_BlindsRail", new[] { F.BlindsSlat }, mb =>
                mb.Box(0, new Vector3(0f, topY + 0.02f, 0f), new Vector3(width + 0.04f, 0.04f, 0.06f), default, 1f, true));
            var slats = new Transform[n];
            for (int i = 0; i < n; i++)
            {
                var s = F.Visual($"Ламель {i + 1}", go.transform, "House_BlindSlat", new[] { F.BlindsSlat }, mb =>
                    mb.Box(0, Vector3.zero, new Vector3(width, 0.004f, 0.05f), default, 1f, true));
                s.transform.localPosition = new Vector3(0f, topY - spacing * (i + 1), 0f);
                slats[i] = s.transform;
            }
            var rail = F.Visual("Нижняя планка", go.transform, "House_BlindsBottom", new[] { F.BlindsSlat }, mb =>
                mb.Box(0, Vector3.zero, new Vector3(width + 0.02f, 0.02f, 0.055f), default, 1f, true));
            rail.transform.localPosition = new Vector3(0f, topY - spacing * (n + 1), 0f);
            F.Box(go, new Vector3(0f, (topY + SillY) * 0.5f, 0f), new Vector3(width + 0.04f, topY - SillY, 0.06f));

            var blinds = go.AddComponent<Blinds>();
            blinds.title = "жалюзи";
            blinds.slats = slats;
            blinds.bottomRail = rail.transform;
            blinds.topY = topY;
            blinds.spacing = spacing;
            blinds.slatWidth = 0.05f;
            blinds.windowLight = windowLight;
            blinds.windowIntensity = windowLight.intensity;
            blinds.state = 1;                                    // старт: ламели открыты, жалюзи опущены
            var audio = go.AddComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.spatialBlend = 1f;
            return blinds;
        }

        // ---------- Двор за окнами ----------

        static void BuildYardMockup(Transform parent)
        {
            F.Visual("Земля", parent, "House_YardGround", new[] { F.Grass, M.Concrete }, mb =>
            {
                mb.Box(0, new Vector3(1.2f, -0.6f, 0f), new Vector3(60f, 0.2f, 60f));
                mb.Box(1, new Vector3(1.2f, -0.25f, 0f), new Vector3(9.0f, 0.5f, 5.6f));     // фундамент избы
            }, false);
            var ground = new GameObject("Коллайдер земли");
            ground.transform.SetParent(parent, false);
            F.Box(ground, new Vector3(1.2f, -0.6f, 0f), new Vector3(60f, 0.2f, 60f), F.PhysFloor);

            F.Visual("Забор, деревья, соседи", parent, "House_YardProps",
                new[] { M.FenceWood, M.Bark, M.Leaves(0), M.WallPlanks(2), M.Roof(1), M.Leaves(1) }, mb =>
                {
                    // Забор-штакетник 26×26 м вокруг избы.
                    for (float a = -12f; a <= 14.01f; a += 0.25f)
                    {
                        mb.Box(0, new Vector3(a, -0.5f + 0.6f, -12f), new Vector3(0.08f, 1.2f, 0.02f));
                        mb.Box(0, new Vector3(a, -0.5f + 0.6f, 14f), new Vector3(0.08f, 1.2f, 0.02f));
                        mb.Box(0, new Vector3(-12f, -0.5f + 0.6f, a - 1f), new Vector3(0.02f, 1.2f, 0.08f));
                        mb.Box(0, new Vector3(14f, -0.5f + 0.6f, a - 1f), new Vector3(0.02f, 1.2f, 0.08f));
                    }
                    // Деревья: ствол и две «шапки» листвы.
                    foreach (var p in new[] { new Vector3(-6f, 0f, -7f), new Vector3(5f, 0f, -8f), new Vector3(-8f, 0f, 4f), new Vector3(9f, 0f, 5f), new Vector3(10f, 0f, -4f) })
                    {
                        mb.Cylinder(1, p + Vector3.down * 0.5f, 0.15f, 2.6f, 8);
                        int leaves = p.x > 0 ? 5 : 2;
                        mb.Ellipsoid(leaves, p + new Vector3(0f, 2.6f, 0f), new Vector3(1.6f, 1.3f, 1.6f), 6, 10);
                        mb.Ellipsoid(leaves, p + new Vector3(0.4f, 3.5f, 0.2f), new Vector3(1.1f, 0.9f, 1.1f), 6, 10);
                    }
                    // Соседские избы на юге и на востоке.
                    foreach (var (c, yaw) in new[] { (new Vector3(-3f, -0.5f, -20f), 0f), (new Vector3(22f, -0.5f, 3f), 90f) })
                    {
                        mb.Matrix = Matrix4x4.TRS(c, Quaternion.Euler(0f, yaw, 0f), Vector3.one);
                        mb.Box(3, new Vector3(0f, 1.6f, 0f), new Vector3(7f, 3.2f, 6f));
                        mb.GableRoof(4, 3, new Vector3(0f, 3.2f, 0f), 7f, 6f, 2.4f, 0.5f);
                    }
                    mb.Matrix = Matrix4x4.identity;
                }, true);
        }

        // ---------- Автономный режим ----------

        static GameObject BuildStandaloneRig(Transform parent, out VillagerController villager)
        {
            var rig = new GameObject("Автономный режим (камера, солнце, житель)");
            rig.transform.SetParent(parent, false);

            var sun = new GameObject("Солнце").AddComponent<Light>();
            sun.transform.SetParent(rig.transform, false);
            sun.type = LightType.Directional;
            sun.color = new Color(1f, 0.95f, 0.86f);
            sun.intensity = 1.5f;
            sun.shadows = LightShadows.Soft;
            sun.transform.rotation = Quaternion.Euler(35f, 20f, 0f);     // с юга — в южные окна
            RenderSettings.sun = sun;
            RenderSettings.skybox = M.Skybox();
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientIntensity = 0.45f;
            RenderSettings.reflectionIntensity = 0.5f;
            RenderSettings.fog = false;

            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            camGo.transform.SetParent(rig.transform, false);
            camGo.transform.SetLocalPositionAndRotation(new Vector3(3f, 1.9f, -0.2f), Quaternion.Euler(12f, -90f, 0f));
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 300f;
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<UniversalAdditionalCameraData>().renderPostProcessing = true;
            var sims = camGo.AddComponent<SimsCamera>();
            sims.followDistance = 2.4f;

            villager = null;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(VillagerPrefabPath);
            if (prefab == null)
            {
                Debug.LogWarning("[Interior] Нет префаба жителя (" + VillagerPrefabPath + ") — сначала соберите деревню (меню «Деревня/3»).");
                return rig;
            }
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, rig.transform);
            go.name = "Житель (горница)";
            go.transform.SetLocalPositionAndRotation(new Vector3(1.6f, 0.02f, -0.2f), Quaternion.Euler(0f, -90f, 0f));
            villager = go.GetComponent<VillagerController>();
            return rig;
        }
    }
}
