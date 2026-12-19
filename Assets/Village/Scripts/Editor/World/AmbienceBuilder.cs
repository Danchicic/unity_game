using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Rendering;
using Village.Ambience;
using Village.Debugging;
using Village.Life;
using L = Village.EditorTools.World.VillageLayout;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Этап «Полировка» в сборке 01_Village: погода (дождь вокруг камеры, молния, лужи, мокрые материалы),
    /// звуки окружения (птицы, сверчки, ветер, дождь, река вдоль русла, голоса животных у их загонов и на коровах,
    /// лай собак), замер производительности по маршруту (PerfProbe) и микшер Resources/VillageMixer.
    /// Чужих скриптов не меняет — только добавляет объекты и компоненты-источники звука.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static partial class AmbienceBuilder
    {
        public static void Build(LifeContext ctx)
        {
            AudioMixerFactory.Ensure();
            var root = ctx.Group("Погода и звук");
            BuildWeather(ctx, root);
            BuildAudio(ctx, root);
            BuildAnimalVoices(ctx, root);
            BuildPerfProbe(ctx);
        }

        // ---------- Погода ----------

        static void BuildWeather(LifeContext ctx, Transform root)
        {
            var go = new GameObject("Погода");
            go.transform.SetParent(root, false);
            var weather = go.AddComponent<Weather>();

            weather.rain = RainSystem(go.transform);

            var flash = new GameObject("Молния").AddComponent<Light>();
            flash.transform.SetParent(go.transform, false);
            flash.type = LightType.Directional;
            flash.color = new Color(0.8f, 0.86f, 1f);
            flash.intensity = 0f;
            flash.shadows = LightShadows.None;
            flash.enabled = false;
            weather.lightning = flash;

            weather.thunderSource = go.AddComponent<AudioSource>();
            weather.thunderSource.playOnAwake = false;
            weather.thunderSource.spatialBlend = 0f;
            weather.thunderSource.outputAudioMixerGroup = AudioMixerFactory.Group("Ambience");

            weather.wetMaterials = WetMaterials();
            weather.wetTerrainLayers = ctx.terrain != null ? ctx.terrain.terrainData.terrainLayers : new TerrainLayer[0];
            weather.puddles = Puddles(ctx, go.transform);
        }

        /// <summary>Общие материалы, которые блестят и темнеют под дождём: стены, крыши, доски, бетон, металл, краска.</summary>
        static Material[] WetMaterials()
        {
            var list = new List<Material>();
            for (int i = 0; i < 5; i++) list.Add(M.WallPlanks(i));
            for (int i = 0; i < 4; i++) list.Add(M.Roof(i));
            list.AddRange(new[]
            {
                M.DarkPlanks, M.FenceWood, M.Brick, M.PlasterWhite, M.PlasterYellow, M.Concrete, M.Metal, M.Door,
                M.PaintedBlue, M.PaintedRed, M.PaintedWhite, M.Trim, M.TrimBlue,
            });
            list.RemoveAll(m => m == null);
            return list.ToArray();
        }

        /// <summary>
        /// Дождь: одна система частиц-«штрихов» (Stretched Billboard) в боксе 60×60 м над камерой; капли летят
        /// вниз 13 м/с (Weather добавляет снос ветром), живут 1,4 с — ~18 м падения.
        /// </summary>
        static ParticleSystem RainSystem(Transform parent)
        {
            var go = new GameObject("Дождь (вокруг камеры)");
            go.transform.SetParent(parent, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = true;
            main.duration = 1f;
            main.startLifetime = 1.4f;
            main.startSpeed = 0f;
            main.startSize = 0.022f;
            main.startColor = new Color(0.78f, 0.82f, 0.88f, 0.45f);
            main.maxParticles = 9000;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            var emission = ps.emission;
            emission.rateOverTime = 0f;
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(60f, 1f, 60f);
            var velocity = ps.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.x = 0f;
            velocity.y = -13f;
            velocity.z = 0f;
            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Stretch;
            renderer.velocityScale = 0.05f;
            renderer.lengthScale = 1f;
            renderer.sharedMaterial = RainMaterial();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return ps;
        }

        static Material RainMaterial()
        {
            string path = $"{M.MaterialsFolder}/Rain_Streak.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(Shader.Find("Universal Render Pipeline/Particles/Unlit"));
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.SetTexture("_BaseMap", StreakTexture());
            mat.SetColor("_BaseColor", Color.white);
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

        /// <summary>Штрих капли: по ширине альфа = (1 − |u|)², по длине — плавно к концам.</summary>
        static Texture2D StreakTexture()
        {
            string path = $"{M.TexturesFolder}/Rain_Streak.asset";
            var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (existing != null) return existing;
            const int w = 8, h = 64;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true) { name = "Rain_Streak", wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color[w * h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = Mathf.Abs((x + 0.5f) / w * 2f - 1f), v = (y + 0.5f) / h;
                float a = (1f - u) * (1f - u) * Mathf.Sin(Mathf.PI * v);
                pixels[y * w + x] = new Color(1f, 1f, 1f, a);
            }
            tex.SetPixels(pixels);
            tex.Apply(true);
            AssetDatabase.CreateAsset(tex, path);
            return tex;
        }

        /// <summary>
        /// Лужи: до 60 тёмных зеркальных пятен на дорогах (каждые ~30 м, со сдвигом от оси на ±0,3 ширины),
        /// не на мосту. Включает и масштабирует их Weather по уровню воды.
        /// </summary>
        static Transform[] Puddles(LifeContext ctx, Transform parent)
        {
            var group = new GameObject("Лужи").transform;
            group.SetParent(parent, false);
            var mesh = PuddleMesh();
            var material = M.Plain("Puddle_Water", new Color(0.14f, 0.15f, 0.15f), 0.96f);
            var rnd = new System.Random(77);
            var list = new List<Transform>();
            foreach (var road in L.Roads)
                for (int s = 0; s + 1 < road.points.Length && list.Count < 60; s++)
                {
                    Vector2 a = road.points[s], b = road.points[s + 1];
                    float length = Vector2.Distance(a, b);
                    Vector2 dir = (b - a) / Mathf.Max(length, 1e-3f), side = new(-dir.y, dir.x);
                    for (float t = 12f; t < length - 6f && list.Count < 60; t += 30f)
                    {
                        if (rnd.NextDouble() < 0.45) continue;
                        Vector2 p = a + dir * (t + (float)rnd.NextDouble() * 8f) + side * road.width * 0.3f * (float)(rnd.NextDouble() * 2 - 1);
                        if (L.RiverDistance(p.x, p.y) < 12f) continue;
                        var puddle = new GameObject($"Лужа {list.Count + 1}").transform;
                        puddle.SetParent(group, false);
                        puddle.position = ctx.World(p, 0.035f);
                        var shape = new GameObject("Вода");
                        shape.transform.SetParent(puddle, false);
                        float r = 0.8f + (float)rnd.NextDouble() * 1.4f;
                        shape.transform.localScale = new Vector3(r, 1f, r * (0.55f + (float)rnd.NextDouble() * 0.35f));
                        shape.transform.localRotation = Quaternion.Euler(0f, (float)rnd.NextDouble() * 360f, 0f);
                        shape.AddComponent<MeshFilter>().sharedMesh = mesh;
                        var mr = shape.AddComponent<MeshRenderer>();
                        mr.sharedMaterial = material;
                        mr.shadowCastingMode = ShadowCastingMode.Off;
                        puddle.gameObject.SetActive(false);
                        list.Add(puddle);
                    }
                }
            return list.ToArray();
        }

        /// <summary>Неровный диск радиуса ~1 м: r(φ) = 1 + 0,18 sin 3φ + 0,1 sin(5φ + 1), веер треугольников.</summary>
        static Mesh PuddleMesh()
        {
            const int n = 20;
            var vertices = new Vector3[n + 1];
            var uv = new Vector2[n + 1];
            var tris = new int[n * 3];
            vertices[0] = Vector3.zero;
            uv[0] = new Vector2(0.5f, 0.5f);
            for (int i = 0; i < n; i++)
            {
                float phi = i * Mathf.PI * 2f / n;
                float r = 1f + 0.18f * Mathf.Sin(3f * phi) + 0.1f * Mathf.Sin(5f * phi + 1f);
                vertices[i + 1] = new Vector3(Mathf.Cos(phi) * r, 0f, Mathf.Sin(phi) * r);
                uv[i + 1] = new Vector2(0.5f + vertices[i + 1].x * 0.5f, 0.5f + vertices[i + 1].z * 0.5f);
                tris[i * 3] = 0;
                tris[i * 3 + 1] = (i + 1) % n + 1;
                tris[i * 3 + 2] = i + 1;
            }
            var mesh = new Mesh { name = "Puddle", vertices = vertices, uv = uv, triangles = tris };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return M.SaveMesh(mesh, "Puddle");
        }

        // ---------- Звук ----------

        static void BuildAudio(LifeContext ctx, Transform root)
        {
            var go = new GameObject("Звуки окружения");
            go.transform.SetParent(root, false);
            var audio = go.AddComponent<AmbienceAudio>();
            // Река: точки по оси русла каждые 110 м в пределах карты, на уровне воды.
            var points = new List<Vector3>();
            for (float x = -700f; x <= 700f; x += 110f)
                points.Add(L.ToWorld(new Vector2(x, L.RiverZ(x)), L.WaterLevel + 0.5f));
            audio.riverPoints = points.ToArray();
        }

        static void BuildAnimalVoices(LifeContext ctx, Transform root)
        {
            var voices = new GameObject("Голоса животных").transform;
            voices.SetParent(root, false);

            // Коровы: голоса на самих животных — звук идёт вместе со стадом на луг и обратно.
            var herd = ctx.life.GetComponentInChildren<CattleHerd>(true);
            if (herd != null)
            {
                for (int i = 0; i < herd.cows.Length; i += Mathf.Max(1, herd.cows.Length / 4))
                    Emitter(herd.cows[i].gameObject, SynthSound.Moo, 2, new Vector2(20f, 60f), 4f, 22f, 0.9f, 110f);
                if (herd.bull != null) Emitter(herd.bull.gameObject, SynthSound.Moo, 2, new Vector2(40f, 90f), 5f, 21f, 1f, 130f, pitchedLow: true);
            }

            // Куры по дворам и у птичника, отара и свиньи — у своих загонов.
            var chickens = ctx.life.GetComponentInChildren<ChickenYards>(true);
            if (chickens != null)
                foreach (var g in chickens.groups)
                {
                    bool poultry = g.yard < 0;
                    var point = Ground(ctx, g.zone.center);
                    Emitter(Holder(voices, g.name, point), SynthSound.Cluck, 2, poultry ? new Vector2(4f, 10f) : new Vector2(25f, 70f), 5f, 21f, 0.6f, poultry ? 70f : 45f);
                }
            var flocks = ctx.life.GetComponentInChildren<FarmFlocks>(true);
            if (flocks != null)
                foreach (var g in flocks.groups)
                {
                    SynthSound? sound = g.name.Contains("Отара") ? SynthSound.Bleat : g.name.Contains("Свин") ? SynthSound.Grunt : null;
                    if (sound == null) continue;
                    Emitter(Holder(voices, g.name, Ground(ctx, g.zone.center)), sound.Value, sound == SynthSound.Bleat ? 2 : 1,
                        new Vector2(10f, 30f), 5f, 22f, 0.7f, 60f);
                }

            // Собаки на цепи: лай слышен издалека, изредка и ночью тоже.
            foreach (var dog in ctx.life.GetComponentsInChildren<YardDog>(true))
                Emitter(dog.gameObject, SynthSound.Bark, 2, new Vector2(45f, 160f), 0f, 24f, 0.75f, 170f);
        }

        static Vector3 Ground(LifeContext ctx, Vector2 world)
        {
            var p = new Vector3(world.x, 0f, world.y);
            p.y = ctx.terrain != null ? ctx.terrain.SampleHeight(p) + ctx.terrain.transform.position.y + 1f : L.BaseHeight + 1f;
            return p;
        }

        static GameObject Holder(Transform parent, string name, Vector3 position)
        {
            var go = new GameObject("Голос: " + name);
            go.transform.SetParent(parent, false);
            go.transform.position = position;
            return go;
        }

        static void Emitter(GameObject host, SynthSound sound, int variants, Vector2 interval, float from, float to, float volume, float maxDistance, bool pitchedLow = false)
        {
            if (host.GetComponent<AmbientEmitter>() != null) return;
            var source = host.GetComponent<AudioSource>();
            // У животного уже может быть свой источник (шаги и т. п.) — тогда голосу отдельный дочерний объект.
            if (source != null)
            {
                var child = new GameObject("Голос");
                child.transform.SetParent(host.transform, false);
                host = child;
            }
            source = host.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            source.outputAudioMixerGroup = AudioMixerFactory.Group("Ambience");
            var e = host.AddComponent<AmbientEmitter>();
            if (pitchedLow) e.pitch = 0.8f;
            e.sound = sound;
            e.variants = variants;
            e.interval = interval;
            e.fromHour = from;
            e.toHour = to;
            e.volume = volume;
            e.maxDistance = maxDistance;
        }

        // ---------- Замер ----------

        static void BuildPerfProbe(LifeContext ctx)
        {
            if (ctx.controls == null) return;
            var probe = ctx.controls.GetComponent<PerfProbe>();
            if (probe == null) probe = ctx.controls.AddComponent<PerfProbe>();
            PerfProbe.Stop S(string name, Vector2 local, float distance) => new() { name = name, focus = ctx.World(local), distance = distance };
            probe.route = new[]
            {
                S("Центр", L.Center.center, 45f),
                S("Ферма и стадо", L.DairyPad.center, 60f),
                S("Скотный двор", L.LivestockPad.center, 50f),
                S("Ток и элеватор", L.GrainPad.center, 70f),
                S("Стройка", L.Construction.center, 45f),
                S("Улица с дворами", new Vector2(-100f, -110f), 40f),
                S("Мост и луг", new Vector2(0f, -230f), 60f),
                S("Общий план", new Vector2(50f, 0f), 150f),
            };
        }
    }

    /// <summary>
    /// Микшер Resources/VillageMixer.mixer: Master → Music, Ambience, Effects, UI, у каждой группы открыт
    /// параметр громкости «{имя}Volume» (дБ). В Unity нет публичного API создания микшера, поэтому используем
    /// внутренний AudioMixerController редактора через reflection (как кнопка «Create → Audio Mixer»).
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class AudioMixerFactory
    {
        public const string Path = "Assets/Village/Resources/VillageMixer.mixer";
        static readonly string[] Children = { "Music", "Ambience", "Effects", "UI" };
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        [MenuItem("Деревня/Создать микшер звука (Resources/VillageMixer)", priority = 30)]
        public static void EnsureMenu()
        {
            var mixer = Ensure();
            Debug.Log(mixer != null ? $"[Village] Микшер: {Path}" : "[Village] Микшер создать не удалось — см. предупреждение выше.");
        }

        public static AudioMixer Ensure()
        {
            var existing = AssetDatabase.LoadAssetAtPath<AudioMixer>(Path);
            if (existing != null) return existing;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                AssetDatabase.Refresh();
                var editorAssembly = typeof(Editor).Assembly;
                var controllerType = editorAssembly.GetType("UnityEditor.Audio.AudioMixerController");
                var groupType = editorAssembly.GetType("UnityEditor.Audio.AudioMixerGroupController");
                var pathType = editorAssembly.GetType("UnityEditor.Audio.AudioGroupParameterPath");
                var controller = controllerType.GetMethod("CreateMixerControllerAtPath", Flags).Invoke(null, new object[] { Path });
                var master = controllerType.GetProperty("masterGroup", Flags).GetValue(controller);
                Expose(controller, controllerType, groupType, pathType, master, "Master");
                foreach (var name in Children)
                {
                    var group = controllerType.GetMethod("CreateNewGroup", Flags).Invoke(controller, new object[] { name, false });
                    controllerType.GetMethod("AddChildToParent", Flags).Invoke(controller, new[] { group, master });
                    // В новом микшере видов (views) ещё нет — группа видна и без добавления в вид, ошибку пропускаем.
                    try { controllerType.GetMethod("AddGroupToCurrentView", Flags).Invoke(controller, new[] { group }); }
                    catch (TargetInvocationException) { }
                    Expose(controller, controllerType, groupType, pathType, group, name);
                }
                EditorUtility.SetDirty((Object)controller);
                AssetDatabase.SaveAssets();
                return AssetDatabase.LoadAssetAtPath<AudioMixer>(Path);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[Village] Не удалось создать микшер через AudioMixerController ({e.GetBaseException().Message}). " +
                                 "Создайте вручную: Assets → Create → Audio Mixer в Assets/Village/Resources, группы Music/Ambience/Effects/UI, " +
                                 "Expose громкости как MasterVolume, MusicVolume, AmbienceVolume, EffectsVolume, UIVolume.");
                return null;
            }
        }

        /// <summary>Открыть громкость группы как параметр «{name}Volume».</summary>
        static void Expose(object controller, System.Type controllerType, System.Type groupType, System.Type pathType, object group, string name)
        {
            var guid = groupType.GetMethod("GetGUIDForVolume", Flags).Invoke(group, null);
            var path = System.Activator.CreateInstance(pathType, Flags, null, new[] { group, guid }, null);
            controllerType.GetMethod("AddExposedParameter", Flags).Invoke(controller, new[] { path });
            var prop = controllerType.GetProperty("exposedParameters", Flags);
            var parameters = (System.Array)prop.GetValue(controller);
            for (int i = 0; i < parameters.Length; i++)
            {
                var p = parameters.GetValue(i);
                var guidField = p.GetType().GetField("guid", Flags);
                if (!Equals(guidField.GetValue(p), guid)) continue;
                p.GetType().GetField("name", Flags).SetValue(p, name + "Volume");
                parameters.SetValue(p, i);
            }
            prop.SetValue(controller, parameters);
        }

        /// <summary>Группа микшера по имени (для источников, которые настраивает сборщик).</summary>
        public static AudioMixerGroup Group(string name)
        {
            var mixer = AssetDatabase.LoadAssetAtPath<AudioMixer>(Path);
            if (mixer == null) return null;
            var found = mixer.FindMatchingGroups(name);
            return found != null && found.Length > 0 ? found[0] : null;
        }
    }
}
