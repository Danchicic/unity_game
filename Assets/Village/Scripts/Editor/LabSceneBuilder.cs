using System.IO;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Village.Lab;
using Village.Transforms;

namespace Village.EditorTools
{
    /// <summary>
    /// Собирает сцену 00_Lab (практики 2–3) с нуля: площадка, четыре растянутых примитива, три источника света
    /// с видимыми светильниками, четыре камеры, два шара игроков. Повторный запуск пересобирает сцену.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class LabSceneBuilder
    {
        public const string ScenePath = "Assets/Village/Scenes/00_Lab.unity";
        const string MaterialFolder = "Assets/Village/Materials/Lab";
        static readonly Vector3 Center = new(0f, 0.8f, 0f);

        [MenuItem("Деревня/2. Собрать сцену 00_Lab", priority = 2)]
        public static void Build()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var checker = CreateCheckerTexture();
            var sky = SaveMaterial(new Material(Shader.Find("Skybox/Procedural")), "Lab_Sky");
            sky.SetFloat("_SunSize", 0.06f);
            sky.SetFloat("_AtmosphereThickness", 1.1f);

            // Площадка с тенями.
            var ground = Primitive(PrimitiveType.Plane, "Площадка", Vector3.zero, new Vector3(4f, 1f, 4f),
                Lit("Lab_Ground", new Color(0.36f, 0.42f, 0.24f)));
            ground.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;

            // Практика 2: примитивы с изменённым масштабом. Практика 3: скрипты на них.
            var hay = Primitive(PrimitiveType.Cube, "Тюк сена (параллелепипед)", new Vector3(-2.2f, 0.5f, 0.3f), new Vector3(3f, 1f, 1.5f),
                Lit("Lab_Hay", new Color(0.86f, 0.72f, 0.36f)));
            Selectable(hay, "Тюк сена");
            var hayMove = hay.AddComponent<Move>();
            hayMove.SetKeys(Key.None, Key.None, Key.None, Key.None, Key.PageUp, Key.PageDown);
            hayMove.minY = 0.5f;

            var cabbage = Primitive(PrimitiveType.Sphere, "Кочан (эллипсоид)", new Vector3(1.4f, 0.5f, -1.6f), new Vector3(1.4f, 1f, 1f),
                Lit("Lab_Cabbage", new Color(0.55f, 0.78f, 0.4f)));
            Selectable(cabbage, "Кочан");

            var barrel = Primitive(PrimitiveType.Cylinder, "Бочка (растянутый цилиндр)", new Vector3(2.4f, 1.6f, 1.6f), new Vector3(0.8f, 1.6f, 0.8f),
                Lit("Lab_Barrel", new Color(0.45f, 0.28f, 0.16f)));
            Selectable(barrel, "Бочка");
            barrel.AddComponent<Scale>().onlyWhenSelected = true;

            var post = Primitive(PrimitiveType.Capsule, "Столб забора (растянутая капсула)", new Vector3(-0.2f, 2f, 2.6f), new Vector3(0.5f, 2f, 0.5f),
                Lit("Lab_Post", new Color(0.55f, 0.5f, 0.45f)));
            Selectable(post, "Столб забора");

            // Шар с тремя скриптами (игрок 1) и второй шар на стрелках (игрок 2).
            var ball1 = Primitive(PrimitiveType.Sphere, "Шар игрока 1 (Move+Scale+Rotate)", new Vector3(-1.2f, 0.5f, -3.2f), Vector3.one,
                Lit("Lab_Player1", new Color(0.9f, 0.3f, 0.25f), checker));
            Selectable(ball1, "Шар игрока 1");
            var ball1Move = ball1.AddComponent<Move>();
            ball1Move.SetKeys(Key.W, Key.S, Key.A, Key.D);
            ball1Move.minY = 0.5f;
            ball1.AddComponent<Scale>().onlyWhenSelected = true;
            ball1.AddComponent<Rotate>();

            var ball2 = Primitive(PrimitiveType.Sphere, "Шар игрока 2 (стрелки)", new Vector3(-3.6f, 0.5f, -3.2f), Vector3.one,
                Lit("Lab_Player2", new Color(0.25f, 0.45f, 0.95f), checker));
            Selectable(ball2, "Шар игрока 2");
            var ball2Move = ball2.AddComponent<Move>();
            ball2Move.SetKeys(Key.UpArrow, Key.DownArrow, Key.LeftArrow, Key.RightArrow);
            ball2Move.minY = 0.5f;

            // Три типа света.
            var sun = new GameObject("Солнце (Directional)").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = new Color(1f, 0.93f, 0.8f);
            sun.intensity = 1.3f;
            sun.shadows = LightShadows.Soft;
            sun.transform.rotation = Quaternion.Euler(32f, 35f, 0f);
            RenderSettings.sun = sun;
            RenderSettings.skybox = sky;
            RenderSettings.ambientMode = AmbientMode.Skybox;

            var spotPos = new Vector3(-5f, 4.5f, 1.5f);
            var spotTarget = new Vector3(-2f, 0f, 0.3f);
            var spot = new GameObject("Прожектор (Spot)").AddComponent<Light>();
            spot.type = LightType.Spot;
            spot.color = new Color(0.72f, 0.84f, 1f);
            spot.intensity = 60f;
            spot.spotAngle = 40f;
            spot.range = 15f;
            spot.shadows = LightShadows.Soft;
            spot.transform.SetPositionAndRotation(spotPos, Quaternion.LookRotation(spotTarget - spotPos));
            BuildFloodlight(spot.transform);

            var lampPos = new Vector3(4.6f, 2.2f, -1.2f);
            var lamp = new GameObject("Фонарь (Point)").AddComponent<Light>();
            lamp.type = LightType.Point;
            lamp.color = new Color(1f, 0.6f, 0.25f);
            lamp.intensity = 6f;
            lamp.range = 6f;
            lamp.shadows = LightShadows.Soft;
            lamp.transform.position = lampPos;
            BuildLantern(lamp.transform);

            // Камеры: общий вид и по одной на каждый источник света.
            var overview = MakeCamera("Камера_Обзор", new Vector3(0f, 7.5f, -11.5f), Center, 55f, depth: 0);
            overview.gameObject.AddComponent<AudioListener>();

            Vector3 toSun = -sun.transform.forward;
            var sunCamPos = new Vector3(3.5f, 1.4f, 9f);
            var sunCam = MakeCamera("Камера_Солнце", sunCamPos, sunCamPos + ((Center - sunCamPos).normalized + toSun).normalized, 75f, depth: 1);
            var spotCam = MakeCamera("Камера_Прожектор", new Vector3(-9f, 3f, -4.5f), Vector3.Lerp(spotPos, spotTarget, 0.55f), 60f, depth: 2);
            var lampCam = MakeCamera("Камера_Фонарь", new Vector3(7.5f, 2.3f, -5.5f), new Vector3(3.2f, 1.2f, -0.2f), 60f, depth: 3);

            var lab = new GameObject("Lab");
            var rig = lab.AddComponent<LabCameraRig>();
            rig.overview = overview;
            rig.initialSelection = ball1.GetComponent<SelectableObject>();
            rig.lightCameras = new[]
            {
                new LabCameraRig.LightCamera { title = "Солнце (Display 1)", camera = sunCam },
                new LabCameraRig.LightCamera { title = "Прожектор (Display 2)", camera = spotCam },
                new LabCameraRig.LightCamera { title = "Фонарь (Display 3)", camera = lampCam },
            };
            var panel = lab.AddComponent<LabLightPanel>();
            panel.cameraRig = rig;
            panel.lights = new[]
            {
                new LabLightPanel.LightEntry { title = "Солнце", light = sun, maxIntensity = 4f },
                new LabLightPanel.LightEntry { title = "Прожектор", light = spot, maxIntensity = 100f },
                new LabLightPanel.LightEntry { title = "Фонарь", light = lamp, maxIntensity = 30f },
            };

            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath)!);
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), ScenePath);
            MenuSceneBuilder.SyncBuildScenes();
            AssetDatabase.SaveAssets();
            Debug.Log($"[Village] Сцена собрана: {ScenePath}");
        }

        static void BuildFloodlight(Transform light)
        {
            var dark = Lit("Lab_Metal", new Color(0.18f, 0.19f, 0.2f));
            var glass = Lit("Lab_SpotGlass", Color.white, emission: new Color(0.72f, 0.84f, 1f) * 4f);

            var pole = Primitive(PrimitiveType.Cylinder, "Столб прожектора", new Vector3(light.position.x - 0.35f, light.position.y * 0.5f, light.position.z),
                new Vector3(0.12f, light.position.y * 0.5f, 0.12f), dark);
            pole.transform.SetParent(light.parent, true);

            var housing = Primitive(PrimitiveType.Cylinder, "Корпус прожектора", light.position - light.forward * 0.15f, new Vector3(0.45f, 0.2f, 0.45f), dark);
            housing.transform.rotation = Quaternion.FromToRotation(Vector3.up, light.forward);
            housing.transform.SetParent(light, true);

            var lens = Primitive(PrimitiveType.Cylinder, "Стекло прожектора", light.position + light.forward * 0.06f, new Vector3(0.38f, 0.01f, 0.38f), glass);
            lens.transform.rotation = housing.transform.rotation;
            lens.transform.SetParent(light, true);
            NoShadowNoCollider(housing);
            NoShadowNoCollider(lens);
            Object.DestroyImmediate(pole.GetComponent<Collider>());
        }

        static void BuildLantern(Transform light)
        {
            var wood = Lit("Lab_Post", new Color(0.55f, 0.5f, 0.45f));
            var glow = Lit("Lab_LampGlow", Color.white, emission: new Color(1f, 0.6f, 0.25f) * 6f);
            var pole = Primitive(PrimitiveType.Cylinder, "Столб фонаря", new Vector3(light.position.x, (light.position.y - 0.2f) * 0.5f, light.position.z + 0.3f),
                new Vector3(0.12f, (light.position.y - 0.2f) * 0.5f, 0.12f), wood);
            var arm = Primitive(PrimitiveType.Cube, "Кронштейн фонаря", light.position + new Vector3(0f, 0.25f, 0.15f), new Vector3(0.06f, 0.06f, 0.36f), wood);
            var bulb = Primitive(PrimitiveType.Sphere, "Плафон фонаря", light.position, Vector3.one * 0.28f, glow);
            bulb.transform.SetParent(light, true);
            NoShadowNoCollider(bulb);
            Object.DestroyImmediate(pole.GetComponent<Collider>());
            Object.DestroyImmediate(arm.GetComponent<Collider>());
        }

        static void NoShadowNoCollider(GameObject go)
        {
            go.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
            Object.DestroyImmediate(go.GetComponent<Collider>());
        }

        static Camera MakeCamera(string name, Vector3 position, Vector3 lookAt, float fov, int depth)
        {
            var cam = new GameObject(name).AddComponent<Camera>();
            cam.transform.SetPositionAndRotation(position, Quaternion.LookRotation(lookAt - position));
            cam.fieldOfView = fov;
            cam.depth = depth;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 200f;
            cam.clearFlags = CameraClearFlags.Skybox;
            return cam;
        }

        static GameObject Primitive(PrimitiveType type, string name, Vector3 position, Vector3 scale, Material material)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.position = position;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = material;
            return go;
        }

        static void Selectable(GameObject go, string displayName) =>
            go.AddComponent<SelectableObject>().displayName = displayName;

        static Material Lit(string name, Color color, Texture2D baseMap = null, Color? emission = null)
        {
            string path = $"{MaterialFolder}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = SaveMaterial(new Material(Shader.Find("Universal Render Pipeline/Lit")), name);
            }
            mat.SetColor("_BaseColor", color);
            mat.SetTexture("_BaseMap", baseMap);
            mat.SetFloat("_Smoothness", 0.25f);
            if (emission.HasValue)
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", emission.Value);
                mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;
            }
            EditorUtility.SetDirty(mat);
            return mat;
        }

        static Material SaveMaterial(Material material, string name)
        {
            Directory.CreateDirectory(MaterialFolder);
            string path = $"{MaterialFolder}/{name}.mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null) return existing;
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        /// <summary>Клетчатая текстура, чтобы вращение шаров было видно глазом.</summary>
        static Texture2D CreateCheckerTexture()
        {
            string path = $"{MaterialFolder}/Lab_Checker.png";
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(MaterialFolder);
                const int size = 256, cells = 8;
                var tex = new Texture2D(size, size, TextureFormat.RGB24, false);
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    bool light = ((x * cells / size) + (y * cells / size)) % 2 == 0;
                    tex.SetPixel(x, y, light ? Color.white : new Color(0.35f, 0.35f, 0.35f));
                }
                File.WriteAllBytes(path, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(path);
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }
    }
}
