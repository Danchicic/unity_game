using System;
using UnityEngine;
using UnityEngine.InputSystem;
using Village.Core;

namespace Village.Lab
{
    /// <summary>
    /// Практика 2: настройка трёх типов света прямо в игре — цвет, интенсивность, угол (Spot), дальность (Spot/Point).
    /// Кнопка «Снять отчёт» сохраняет 4 PNG: общий вид и вид с каждой камеры. P прячет панель.
    /// </summary>
    public sealed class LabLightPanel : MonoBehaviour
    {
        [Serializable]
        public sealed class LightEntry
        {
            public string title;
            public Light light;
            public float maxIntensity = 10f;
        }

        public LightEntry[] lights = Array.Empty<LightEntry>();
        public LabCameraRig cameraRig;
        public bool visible = true;

        const float Width = 390f;
        Vector2 scroll;
        // NonSerialized: иначе перезагрузка домена при входе в Play Mode восстановит стиль пустым (не null),
        // ленивая инициализация его не пересоздаст — текст без фона и цвета.
        [System.NonSerialized] GUIStyle header, wrapped;
        bool reportRequested;

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.pKey.wasPressedThisFrame) visible = !visible;

            // Рендер камер запускаем из Update, а не из OnGUI.
            if (reportRequested)
            {
                reportRequested = false;
                TakeReport();
            }
        }

        void OnDisable() => LabCameraRig.BlockedScreenRect = Rect.zero;

        void OnGUI()
        {
            if (PhotoMode.UiHidden || !visible)
            {
                LabCameraRig.BlockedScreenRect = Rect.zero;
                return;
            }

            header ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, fontSize = 14 };
            wrapped ??= new GUIStyle(GUI.skin.label) { wordWrap = true };
            var area = new Rect(Screen.width - Width - 10, 10, Width, Screen.height - 20);
            LabCameraRig.BlockedScreenRect = area;

            GUILayout.BeginArea(area, GUI.skin.box);
            scroll = GUILayout.BeginScrollView(scroll);

            GUILayout.Label("Лаборатория: свет и камеры", header);
            foreach (var entry in lights)
                if (entry.light != null) DrawLight(entry);

            GUILayout.Space(8);
            GUILayout.Label("Камеры", header);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Сетка G")) cameraRig.SetMode(LabCameraRig.ViewMode.Grid);
            if (GUILayout.Button("Общий F4")) cameraRig.SetMode(LabCameraRig.ViewMode.Overview);
            if (GUILayout.Button("Дисплеи F5")) cameraRig.SetMode(LabCameraRig.ViewMode.MultiDisplay);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            for (int i = 0; i < cameraRig.lightCameras.Length; i++)
                if (GUILayout.Button($"{cameraRig.lightCameras[i].camera.name.Replace("Камера_", "")} F{i + 1}"))
                    cameraRig.SetMode(LabCameraRig.ViewMode.Single, i);
            GUILayout.EndHorizontal();

            GUILayout.Space(8);
            if (GUILayout.Button("Снять отчёт (4 PNG)", GUILayout.Height(30)))
                reportRequested = true;

            GUILayout.Space(8);
            GUILayout.Label("Клавиши", header);
            GUILayout.Label(
                "Тюк сена: PgUp / PgDn — вверх-вниз\n" +
                "Бочка (выбрать): 1/2 — X, 3/4 — Y, 5/6 — Z\n" +
                "Шар игрока 1: WASD; выбран — 1–6 масштаб, X/Y/Z вращение (Shift — обратно)\n" +
                "Шар игрока 2: стрелки\n" +
                "Клик или Tab — выбрать объект\n" +
                "F12 — фото, Shift+F12 — скрыть интерфейс, P — панель", wrapped);

            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        void DrawLight(LightEntry entry)
        {
            Light light = entry.light;
            GUILayout.Space(6);
            light.enabled = GUILayout.Toggle(light.enabled, $" {entry.title} ({light.type})", header);

            Color.RGBToHSV(light.color, out float h, out float s, out float v);
            h = Slider("Оттенок", h, 0f, 1f);
            s = Slider("Насыщенность", s, 0f, 1f);
            light.color = Color.HSVToRGB(h, s, Mathf.Max(v, 0.01f));
            light.intensity = Slider("Интенсивность", light.intensity, 0f, entry.maxIntensity);

            if (light.type == LightType.Spot)
                light.spotAngle = Slider("Угол, °", light.spotAngle, 1f, 179f);
            if (light.type is LightType.Spot or LightType.Point)
                light.range = Slider("Дальность, м", light.range, 0.5f, 40f);

            Rect swatch = GUILayoutUtility.GetRect(Width - 40, 6);
            var old = GUI.color;
            GUI.color = light.color;
            GUI.DrawTexture(swatch, Texture2D.whiteTexture);
            GUI.color = old;
        }

        static float Slider(string label, float value, float min, float max)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(110));
            value = GUILayout.HorizontalSlider(value, min, max, GUILayout.Width(Width - 110 - 50 - 50));
            GUILayout.Label(value.ToString("0.##"), GUILayout.Width(44));
            GUILayout.EndHorizontal();
            return value;
        }

        /// <summary>Сохраняет общий вид и вид с каждой камеры света в Screenshots/.</summary>
        public void TakeReport()
        {
            string stamp = Screenshots.Stamp;
            Screenshots.SaveCamera(cameraRig.overview, $"Lab_{stamp}_0_Overview");
            for (int i = 0; i < cameraRig.lightCameras.Length; i++)
            {
                var lc = cameraRig.lightCameras[i];
                Screenshots.SaveCamera(lc.camera, $"Lab_{stamp}_{i + 1}_{lc.camera.name}");
            }
            PhotoMode.Toast($"Отчёт: {1 + cameraRig.lightCameras.Length} PNG в {Screenshots.Folder}");
        }
    }
}
