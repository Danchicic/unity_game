using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Core
{
    /// <summary>
    /// Плашка IMGUI с собственным полупрозрачным фоном: стандартный GUI.skin.box на светлой траве почти не виден.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class UiStyle
    {
        static Texture2D background;

        public static GUIStyle Panel(int fontSize = 14, TextAnchor alignment = TextAnchor.UpperLeft)
        {
            if (background == null)
            {
                background = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                background.SetPixel(0, 0, new Color(0.05f, 0.07f, 0.06f, 0.72f));
                background.Apply();
            }
            var style = new GUIStyle(GUI.skin.label)
            {
                fontSize = fontSize,
                alignment = alignment,
                wordWrap = true,
                richText = false,
                padding = new RectOffset(10, 10, 6, 6),
            };
            style.normal.background = background;
            style.normal.textColor = new Color(0.95f, 0.95f, 0.92f);
            return style;
        }
    }
}
