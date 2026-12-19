using System.Collections;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Village.Core
{
    /// <summary>
    /// Фоторежим (F12): прячет интерфейс на кадр и сохраняет PNG в Screenshots/.
    /// Shift+F12 прячет или показывает интерфейс без снимка. Живёт во всех сценах.
    /// Здесь же короткие всплывающие сообщения (Toast) для всего проекта.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class PhotoMode : MonoBehaviour
    {
        /// <summary>Все экранные панели проверяют этот флаг перед отрисовкой.</summary>
        public static bool UiHidden { get; private set; }

        static PhotoMode instance;
        static string toastText;
        static float toastUntil;
        bool capturing;
        // NonSerialized: иначе перезагрузка домена при входе в Play Mode восстановит стиль пустым (не null),
        // ленивая инициализация его не пересоздаст — текст без фона и цвета.
        [System.NonSerialized] GUIStyle toastStyle;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (instance != null) return;
            var go = new GameObject("[PhotoMode]");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<PhotoMode>();
        }

        public static void Toast(string text, float seconds = 4f)
        {
            toastText = text;
            toastUntil = Time.unscaledTime + seconds;
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb == null || capturing || !kb.f12Key.wasPressedThisFrame) return;

            if (kb.shiftKey.isPressed)
                UiHidden = !UiHidden;
            else
                StartCoroutine(Capture());
        }

        IEnumerator Capture()
        {
            capturing = true;
            bool wasHidden = UiHidden;
            UiHidden = true;
            yield return new WaitForEndOfFrame();

            Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
            string path = Screenshots.MakePath($"Photo_{Screenshots.Stamp}");
            File.WriteAllBytes(path, shot.EncodeToPNG());
            Destroy(shot);

            UiHidden = wasHidden;
            capturing = false;
            Toast($"Снимок сохранён: {path}");
        }

        void OnGUI()
        {
            if (UiHidden || string.IsNullOrEmpty(toastText) || Time.unscaledTime > toastUntil) return;
            toastStyle ??= UiStyle.Panel(16, TextAnchor.MiddleCenter);
            toastStyle.wordWrap = true;
            // Над нижней полосой HUD (часы 102 px + подсказка водителя ~80 px), высота — по тексту.
            var rect = new Rect(Screen.width * 0.5f - 320, 0, 640, 0);
            rect.height = Mathf.Max(44f, toastStyle.CalcHeight(new GUIContent(toastText), rect.width));
            rect.y = Screen.height - 190f - rect.height;
            GUI.depth = -50;
            GUI.Box(rect, toastText, toastStyle);
        }
    }
}
