using Unity.Profiling;
using UnityEngine;
using Village.Ambience;
using Village.CameraRig;
using Village.Core;
using Village.Menu;

namespace Village.Life
{
    /// <summary>
    /// Интерфейс этапа «Жизнь» (IMGUI, полупрозрачные панели UiStyle):
    /// слева внизу — портрет, имя, роль, настроение, 6 потребностей и очередь действий (ПКМ по чипу — отмена);
    /// по центру — часы, день, скорость времени и погода; справа — запасы фермы и журнал событий с кнопкой «Показать».
    /// Над головой выбранного и ближних жителей — «мысль» (что делает), рисуется в экранных координатах.
    /// Все панели регистрируются в <see cref="UiInput"/>, чтобы клик по ним не уходил в мир.
    /// </summary>
    public sealed class LifeHud : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.Hud");

        [Tooltip("Сколько «мыслей» ближних жителей показывать (кроме выбранного).")]
        public int maxBubbles = 6;
        public float bubbleDistance = 35f;
        public int logLines = 6;

        // NonSerialized: иначе перезагрузка домена при входе в Play Mode восстановит стиль пустым (не null),
        // ленивая инициализация его не пересоздаст — текст без фона и цвета.
        [System.NonSerialized] GUIStyle panel, title, small, chip, chipCurrent, bubble, bubbleSelected, button, buttonOn, portrait, center;
        Camera cam;

        void OnGUI()
        {
            if (PhotoMode.UiHidden || PauseMenu.IsOpen) return;
            using (Marker.Auto())
            {
                EnsureStyles();
                if (cam == null) cam = Camera.main;
                // В горнице деревенские панели (житель, журнал) закрывали бы комнату и шпаргалку практик 8–11:
                // остаются только часы.
                bool inside = Village.Interior.InteriorLink.PlayerInside;
                if (!inside)
                {
                    DrawBubbles();
                    DrawVillagerPanel();
                }
                DrawClock();
                if (!inside) DrawStockAndLog();
            }
        }

        void EnsureStyles()
        {
            if (panel != null) return;
            panel = UiStyle.Panel(13);
            title = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold, normal = { textColor = Color.white } };
            small = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = false, normal = { textColor = new Color(0.9f, 0.9f, 0.85f) } };
            chip = new GUIStyle(UiStyle.Panel(10, TextAnchor.MiddleCenter)) { padding = new RectOffset(3, 3, 2, 2) };
            chipCurrent = new GUIStyle(chip) { fontStyle = FontStyle.Bold };
            chipCurrent.normal.textColor = new Color(1f, 0.9f, 0.45f);
            bubble = new GUIStyle(UiStyle.Panel(12, TextAnchor.MiddleCenter)) { wordWrap = false, padding = new RectOffset(8, 8, 3, 3) };
            bubbleSelected = new GUIStyle(bubble) { fontStyle = FontStyle.Bold };
            bubbleSelected.normal.textColor = new Color(1f, 0.92f, 0.5f);
            button = new GUIStyle(GUI.skin.button) { fontSize = 12 };
            buttonOn = new GUIStyle(button) { fontStyle = FontStyle.Bold };
            buttonOn.normal.textColor = buttonOn.hover.textColor = new Color(1f, 0.85f, 0.3f);
            portrait = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
            center = new GUIStyle(GUI.skin.label) { fontSize = 15, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
        }

        static void Block(Rect r)
        {
            if (Event.current.type == EventType.Repaint) UiInput.Block(r);
        }

        // ---------- «Мысли» над головами ----------

        void DrawBubbles()
        {
            if (cam == null || Event.current.type != EventType.Repaint) return;
            var selected = Villager.Selected;
            if (selected != null) Bubble(selected, true);
            var near = Population.Nearest;
            int shown = 0;
            for (int i = 0; i < near.Count && shown < maxBubbles; i++)
            {
                var v = near[i];
                if (Population.DistanceToCamera(i) > bubbleDistance) break;
                if (v == selected || v.Hidden || string.IsNullOrEmpty(v.Bubble)) continue;
                if (Bubble(v, false)) shown++;
            }
        }

        bool Bubble(Villager v, bool isSelected)
        {
            if (v.Hidden || string.IsNullOrEmpty(v.Bubble)) return false;
            float h = 2.05f * v.transform.localScale.y + 0.25f;
            Vector3 sp = cam.WorldToScreenPoint(v.transform.position + Vector3.up * h);
            if (sp.z <= 0f) return false;
            var style = isSelected ? bubbleSelected : bubble;
            string text = isSelected ? v.displayName + ": " + v.Bubble : v.Bubble;
            Vector2 size = style.CalcSize(new GUIContent(text));
            var r = new Rect(sp.x - size.x * 0.5f, Screen.height - sp.y - size.y, size.x, size.y);
            GUI.Label(r, text, style);
            return true;
        }

        // ---------- Выбранный житель ----------

        void DrawVillagerPanel()
        {
            var v = Villager.Selected;
            const float w = 384f, h = 236f;
            float x = 10f, y = Screen.height - h - 10f;

            // Портреты семьи над панелью: клик — выбрать (как Tab).
            var family = Population.Instance != null ? Population.Instance.family : null;
            if (family != null && family.Length > 0)
            {
                var famRect = new Rect(x, y - 44f, family.Length * 44f + 8f, 40f);
                Block(famRect);
                for (int i = 0; i < family.Length; i++)
                {
                    var f = family[i];
                    if (f == null) continue;
                    var r = new Rect(x + 4f + i * 44f, y - 42f, 38f, 36f);
                    if (Portrait(r, f, f == v, 14)) Villager.Select(f);
                }
            }

            var rect = new Rect(x, y, w, h);
            Block(rect);
            GUI.Box(rect, GUIContent.none, panel);
            if (v == null)
            {
                GUI.Label(new Rect(x + 12f, y + 12f, w - 24f, 60f), "Никто не выбран.\nЛКМ по жителю — выбрать, Tab — своя семья.", small);
                return;
            }

            Portrait(new Rect(x + 10f, y + 10f, 56f, 56f), v, false, 20);
            GUI.Label(new Rect(x + 76f, y + 8f, w - 86f, 24f), v.displayName, title);
            string where = v.homeYard >= 0 ? $", двор {v.homeYard + 1}" : "";
            GUI.Label(new Rect(x + 76f, y + 30f, w - 86f, 18f), ActionCatalog.RoleName(v.role) + where + (v.family ? " · ваша семья" : ""), small);
            float mood = v.Mood;
            GUI.Label(new Rect(x + 76f, y + 48f, 90f, 18f), "Настроение", small);
            Bar(new Rect(x + 160f, y + 52f, w - 172f, 10f), mood);

            // 6 потребностей в два столбца.
            for (int i = 0; i < 6; i++)
            {
                float cx = x + 12f + (i % 2) * 186f, cy = y + 74f + (i / 2) * 20f;
                GUI.Label(new Rect(cx, cy - 3f, 70f, 18f), ActionCatalog.NeedNames[i], small);
                Bar(new Rect(cx + 70f, cy + 2f, 104f, 10f), v.needs[i]);
            }

            // Очередь: текущее действие + до 6 команд. ПКМ по чипу — отмена.
            float qy = y + 140f;
            GUI.Label(new Rect(x + 12f, qy, w - 24f, 18f), "Очередь (ПКМ по иконке — отменить):", small);
            qy += 20f;
            const float cw = 50f, ch = 40f;
            var e = Event.current;
            float qx = x + 12f;
            if (v.CurrentAction != null)
            {
                var r = new Rect(qx, qy, cw, ch);
                GUI.Label(r, Short(v.CurrentAction == ActionCatalog.GoTo ? "Идти" : v.CurrentAction.name), chipCurrent);
                if (e.type == EventType.MouseDown && e.button == 1 && r.Contains(e.mousePosition))
                {
                    v.CancelCurrent();
                    e.Use();
                }
                qx += cw + 4f;
            }
            for (int i = 0; i < v.queue.Count; i++)
            {
                var r = new Rect(qx, qy, cw, ch);
                GUI.Label(r, Short(v.queue[i].Label), chip);
                if (e.type == EventType.MouseDown && e.button == 1 && r.Contains(e.mousePosition))
                {
                    v.CancelQueued(i);
                    e.Use();
                    break;
                }
                qx += cw + 4f;
            }
            if (v.CurrentAction == null && v.queue.Count == 0)
                GUI.Label(new Rect(qx, qy + 10f, 300f, 18f), "— пусто: житель решает сам —", small);

            string state = v.CurrentState switch
            {
                Villager.State.Walking => "идёт",
                Villager.State.Acting => "занят",
                Villager.State.Inside => "в доме",
                Villager.State.Controlled => "под вашим управлением (V/Esc — отпустить)",
                _ => "свободен",
            };
            GUI.Label(new Rect(x + 12f, y + h - 26f, w - 24f, 18f), $"Сейчас: {state}{(string.IsNullOrEmpty(v.Bubble) ? "" : " — " + v.Bubble)}", small);
        }

        bool Portrait(Rect r, Villager v, bool highlighted, int fontSize)
        {
            // Рамка 2 px и заливка цветом одежды — один фон стиля (9-slice), инициалы — текст того же вызова:
            // 2 draw call / SetPass на портрет вместо 3 (IMGUI не объединяет вызовы).
            GUI.Label(new Rect(r.x - 2f, r.y - 2f, r.width + 4f, r.height + 4f), Initials(v.displayName),
                PortraitStyle(v.outfitColor, highlighted, fontSize));
            var e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
            {
                e.Use();
                return true;
            }
            return false;
        }

        [System.NonSerialized] System.Collections.Generic.Dictionary<(Color, bool, int), GUIStyle> portraitStyles;

        /// <summary>Стиль портрета: текстура 5 × 5 (рамка 2 px — золотая у выбранного, иначе чёрная 60 %; центр — цвет одежды).</summary>
        GUIStyle PortraitStyle(Color fill, bool highlighted, int fontSize)
        {
            portraitStyles ??= new();
            var key = (fill, highlighted, fontSize);
            if (portraitStyles.TryGetValue(key, out var style)) return style;
            var frame = highlighted ? new Color(1f, 0.85f, 0.3f) : new Color(0f, 0f, 0f, 0.6f);
            var tex = new Texture2D(5, 5, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            for (int y = 0; y < 5; y++)
            for (int x = 0; x < 5; x++)
                tex.SetPixel(x, y, x == 2 && y == 2 ? new Color(fill.r, fill.g, fill.b, 1f) : frame);
            tex.Apply();
            style = new GUIStyle(portrait) { fontSize = fontSize, border = new RectOffset(2, 2, 2, 2) };
            style.normal.background = tex;
            portraitStyles[key] = style;
            return style;
        }

        void OnDestroy()
        {
            if (portraitStyles == null) return;
            foreach (var style in portraitStyles.Values) Destroy(style.normal.background);
            portraitStyles = null;
        }

        static string Initials(string name)
        {
            if (string.IsNullOrEmpty(name)) return "?";
            int space = name.IndexOf(' ');
            return space > 0 && space + 1 < name.Length ? $"{name[0]}{name[space + 1]}" : name.Substring(0, 1);
        }

        /// <summary>Подпись чипа: первые два слова, не длиннее ~16 символов.</summary>
        static string Short(string text)
        {
            if (text.Length <= 16) return text.Replace(' ', '\n');
            int first = text.IndexOf(' ');
            if (first < 0) return text.Substring(0, 14) + "…";
            int second = text.IndexOf(' ', first + 1);
            return second > 0 ? text.Substring(0, second).Replace(' ', '\n') : text.Replace(' ', '\n');
        }

        /// <summary>Полоска 0–100: цвет от красного (0) через жёлтый к зелёному (100).</summary>
        static void Bar(Rect r, float value)
        {
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            float t = Mathf.Clamp01(value / 100f);
            GUI.color = t < 0.5f ? Color.Lerp(new Color(0.9f, 0.2f, 0.15f), new Color(0.95f, 0.8f, 0.2f), t * 2f)
                                 : Color.Lerp(new Color(0.95f, 0.8f, 0.2f), new Color(0.3f, 0.85f, 0.3f), t * 2f - 1f);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width * t, r.height), Texture2D.whiteTexture);
            GUI.color = old;
        }

        // ---------- Часы и скорость ----------

        static readonly string[] SpeedLabels = { "II", "×1", "×3", "×10" };

        /// <summary>Высота панели часов от нижнего края экрана (с отступом): выше неё рисуют подсказки водителя.</summary>
        public const float ClockTop = 92f + 10f;

        void DrawClock()
        {
            const float w = 300f, h = 92f;
            var rect = new Rect((Screen.width - w) * 0.5f, Screen.height - h - 10f, w, h);
            Block(rect);
            GUI.Box(rect, GUIContent.none, panel);
            string night = GameClock.IsNight ? " · ночь" : "";
            GUI.Label(new Rect(rect.x, rect.y + 4f, w, 24f), $"День {GameClock.Day} · {GameClock.ClockText}{night}", center);
            float bw = 62f, bx = rect.x + (w - bw * 4f - 18f) * 0.5f;
            for (int i = 0; i < SpeedLabels.Length; i++)
            {
                bool on = GameClock.SpeedIndex == i;
                if (GUI.Button(new Rect(bx + i * (bw + 6f), rect.y + 34f, bw, 26f), SpeedLabels[i], on ? buttonOn : button))
                    GameClock.SetSpeed(i);
            }
            GUI.Label(new Rect(rect.x + 8f, rect.y + 64f, w - 16f, 22f), "Погода: " + Weather.Describe(), small);
        }

        // ---------- Запасы и журнал ----------

        void DrawStockAndLog()
        {
            var entries = EventLog.Entries;
            int lines = Mathf.Min(logLines, entries.Count);
            const float w = 400f;
            float h = 58f + Mathf.Max(1, lines) * 24f;
            var rect = new Rect(Screen.width - w - 10f, Screen.height - h - 10f, w, h);
            Block(rect);
            GUI.Box(rect, GUIContent.none, panel);
            GUI.Label(new Rect(rect.x + 10f, rect.y + 6f, w - 20f, 18f),
                $"Зерно {FarmStock.GrainTons:0} т · Молоко {FarmStock.MilkLiters:0} л · Яйца {FarmStock.Eggs} · Топливо {FarmStock.FuelLiters:0} л", small);
            GUI.Label(new Rect(rect.x + 10f, rect.y + 28f, w - 20f, 18f), "Журнал событий:", small);
            if (lines == 0)
            {
                GUI.Label(new Rect(rect.x + 10f, rect.y + 50f, w - 20f, 18f), "пока тихо", small);
                return;
            }
            for (int k = 0; k < lines; k++)
            {
                var entry = entries[entries.Count - 1 - k];         // новые сверху
                float ly = rect.y + 50f + k * 24f;
                GUI.Label(new Rect(rect.x + 10f, ly, w - 110f, 20f), entry.time + "  " + entry.text, small);
                if (GUI.Button(new Rect(rect.x + w - 92f, ly, 82f, 20f), "Показать", button) && SimsCamera.Main != null)
                {
                    Vector3 point = entry.target != null ? entry.target.position : entry.point;
                    if (SimsCamera.Main.FollowTarget == null) SimsCamera.Main.FlyTo(point);
                }
            }
        }
    }
}
