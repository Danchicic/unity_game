using System.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Core;

namespace Village.Menu
{
    /// <summary>
    /// Подсветка предмета для кнопки «Показать» (практики 8–16): мигающая рамка вокруг экранной проекции
    /// границ предмета и подпись над ней. Границы — объединение Renderer.bounds; восемь углов AABB
    /// проецируются WorldToScreenPoint, рамка — их min/max на экране. Ещё — раннер корутин демо
    /// (переживает загрузку сцены: «Показать» из главного меню).
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class PracticeHighlight : MonoBehaviour
    {
        static PracticeHighlight instance;

        [System.NonSerialized] Transform target;
        [System.NonSerialized] string label;
        [System.NonSerialized] float until;
        [System.NonSerialized] GUIStyle labelStyle;
        [System.NonSerialized] readonly Vector3[] corners = new Vector3[8];

        static PracticeHighlight Instance
        {
            get
            {
                if (instance != null) return instance;
                var go = new GameObject("[PracticeHighlight]");
                DontDestroyOnLoad(go);
                instance = go.AddComponent<PracticeHighlight>();
                return instance;
            }
        }

        /// <summary>Подсветить target на seconds реальных секунд (null — снять подсветку).</summary>
        public static void Show(Transform target, string label, float seconds = 10f)
        {
            var h = Instance;
            h.target = target;
            h.label = label;
            h.until = Time.unscaledTime + seconds;
        }

        /// <summary>Снять подсветку.</summary>
        public static void Clear()
        {
            if (instance != null) instance.target = null;
        }

        /// <summary>Запустить корутину демо (переживает смену сцены).</summary>
        public static Coroutine Run(IEnumerator routine) => Instance.StartCoroutine(routine);

        void OnGUI()
        {
            if (target == null || Time.unscaledTime > until || PhotoMode.UiHidden || PauseMenu.IsOpen) return;
            var cam = Camera.main;
            if (cam == null || !ScreenRect(cam, out var r)) return;
            if (labelStyle == null)
            {
                labelStyle = UiStyle.Panel(14, TextAnchor.MiddleCenter);
                labelStyle.wordWrap = false;        // подпись в одну строку (CalcSize)
            }

            // Пульс 2 Гц: толщина и прозрачность рамки.
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 4f * Mathf.PI);
            float t = 2f + 2f * pulse;
            var prev = GUI.color;
            GUI.color = new Color(1f, 0.85f, 0.2f, 0.6f + 0.4f * pulse);
            GUI.DrawTexture(new Rect(r.x - t, r.y - t, r.width + 2f * t, t), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x - t, r.yMax, r.width + 2f * t, t), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x - t, r.y, t, r.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.xMax, r.y, t, r.height), Texture2D.whiteTexture);
            GUI.color = prev;
            if (string.IsNullOrEmpty(label)) return;
            var size = labelStyle.CalcSize(new GUIContent(label));
            GUI.Label(new Rect(r.center.x - size.x * 0.5f, Mathf.Max(4f, r.y - size.y - 10f), size.x, size.y), label, labelStyle);
        }

        /// <summary>Экранный прямоугольник (координаты IMGUI, y вниз) вокруг границ target; false — за камерой.</summary>
        bool ScreenRect(Camera cam, out Rect rect)
        {
            rect = default;
            var renderers = target.GetComponentsInChildren<Renderer>();
            Bounds b = new(target.position, Vector3.one * 0.3f);
            bool any = false;
            foreach (var rr in renderers)
            {
                if (!rr.enabled || rr is ParticleSystemRenderer) continue;
                if (!any) { b = rr.bounds; any = true; }
                else b.Encapsulate(rr.bounds);
            }
            Vector3 c = b.center, e = b.extents;
            for (int i = 0; i < 8; i++)
                corners[i] = c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (var p in corners)
            {
                Vector3 s = cam.WorldToScreenPoint(p);
                if (s.z <= 0.05f) return false;
                x0 = Mathf.Min(x0, s.x); x1 = Mathf.Max(x1, s.x);
                y0 = Mathf.Min(y0, s.y); y1 = Mathf.Max(y1, s.y);
            }
            const float pad = 6f;
            rect = Rect.MinMaxRect(x0 - pad, Screen.height - y1 - pad, x1 + pad, Screen.height - y0 + pad);
            // Предмет за краем экрана (камеру увели) — не рисуем.
            return rect.width < Screen.width * 1.5f && rect.Overlaps(new Rect(0f, 0f, Screen.width, Screen.height));
        }
    }
}
