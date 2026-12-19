using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;
using Village.Core;
using Village.Life;

namespace Village.Debugging
{
    /// <summary>
    /// F10 — FPS, время кадра, минимум за 5 с и счётчики рендера для сверки с бюджетом PRD. «Batches Count» при
    /// SRP Batcher всегда 0, поэтому бюджет батчей сверяем по Draw Calls. Последняя строка — счётчики приёмки
    /// этапа «Жизнь» (агенты, застревания, скольжения) из <see cref="LifeStats"/>.
    /// Shift+F10 — замер по маршруту (<see cref="PerfProbe"/>), его ход показывается здесь же.
    /// </summary>
    public sealed class PerfOverlay : MonoBehaviour
    {
        public bool visible = true;

        ProfilerRecorder drawCalls, setPass, triangles;
        float accumulated, windowMin = float.MaxValue, minFps, fps, frameMs;
        int frames;
        float windowStart, sampleStart;
        // NonSerialized: иначе перезагрузка домена при входе в Play Mode восстановит стиль пустым (не null),
        // ленивая инициализация его не пересоздаст — текст без фона и цвета.
        [System.NonSerialized] GUIStyle box;

        void OnEnable()
        {
            drawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            setPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            triangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
        }

        void OnDisable()
        {
            drawCalls.Dispose();
            setPass.Dispose();
            triangles.Dispose();
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f10Key.wasPressedThisFrame && !kb.shiftKey.isPressed) visible = !visible;

            float dt = Time.unscaledDeltaTime;
            accumulated += dt;
            frames++;
            windowMin = Mathf.Min(windowMin, 1f / Mathf.Max(dt, 1e-5f));
            if (Time.unscaledTime - sampleStart >= 0.5f)
            {
                fps = frames / accumulated;
                frameMs = accumulated / frames * 1000f;
                frames = 0;
                accumulated = 0f;
                sampleStart = Time.unscaledTime;
            }
            if (Time.unscaledTime - windowStart >= 5f)
            {
                minFps = windowMin;
                windowMin = float.MaxValue;
                windowStart = Time.unscaledTime;
            }
        }

        public float Fps => fps;

        /// <summary>Текст оверлея: FPS, пресет, счётчики рендера (счётчики есть только в редакторе и dev-сборке).</summary>
        public string Describe()
        {
            var pipeline = UniversalRenderPipeline.asset;
            string scale = pipeline != null ? pipeline.renderScale.ToString("0.##") : "?";
            string text = $"{fps:0} FPS  {frameMs:0.0} мс  (мин. за 5 с: {minFps:0})\n" +
                          $"Пресет: {QualityPresets.Current}, рендер ×{scale}, {Screen.width}×{Screen.height}";
            if (drawCalls.Valid)
                text += $"\nDraw calls {drawCalls.LastValue} / SetPass {setPass.LastValue} / Треугольники {triangles.LastValue / 1000} тыс.";
            if (Villager.All.Count > 0) text += "\n" + LifeStats.Describe();
            if (PerfProbe.Status.Length > 0) text += "\n" + PerfProbe.Status;
            return text + "\n[F10] — скрыть, [Shift+F10] — замер по маршруту";
        }

        void OnGUI()
        {
            if ((!visible && PerfProbe.Status.Length == 0) || PhotoMode.UiHidden) return;
            box ??= UiStyle.Panel(14);
            string text = Describe();
            float height = box.CalcHeight(new GUIContent(text), 440f);
            var rect = new Rect(Screen.width - 450, 10, 440, height);
            GUI.Box(rect, text, box);
            if (Event.current.type == EventType.Repaint) UiInput.Block(rect);
        }
    }
}
