using UnityEngine;
using UnityEngine.InputSystem;
using Village.Core;

namespace Village.Interior
{
    /// <summary>
    /// Шпаргалка горницы (H — скрыть/показать): шесть пунктов методичек 8–9 и 10–11 с клавишами и отметкой
    /// «показано», чтобы пройти всё за 2 минуты. Видна, пока житель под управлением в горнице.
    /// </summary>
    public sealed class InteriorHud : MonoBehaviour
    {
        public HouseInteractor interactor;
        public bool visible = true;
        public float width = 470f;

        [System.NonSerialized] GUIStyle panel, head, line, done, small;

        void Update()
        {
            var kb = Keyboard.current;
            if (Village.Menu.PauseMenu.IsOpen) return;
            if (interactor != null && interactor.Active && kb != null && kb.hKey.wasPressedThisFrame) visible = !visible;
        }

        void OnGUI()
        {
            if (interactor == null || !interactor.Active || PhotoMode.UiHidden) return;
            if (panel == null)
            {
                panel = UiStyle.Panel(13);
                head = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, normal = { textColor = Color.white } };
                line = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true, normal = { textColor = new Color(0.95f, 0.95f, 0.9f) } };
                done = new GUIStyle(line) { fontStyle = FontStyle.Bold, normal = { textColor = new Color(0.55f, 0.95f, 0.5f) } };
                small = new GUIStyle(line) { fontSize = 12, normal = { textColor = new Color(0.78f, 0.8f, 0.76f) } };
            }

            float x = 10f, y = 84f;
            if (!visible)
            {
                var r = new Rect(x, y, 250f, 26f);
                GUI.Label(r, "H — шпаргалка практик 8–11", panel);
                if (Event.current.type == EventType.Repaint) UiInput.Block(r);
                return;
            }

            float inner = width - 20f;
            float h = 30f;
            for (int i = 0; i < 6; i++)
                h += line.CalcHeight(new GUIContent(Row(i)), inner) + small.CalcHeight(new GUIContent(InteriorProgress.Hints[i]), inner - 16f) + 4f;
            // Отдельная сцена 02_House: крыльца нет, Esc — меню паузы; из деревни V/Esc выводят на крыльцо.
            bool standalone = HouseRoom.Instance != null && HouseRoom.Instance.Standalone;
            string keys = "Общие: WASD — ходить, Shift — бег, C — вид 1/3 лица, ПКМ — обзор (3-е лицо), E — печь, " +
                          (standalone ? "Esc — меню" : "V/Esc — выйти на крыльцо") + ", H — скрыть";
            h += small.CalcHeight(new GUIContent(keys), inner) + 12f;

            var rect = new Rect(x, y, width, h);
            GUI.Box(rect, GUIContent.none, panel);
            if (Event.current.type == EventType.Repaint) UiInput.Block(rect);
            GUILayout.BeginArea(new Rect(x + 10f, y + 6f, inner, h - 8f));
            GUILayout.Label("Горница — практики 8–11 за 2 минуты", head);
            for (int i = 0; i < 6; i++)
            {
                GUILayout.Label(Row(i), InteriorProgress.Done((InteriorProgress.Step)i) ? done : line);
                GUILayout.BeginHorizontal();
                GUILayout.Space(16f);
                GUILayout.Label(InteriorProgress.Hints[i], small);
                GUILayout.EndHorizontal();
            }
            GUILayout.Space(6f);
            GUILayout.Label(keys, small);
            GUILayout.EndArea();
        }

        static string Row(int i) =>
            (InteriorProgress.Done((InteriorProgress.Step)i) ? "[x] " : "[  ] ") + (i + 1) + ". " + InteriorProgress.Titles[i];
    }
}
