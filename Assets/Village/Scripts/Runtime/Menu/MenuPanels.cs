using System.Text;
using UnityEngine;
using Village.Ambience;
using Village.Core;
using Village.Saving;

namespace Village.Menu
{
    /// <summary>
    /// Общие экраны главного меню и меню паузы (IMGUI): «Практики», «Титры», «Сохранения», «Настройки».
    /// Каждый экран рисуется в заданном прямоугольнике; стили создаются лениво внутри OnGUI.
    /// </summary>
    public sealed class MenuPanels
    {
        GUIStyle panel, header, body, small, button, buttonSmall, credit;
        readonly string[] slotInfo = new string[5];
        float slotInfoAt = -1f;
        Vector2 practicesScroll, savesScroll;
        float creditsOffset;
        bool creditsManual;
        string creditsText;
        TextAsset creditsSource;

        public void EnsureStyles()
        {
            if (panel != null) return;
            panel = UiStyle.Panel(14);
            header = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
            body = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true, richText = true, normal = { textColor = new Color(0.95f, 0.95f, 0.9f) } };
            small = new GUIStyle(body) { fontSize = 12, normal = { textColor = new Color(0.8f, 0.82f, 0.78f) } };
            button = new GUIStyle(GUI.skin.button) { fontSize = 18 };
            buttonSmall = new GUIStyle(GUI.skin.button) { fontSize = 13 };
            credit = new GUIStyle(body) { fontSize = 16, alignment = TextAnchor.UpperCenter, richText = true };
        }

        public GUIStyle Button => button;
        public GUIStyle Header => header;

        /// <summary>Затемнить экран и не пропускать клики в мир.</summary>
        public void Dim(float alpha = 0.55f)
        {
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, alpha);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = old;
            if (Event.current.type == EventType.Repaint) UiInput.Block(new Rect(0, 0, Screen.width, Screen.height));
        }

        /// <summary>Рамка экрана с заголовком и кнопкой «Назад». Возвращает внутреннюю область; back = true при нажатии.</summary>
        public Rect Frame(string title, float width, float height, out bool back)
        {
            width = Mathf.Min(width, Screen.width - 40f);
            height = Mathf.Min(height, Screen.height - 40f);
            var rect = new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height);
            GUI.Box(rect, GUIContent.none, panel);
            GUI.Label(new Rect(rect.x, rect.y + 8f, rect.width, 32f), title, header);
            back = GUI.Button(new Rect(rect.x + 12f, rect.y + 10f, 110f, 30f), "◂ Назад", buttonSmall);
            return new Rect(rect.x + 16f, rect.y + 52f, rect.width - 32f, rect.height - 64f);
        }

        // ---------- Практики ----------

        public void Practices(Rect area, System.Action<Practice> onShow)
        {
            var list = PracticeCatalog.All;
            float w = area.width - 20f;
            float total = 0f;
            var heights = new float[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                heights[i] = body.CalcHeight(new GUIContent(Text(list[i])), w - 130f) + 14f;
                total += heights[i] + (i == 0 || list[i].number != list[i - 1].number ? 30f : 0f);
            }
            practicesScroll = GUI.BeginScrollView(area, practicesScroll, new Rect(0, 0, w, total));
            float y = 0f;
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                if (i == 0 || p.number != list[i - 1].number)
                {
                    GUI.Label(new Rect(0, y + 4f, w, 24f), $"<b>Практика {p.number}</b>", body);
                    y += 30f;
                }
                var row = new Rect(0, y, w, heights[i]);
                var old = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, i % 2 == 0 ? 0.06f : 0.02f);
                GUI.DrawTexture(row, Texture2D.whiteTexture);
                GUI.color = old;
                GUI.Label(new Rect(8f, y + 6f, w - 140f, heights[i] - 8f), Text(p), body);
                if (p.CanShow && GUI.Button(new Rect(w - 118f, y + 8f, 110f, 30f), "Показать", buttonSmall)) onShow?.Invoke(p);
                if (p.demoId != null)
                    GUI.Label(new Rect(w - 122f, y + 42f, 118f, 34f), PracticeCatalog.HasDemo(p.demoId) ? "демо подключено" : "демо: " + p.demoId, small);
                y += heights[i];
            }
            GUI.EndScrollView();
        }

        static string Text(Practice p) =>
            $"<b>{p.id}. {p.requirement}</b>\nКак сделано: {p.shows}\nГде: {p.where}\nКак показать: {p.how}";

        // ---------- Титры ----------

        /// <summary>Прокручиваемые титры: сами едут вверх (30 px/с), колесо — вручную.</summary>
        public void Credits(Rect area, TextAsset source)
        {
            if (creditsText == null || creditsSource != source)
            {
                creditsSource = source;
                creditsText = FromMarkdown(source != null ? source.text : FallbackCredits);
                creditsOffset = -area.height * 0.6f;
                creditsManual = false;
            }
            var e = Event.current;
            if (e.type == EventType.ScrollWheel && area.Contains(e.mousePosition))
            {
                creditsOffset += e.delta.y * 20f;
                creditsManual = true;
                e.Use();
            }
            float height = credit.CalcHeight(new GUIContent(creditsText), area.width - 40f);
            if (!creditsManual && e.type == EventType.Repaint) creditsOffset += Time.unscaledDeltaTime * 30f;
            if (creditsOffset > height) creditsOffset = -area.height;
            creditsOffset = Mathf.Max(creditsOffset, -area.height);
            GUI.BeginGroup(area);
            GUI.Label(new Rect(20f, -creditsOffset, area.width - 40f, height), creditsText, credit);
            GUI.EndGroup();
        }

        /// <summary>Markdown → rich text IMGUI: заголовки жирные, маркеры списка — «·», `код` и ссылки — как есть.</summary>
        public static string FromMarkdown(string md)
        {
            var sb = new StringBuilder();
            foreach (var raw in md.Replace("\r", "").Split('\n'))
            {
                string line = raw.TrimEnd();
                if (line.StartsWith("#"))
                {
                    int level = 0;
                    while (level < line.Length && line[level] == '#') level++;
                    string title = line.Substring(level).Trim();
                    sb.Append(level <= 1 ? $"\n<size=26><b>{title}</b></size>\n" : $"\n<size=19><b>{title}</b></size>\n");
                    continue;
                }
                if (line.StartsWith("- ") || line.StartsWith("* ")) line = "· " + line.Substring(2);
                line = line.Replace("**", "").Replace("`", "");
                sb.Append(line).Append('\n');
            }
            return sb.ToString();
        }

        const string FallbackCredits =
            "# Деревня\nМатематика для программирования · практики 1–16\n\n" +
            "## Ассеты\n- Poly Haven — текстуры и HDRI (CC0)\n- Unity Starter Assets — персонаж и анимации (Unity Companion License)\n" +
            "- Звуки окружения — процедурный синтез (свои)\n\nПолный список — Assets/Village/CREDITS.md";

        // ---------- Сохранения ----------

        static readonly string[] SlotOrder = { SaveSystem.QuickSlot, SaveSystem.AutoSlot, "1", "2", "3" };

        /// <summary>Слоты: сохранить (если в деревне), загрузить, удалить. loaded — нажали «Загрузить».</summary>
        public void Saves(Rect area, bool canSave, out bool loaded)
        {
            loaded = false;
            float rowH = 58f;
            savesScroll = GUI.BeginScrollView(area, savesScroll, new Rect(0, 0, area.width - 20f, SlotOrder.Length * rowH + 40f));
            float w = area.width - 20f, y = 0f;
            // Заголовки слотов читаются с диска — не чаще раза в секунду, а не на каждое событие OnGUI.
            if (Time.unscaledTime >= slotInfoAt)
            {
                slotInfoAt = Time.unscaledTime + 1f;
                for (int i = 0; i < SlotOrder.Length; i++) slotInfo[i] = SaveSystem.Describe(SlotOrder[i]);
            }
            for (int i = 0; i < SlotOrder.Length; i++)
            {
                string slot = SlotOrder[i], info = slotInfo[i];
                GUI.Label(new Rect(4f, y + 4f, w - 330f, 24f), "<b>" + SaveSystem.SlotName(slot) + "</b>", body);
                GUI.Label(new Rect(4f, y + 26f, w - 330f, 24f), info ?? "пусто", small);
                float bx = w - 320f;
                GUI.enabled = canSave && slot != SaveSystem.AutoSlot;
                if (GUI.Button(new Rect(bx, y + 10f, 100f, 32f), "Сохранить", buttonSmall) && SaveSystem.Save(slot)) slotInfoAt = -1f;
                GUI.enabled = info != null;
                if (GUI.Button(new Rect(bx + 106f, y + 10f, 100f, 32f), "Загрузить", buttonSmall) && SaveSystem.Load(slot)) loaded = true;
                if (GUI.Button(new Rect(bx + 212f, y + 10f, 100f, 32f), "Удалить", buttonSmall))
                {
                    SaveSystem.Delete(slot);
                    slotInfoAt = -1f;
                }
                GUI.enabled = true;
                y += rowH;
            }
            GUI.Label(new Rect(4f, y + 4f, w, 40f),
                (canSave ? "F5 — быстрое сохранение, F8 — быстрая загрузка. " : "Сохраняться можно в деревне. ") +
                "Автосохранение — при смене игровых суток. Папка: " + SaveSystem.Folder, small);
            GUI.EndScrollView();
        }

        // ---------- Настройки ----------

        static readonly string[] BusNames = { "Общая громкость", "Музыка", "Окружение", "Эффекты", "Интерфейс" };

        public void Settings(Rect area)
        {
            float y = area.y, x = area.x, w = area.width;
            string[] names = QualitySettings.names;
            int level = QualitySettings.GetQualityLevel();
            GUI.Label(new Rect(x, y, 220f, 30f), "Качество графики", body);
            if (GUI.Button(new Rect(x + 230f, y, 220f, 30f), names[level] + "  ▸", buttonSmall))
                QualityPresets.Apply(names[(level + 1) % names.Length], remember: true);
            y += 46f;

            for (int i = 0; i < BusNames.Length; i++)
            {
                var bus = (AudioBus)i;
                float v = VillageAudio.GetVolume(bus);
                GUI.Label(new Rect(x, y, 220f, 24f), BusNames[i], body);
                float nv = GUI.HorizontalSlider(new Rect(x + 230f, y + 7f, Mathf.Min(320f, w - 320f), 18f), v, 0f, 1f);
                GUI.Label(new Rect(x + 240f + Mathf.Min(320f, w - 320f), y, 90f, 24f), $"{nv * 100f:0} %  ({VillageAudio.ToDecibels(nv):0} дБ)", small);
                if (!Mathf.Approximately(nv, v)) VillageAudio.SetVolume(bus, nv);
                y += 34f;
            }
            if (VillageAudio.Mixer == null)
            {
                GUI.Label(new Rect(x, y, w, 40f), "Микшер не найден (Resources/VillageMixer) — работает только общая громкость.", small);
                y += 40f;
            }

            var weather = Weather.Instance;
            if (weather == null) return;
            y += 10f;
            GUI.Label(new Rect(x, y, w, 24f), $"Погода сейчас: {Weather.Describe()}   (в игре F6 — следующая)", body);
            y += 30f;
            for (int k = 0; k < 5; k++)
            {
                var kind = (WeatherKind)k;
                if (GUI.Button(new Rect(x + k * 112f, y, 106f, 30f), Weather.Name(kind), buttonSmall)) weather.Set(kind);
            }
            y += 40f;
            weather.randomWeather = GUI.Toggle(new Rect(x, y, w, 24f), weather.randomWeather, "  Погода меняется сама (случайно по суткам)");
        }
    }
}
