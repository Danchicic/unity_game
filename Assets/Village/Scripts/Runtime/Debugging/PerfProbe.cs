using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;
using Village.CameraRig;
using Village.Core;

namespace Village.Debugging
{
    /// <summary>
    /// Замер производительности по маршруту (Shift+F10): камера по очереди встаёт над самыми нагруженными
    /// местами деревни, 2 с прогрева, затем 6 с записи каждого кадра. По точке считаются:
    /// FPS средний = N / ΣΔt, минимальный = 1 / max Δt, «1 % худших» = 1 / Δt₉₉ (99-й перцентиль времени кадра),
    /// время скриптов (Update + LateUpdate + FixedUpdate, мс), draw calls, SetPass, треугольники — и сверка с
    /// бюджетом PRD (≥ 30 FPS, скрипты ≤ 8 мс, ≤ 1 200 draw calls, ≤ 150 SetPass, ≤ 900 тыс. треугольников).
    /// Итог — в консоль и в файл PerfReports/perf_*.txt (в редакторе — рядом с Assets, в сборке — в persistentDataPath).
    /// Счётчики рендера и скриптов есть только в редакторе и development-сборке; в обычной сборке — только FPS.
    /// В сборке замер можно запустить без участия человека аргументом <c>-perfprobe</c> (см. <see cref="CommandLine"/>).
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class PerfProbe : MonoBehaviour
    {
        [System.Serializable]
        public struct Stop
        {
            public string name;
            public Vector3 focus;
            public float distance;
        }

        [Tooltip("Точки маршрута (мир). Заполняет AmbienceBuilder; пусто — маршрут по умолчанию.")]
        public Stop[] route = new Stop[0];
        public float warmupSeconds = 2f;
        public float measureSeconds = 6f;

        /// <summary>Строка состояния для оверлея F10 (пусто — замер не идёт).</summary>
        public static string Status { get; private set; } = "";
        public static string LastReportPath { get; private set; } = "";

        Coroutine running;
        ProfilerRecorder update, lateUpdate, fixedUpdate, drawCalls, setPass, triangles, gcAlloc;

        struct Result
        {
            public string name;
            public int frames;
            public float avgFps, minFps, lowFps, scriptsAvg, scriptsMax, drawAvg, drawMax, setPassMax, trisMax, gcKbAvg;
        }

        void OnEnable()
        {
            update = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "BehaviourUpdate");
            lateUpdate = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "LateBehaviourUpdate");
            fixedUpdate = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "FixedBehaviourUpdate");
            drawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            setPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            triangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            gcAlloc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
        }

        void OnDisable()
        {
            update.Dispose(); lateUpdate.Dispose(); fixedUpdate.Dispose();
            drawCalls.Dispose(); setPass.Dispose(); triangles.Dispose(); gcAlloc.Dispose();
            Status = "";
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb == null || !kb.f10Key.wasPressedThisFrame || !kb.shiftKey.isPressed) return;
            if (running != null)
            {
                StopCoroutine(running);
                running = null;
                Status = "";
                PhotoMode.Toast("Замер прерван");
            }
            else running = StartCoroutine(Run());
        }

        // ---------- Запуск из командной строки (сборка) ----------

        /// <summary>
        /// <c>-perfprobe</c> в аргументах сборки: пресет «Среднее», сразу деревня, 10 с на прогрузку, маршрут,
        /// отчёт в persistentDataPath/PerfReports и выход. В редакторе аргумент не действует.
        /// </summary>
        static bool commandLineRun;
        const float CommandLineDelay = 10f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void CommandLine()
        {
            if (Application.isEditor || commandLineRun) return;
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-perfprobe") < 0) return;
            commandLineRun = true;
            QualityPresets.Apply(QualityPresets.Medium);
            Debug.Log("[Village] PerfProbe: запуск из командной строки, пресет " + QualityPresets.Current);
            // Start зонда в деревне подхватит флаг (AfterSceneLoad вызывается раньше первого Start).
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != SceneNav.Village) SceneNav.Load(SceneNav.Village);
        }

        void Start()
        {
            if (commandLineRun && running == null) StartCoroutine(RunAndQuit());
        }

        IEnumerator RunAndQuit()
        {
            float until = Time.unscaledTime + CommandLineDelay;
            while (Time.unscaledTime < until) yield return null;
            running = StartCoroutine(Run());
            while (running != null) yield return null;
            Debug.Log("[Village] PerfProbe: отчёт " + LastReportPath);
            Application.Quit();
        }

        /// <summary>Запустить замер из кода (интегратор, экран «Практики»).</summary>
        public void Begin()
        {
            if (running == null) running = StartCoroutine(Run());
        }

        IEnumerator Run()
        {
            var stops = route != null && route.Length > 0 ? route : DefaultRoute();
            var results = new List<Result>();
            var cam = SimsCamera.Main;
            for (int i = 0; i < stops.Length; i++)
            {
                var stop = stops[i];
                if (cam != null)
                {
                    if (cam.FollowTarget != null) cam.EndFollow();
                    cam.LookAt(stop.focus, stop.distance > 0f ? stop.distance : 60f);
                }
                float until = Time.unscaledTime + warmupSeconds;
                while (Time.unscaledTime < until)
                {
                    Status = $"Замер {i + 1}/{stops.Length}: {stop.name} — прогрев";
                    yield return null;
                }
                var dts = new List<float>(512);
                var r = new Result { name = stop.name };
                double scripts = 0, draws = 0, gc = 0;
                until = Time.unscaledTime + measureSeconds;
                while (Time.unscaledTime < until)
                {
                    Status = $"Замер {i + 1}/{stops.Length}: {stop.name} — запись {until - Time.unscaledTime:0} с";
                    yield return null;
                    float dt = Time.unscaledDeltaTime;
                    dts.Add(dt);
                    float s = (update.LastValue + lateUpdate.LastValue + fixedUpdate.LastValue) * 1e-6f;   // нс → мс
                    scripts += s;
                    r.scriptsMax = Mathf.Max(r.scriptsMax, s);
                    draws += drawCalls.LastValue;
                    r.drawMax = Mathf.Max(r.drawMax, drawCalls.LastValue);
                    r.setPassMax = Mathf.Max(r.setPassMax, setPass.LastValue);
                    r.trisMax = Mathf.Max(r.trisMax, triangles.LastValue);
                    gc += gcAlloc.LastValue / 1024.0;
                }
                r.frames = dts.Count;
                float sum = 0f, max = 1e-5f;
                foreach (var dt in dts) { sum += dt; max = Mathf.Max(max, dt); }
                dts.Sort();
                float p99 = dts.Count > 0 ? dts[Mathf.Min(dts.Count - 1, (int)(dts.Count * 0.99f))] : max;
                r.avgFps = dts.Count / Mathf.Max(sum, 1e-5f);
                r.minFps = 1f / max;
                r.lowFps = 1f / Mathf.Max(p99, 1e-5f);
                r.scriptsAvg = (float)(scripts / Mathf.Max(1, dts.Count));
                r.drawAvg = (float)(draws / Mathf.Max(1, dts.Count));
                r.gcKbAvg = (float)(gc / Mathf.Max(1, dts.Count));
                results.Add(r);
            }
            Report(results);
            Status = "";
            running = null;
        }

        void Report(List<Result> results)
        {
            bool counters = drawCalls.Valid && update.Valid;
            var pipeline = UniversalRenderPipeline.asset;
            var sb = new StringBuilder();
            sb.AppendLine($"Замер производительности «Деревни» — {System.DateTime.Now:yyyy-MM-dd HH:mm}");
            sb.AppendLine($"GPU: {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsMemorySize} МБ), CPU: {SystemInfo.processorType}, ОЗУ {SystemInfo.systemMemorySize} МБ");
            sb.AppendLine($"Пресет: {QualityPresets.Current}, рендер ×{(pipeline != null ? pipeline.renderScale : 1f):0.##}, {Screen.width}×{Screen.height}, " +
                          $"{(Application.isEditor ? "редактор" : Debug.isDebugBuild ? "development-сборка" : "сборка")}");
            sb.AppendLine("Бюджет: FPS ≥ 30, скрипты ≤ 8 мс, draw calls ≤ 1200, SetPass ≤ 150, треугольники ≤ 900 тыс.");
            sb.AppendLine();
            sb.AppendLine("Точка                     | кадров | FPS ср | FPS мин | 1% худш | скрипты ср/макс, мс | draw ср/макс | SetPass | треуг., тыс | GC, КБ/кадр | итог");
            float worstMin = float.MaxValue, worstScripts = 0f;
            string worstName = "";
            foreach (var r in results)
            {
                bool ok = r.lowFps >= 30f && (!counters || (r.scriptsAvg <= 8f && r.drawMax <= 1200f && r.setPassMax <= 150f && r.trisMax <= 900000f));
                string row = $"{r.name,-25} | {r.frames,6} | {r.avgFps,6:0.0} | {r.minFps,7:0.0} | {r.lowFps,7:0.0} | ";
                row += counters
                    ? $"{r.scriptsAvg,8:0.00} / {r.scriptsMax,-8:0.00} | {r.drawAvg,5:0} / {r.drawMax,-5:0} | {r.setPassMax,7:0} | {r.trisMax / 1000f,11:0} | {r.gcKbAvg,11:0.0} | "
                    : "н/д (счётчики только в редакторе и dev-сборке) | ";
                sb.AppendLine(row + (ok ? "OK" : "ПРЕВЫШЕН"));
                if (r.minFps < worstMin) { worstMin = r.minFps; worstName = r.name; }
                worstScripts = Mathf.Max(worstScripts, r.scriptsAvg);
            }
            sb.AppendLine();
            sb.AppendLine($"Итог: худший минимум FPS {worstMin:0.0} ({worstName}), скрипты в среднем до {worstScripts:0.00} мс.");
            string text = sb.ToString();
            Debug.Log("[Village] " + text);

            try
            {
                string root = Application.isEditor ? Path.GetFullPath(Path.Combine(Application.dataPath, "..")) : Application.persistentDataPath;
                string folder = Path.Combine(root, "PerfReports");
                Directory.CreateDirectory(folder);
                LastReportPath = Path.Combine(folder, $"perf_{Screenshots.Stamp}.txt");
                File.WriteAllText(LastReportPath, text);
                PhotoMode.Toast($"Замер готов: {LastReportPath}", 8f);
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
            }
        }

        /// <summary>Маршрут по умолчанию (мир = карта + 768): центр, ферма, ток и элеватор, стройка, дворы, общий план.</summary>
        static Stop[] DefaultRoute()
        {
            static Stop S(string name, float x, float z, float d) => new() { name = name, focus = new Vector3(x + 768f, 20f, z + 768f), distance = d };
            return new[]
            {
                S("Центр", 110f, 0f, 45f),
                S("Ферма и стадо", -200f, 170f, 60f),
                S("Ток и элеватор", 230f, 220f, 70f),
                S("Стройка", -280f, -57f, 45f),
                S("Улица с дворами", -100f, -110f, 40f),
                S("Общий план", 50f, 0f, 150f),
            };
        }
    }
}
