using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using Village.Core;
using Village.Transforms;

namespace Village.Lab
{
    /// <summary>
    /// Практика 2: три камеры, каждая показывает свой источник света на своём дисплее (Display 1–3).
    /// Если мониторов меньше трёх: F1–F3 — камера на весь экран, F4 — общий вид, G — сетка 2×2,
    /// F5 — назначить камеры на Display 1–3 принудительно (в редакторе их видно в Game View с выбором дисплея).
    /// Здесь же выбор объекта кликом мыши и Tab для скриптов практики 3.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class LabCameraRig : MonoBehaviour
    {
        [Serializable]
        public sealed class LightCamera
        {
            public string title;
            public Camera camera;
        }

        public enum ViewMode { Grid, Overview, Single, MultiDisplay }

        public Camera overview;
        public LightCamera[] lightCameras = Array.Empty<LightCamera>();
        [Tooltip("Объект, выбранный при старте сцены.")]
        public SelectableObject initialSelection;

        public ViewMode Mode { get; private set; }
        public int SingleIndex { get; private set; }

        /// <summary>Прямоугольник, занятый экранными панелями: клики по нему не выбирают объекты.</summary>
        public static Rect BlockedScreenRect;

        // NonSerialized: иначе перезагрузка домена при входе в Play Mode восстановит стиль пустым (не null),
        // ленивая инициализация его не пересоздаст — текст без фона и цвета.
        [System.NonSerialized] GUIStyle labelStyle;

        void Start()
        {
            if (initialSelection != null) SelectableObject.Select(initialSelection);

            int displays = Display.displays.Length;
            if (displays >= 3)
            {
                for (int i = 1; i < 3; i++)
                    Display.displays[i].Activate();
                SetMode(ViewMode.MultiDisplay);
            }
            else
            {
                SetMode(ViewMode.Grid);
            }
        }

        public void SetMode(ViewMode mode, int singleIndex = 0)
        {
            Mode = mode;
            SingleIndex = Mathf.Clamp(singleIndex, 0, lightCameras.Length - 1);

            switch (mode)
            {
                case ViewMode.Grid:
                    Place(overview, 0, new Rect(0f, 0.5f, 0.5f, 0.5f));
                    var cells = new[] { new Rect(0.5f, 0.5f, 0.5f, 0.5f), new Rect(0f, 0f, 0.5f, 0.5f), new Rect(0.5f, 0f, 0.5f, 0.5f) };
                    for (int i = 0; i < lightCameras.Length; i++)
                        Place(lightCameras[i].camera, 0, i < cells.Length ? cells[i] : Rect.zero);
                    break;

                case ViewMode.Overview:
                    Place(overview, 0, new Rect(0, 0, 1, 1));
                    foreach (var lc in lightCameras) lc.camera.enabled = false;
                    break;

                case ViewMode.Single:
                    overview.enabled = false;
                    for (int i = 0; i < lightCameras.Length; i++)
                    {
                        if (i == SingleIndex) Place(lightCameras[i].camera, 0, new Rect(0, 0, 1, 1));
                        else lightCameras[i].camera.enabled = false;
                    }
                    break;

                case ViewMode.MultiDisplay:
                    overview.enabled = false;
                    for (int i = 0; i < lightCameras.Length; i++)
                        Place(lightCameras[i].camera, i, new Rect(0, 0, 1, 1));
                    break;
            }
        }

        static void Place(Camera cam, int display, Rect rect)
        {
            if (cam == null) return;
            cam.enabled = rect.width > 0f;
            cam.targetDisplay = display;
            cam.rect = rect;
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.f1Key.wasPressedThisFrame) SetMode(ViewMode.Single, 0);
                if (kb.f2Key.wasPressedThisFrame) SetMode(ViewMode.Single, 1);
                if (kb.f3Key.wasPressedThisFrame) SetMode(ViewMode.Single, 2);
                if (kb.f4Key.wasPressedThisFrame) SetMode(ViewMode.Overview);
                if (kb.f5Key.wasPressedThisFrame) SetMode(ViewMode.MultiDisplay);
                if (kb.gKey.wasPressedThisFrame) SetMode(ViewMode.Grid);
                if (kb.tabKey.wasPressedThisFrame) SelectableObject.SelectNext(kb.shiftKey.isPressed ? -1 : 1);
            }

            var mouse = Mouse.current;
            if (mouse != null && mouse.leftButton.wasPressedThisFrame)
            {
                Vector2 pos = mouse.position.ReadValue();
                var guiPos = new Vector2(pos.x, Screen.height - pos.y);
                if (!BlockedScreenRect.Contains(guiPos))
                {
                    Camera cam = CameraUnder(pos);
                    if (cam != null) SelectableObject.Pick(cam, pos);
                }
            }
        }

        Camera CameraUnder(Vector2 screenPos)
        {
            // Камеры с большей глубиной рисуются поверх — проверяем их первыми.
            Camera best = null;
            foreach (var cam in AllCameras())
            {
                if (cam == null || !cam.enabled || cam.targetDisplay != 0) continue;
                if (!cam.pixelRect.Contains(screenPos)) continue;
                if (best == null || cam.depth >= best.depth) best = cam;
            }
            return best;
        }

        System.Collections.Generic.IEnumerable<Camera> AllCameras()
        {
            yield return overview;
            foreach (var lc in lightCameras) yield return lc.camera;
        }

        void OnGUI()
        {
            if (PhotoMode.UiHidden) return;
            labelStyle ??= UiStyle.Panel(14, TextAnchor.MiddleLeft);

            DrawLabel(overview, "Общий вид");
            foreach (var lc in lightCameras) DrawLabel(lc.camera, lc.title);

            if (Mode == ViewMode.MultiDisplay)
            {
                GUI.Box(new Rect(10, Screen.height - 40, 620, 30),
                    "Камеры выведены на Display 1–3. G — вернуть сетку на одном экране.", labelStyle);
            }

            var current = SelectableObject.Current;
            string selected = current != null ? current.displayName : "ничего (клик по объекту или Tab)";
            GUI.Box(new Rect(10, 10, 460, 28), $"Выбрано: {selected}", labelStyle);
        }

        void DrawLabel(Camera cam, string title)
        {
            if (cam == null || !cam.enabled || cam.targetDisplay != 0) return;
            Rect r = cam.pixelRect;
            float guiY = Screen.height - r.yMax;
            // Под верхней строкой «Выбрано» оставляем место.
            float offset = guiY < 1f ? 44f : 10f;
            GUI.Box(new Rect(r.x + 10, guiY + offset, 220, 26), title, labelStyle);
        }
    }
}
