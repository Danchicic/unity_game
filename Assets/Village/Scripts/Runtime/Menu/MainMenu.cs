using UnityEngine;
using Village.Ambience;
using Village.Core;
using Village.Saving;

namespace Village.Menu
{
    /// <summary>
    /// Главное меню: деревня, лаборатория (практики 2–3), «Практики» (список требований 1–16 с кнопкой
    /// «Показать»), «Сохранения», «Настройки» (качество, громкость), «Титры» (атрибуция ассетов), выход.
    /// </summary>
    public sealed class MainMenu : MonoBehaviour
    {
        enum Screen { Main, Practices, Saves, Settings, Credits }

        [Tooltip("Титры — Assets/Village/CREDITS.md (назначает MenuSceneBuilder).")]
        public TextAsset credits;
        [Tooltip("Фоновая музыка меню (шина Music).")]
        public AudioClip music;

        // NonSerialized: иначе перезагрузка домена при входе в Play Mode восстановит стиль пустым (не null),
        // ленивая инициализация его не пересоздаст — текст без фона и цвета.
        [System.NonSerialized] GUIStyle title, button, note;
        [System.NonSerialized] MenuPanels panels;
        Screen screen;

        void Start()
        {
            if (music == null) return;
            var source = VillageAudio.Configure(gameObject.AddComponent<AudioSource>(), AudioBus.Music, 0f, 0);
            source.clip = music;
            source.loop = true;
            source.volume = 0.6f;
            source.Play();
        }

        void OnGUI()
        {
            panels ??= new MenuPanels();
            panels.EnsureStyles();
            title ??= new GUIStyle(GUI.skin.label) { fontSize = 46, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
            button ??= new GUIStyle(GUI.skin.button) { fontSize = 20 };
            note ??= new GUIStyle(GUI.skin.label) { fontSize = 14, alignment = TextAnchor.MiddleCenter, wordWrap = true, normal = { textColor = new Color(1f, 1f, 1f, 0.75f) } };

            bool back = false;
            switch (screen)
            {
                case Screen.Practices:
                    panels.Practices(panels.Frame("Практики 1–16: что, где и как показать", 1100f, 900f, out back), PracticeCatalog.Show);
                    break;
                case Screen.Saves:
                    panels.Saves(panels.Frame("Сохранения", 860f, 480f, out back), false, out _);
                    break;
                case Screen.Settings:
                    panels.Settings(panels.Frame("Настройки", 760f, 420f, out back));
                    break;
                case Screen.Credits:
                    panels.Credits(panels.Frame("Титры", 900f, 900f, out back), credits);
                    break;
                default:
                    DrawMain();
                    break;
            }
            if (back) screen = Screen.Main;
        }

        void DrawMain()
        {
            float w = 420f, x = (UnityEngine.Screen.width - w) * 0.5f, y = UnityEngine.Screen.height * 0.12f;
            GUI.Label(new Rect(0, y, UnityEngine.Screen.width, 70), "Деревня", title);
            GUI.Label(new Rect(0, y + 62, UnityEngine.Screen.width, 30), "Математика для программирования · практики 1–16", note);
            y += 120;

            if (GUI.Button(new Rect(x, y, w, 46), "Деревня  (практики 4–7)", button)) SceneNav.Load(SceneNav.Village);
            y += 54;
            if (SaveSystem.Exists(SaveSystem.AutoSlot) || SaveSystem.Exists(SaveSystem.QuickSlot))
            {
                if (GUI.Button(new Rect(x, y, w, 46), "Продолжить  (последнее сохранение)", button)) SaveSystem.Load(Latest());
                y += 54;
            }
            if (GUI.Button(new Rect(x, y, w, 46), "Лаборатория  (практики 2–3)", button)) SceneNav.Load(SceneNav.Lab);
            y += 54;
            if (GUI.Button(new Rect(x, y, w, 46), "Практики  (показать на защите)", button)) screen = Screen.Practices;
            y += 54;
            if (GUI.Button(new Rect(x, y, w, 46), "Сохранения", button)) screen = Screen.Saves;
            y += 54;
            if (GUI.Button(new Rect(x, y, w, 46), "Настройки", button)) screen = Screen.Settings;
            y += 54;
            if (GUI.Button(new Rect(x, y, w, 46), "Титры", button)) screen = Screen.Credits;
            y += 54;
            if (GUI.Button(new Rect(x, y, w, 46), "Выход", button)) Application.Quit();
            y += 58;

            GUI.Label(new Rect(x - 80, y, w + 160, 60),
                $"Качество: {QualityPresets.Current} (по видеокарте {SystemInfo.graphicsDeviceName}). Esc в деревне и горнице — пауза, в лаборатории — назад в меню.", note);
        }

        /// <summary>Самое свежее из автосохранения и быстрого (по времени файла).</summary>
        static string Latest()
        {
            if (!SaveSystem.Exists(SaveSystem.QuickSlot)) return SaveSystem.AutoSlot;
            if (!SaveSystem.Exists(SaveSystem.AutoSlot)) return SaveSystem.QuickSlot;
            return System.IO.File.GetLastWriteTimeUtc(SaveSystem.PathFor(SaveSystem.QuickSlot)) >=
                   System.IO.File.GetLastWriteTimeUtc(SaveSystem.PathFor(SaveSystem.AutoSlot)) ? SaveSystem.QuickSlot : SaveSystem.AutoSlot;
        }
    }
}
