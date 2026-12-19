using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using Village.Core;
using Village.Life;
using Village.Saving;

namespace Village.Menu
{
    /// <summary>
    /// Меню паузы (Esc в деревне и других игровых сценах, кроме лаборатории): «Продолжить / Сохранить /
    /// Загрузить / Настройки / Практики / В главное меню». Время стоит (скорость 0), звук на паузе.
    /// Цепочка Esc: сначала его забирают «ближние» действия (закрыть круговое меню, отпустить жителя, снять
    /// выбор, выйти из машины — они вызывают SceneNav.ConsumeEscape в Update); если никто не забрал, в
    /// LateUpdate (раньше SceneNav) Esc открывает паузу и тоже помечается обработанным — SceneNav не уводит в меню.
    /// </summary>
    [AutoStaticsCleanup]
    [DefaultExecutionOrder(-100)]
    public sealed partial class PauseMenu : MonoBehaviour
    {
        enum Screen { Main, Saves, Settings, Practices }

        static PauseMenu instance;
        public static bool IsOpen { get; private set; }

        [System.NonSerialized] MenuPanels panels;
        Screen screen;
        int speedBefore = 1;
        float scaleBefore = 1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (instance != null) return;
            var go = new GameObject("[PauseMenu]");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<PauseMenu>();
        }

        /// <summary>Сцены с паузой: все, кроме главного меню и лаборатории (там Esc — сразу в меню).</summary>
        static bool Allowed
        {
            get
            {
                string s = SceneManager.GetActiveScene().name;
                return s != SceneNav.MainMenu && s != SceneNav.Lab;
            }
        }

        /// <summary>Забрал ли Esc в этом кадре кто-то раньше (выход из машины, из прямого управления и т. п.).</summary>
        static bool EscapeConsumed() => SceneNav.EscapeConsumed;

        public static void Open()
        {
            if (IsOpen || instance == null) return;
            IsOpen = true;
            instance.screen = Screen.Main;
            instance.speedBefore = GameClock.SpeedIndex;
            instance.scaleBefore = Time.timeScale;
            if (GameClock.Instance != null) GameClock.SetSpeed(0);
            else Time.timeScale = 0f;
            AudioListener.pause = true;
        }

        public static void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            AudioListener.pause = false;
            if (GameClock.Instance != null) GameClock.SetSpeed(instance.speedBefore);
            else Time.timeScale = instance.scaleBefore;
        }

        void OnEnable() => SceneManager.activeSceneChanged += OnSceneChanged;
        void OnDisable() => SceneManager.activeSceneChanged -= OnSceneChanged;

        void OnSceneChanged(Scene from, Scene to)
        {
            if (!IsOpen) return;
            // Ушли со сцены через меню паузы (загрузка, «В главное меню») — пауза снимается, время новой сцены идёт.
            IsOpen = false;
            AudioListener.pause = false;
            Time.timeScale = 1f;
        }

        void LateUpdate()
        {
            var kb = Keyboard.current;
            if (kb == null || !kb.escapeKey.wasPressedThisFrame || EscapeConsumed()) return;
            if (IsOpen)
            {
                if (screen != Screen.Main) screen = Screen.Main;
                else Close();
                SceneNav.ConsumeEscape();
            }
            else if (Allowed)
            {
                Open();
                SceneNav.ConsumeEscape();
            }
        }

        void OnGUI()
        {
            if (!IsOpen) return;
            panels ??= new MenuPanels();
            panels.EnsureStyles();
            GUI.depth = -100;
            panels.Dim();
            bool back = false;
            switch (screen)
            {
                case Screen.Saves:
                    panels.Saves(panels.Frame("Сохранения", 860f, 480f, out back), SaveSystem.CanSave, out bool loaded);
                    if (loaded)
                    {
                        // Скорость времени уже выставило восстановление часов — прежнюю не возвращаем.
                        IsOpen = false;
                        AudioListener.pause = false;
                    }
                    break;
                case Screen.Settings:
                    panels.Settings(panels.Frame("Настройки", 760f, 520f, out back));
                    break;
                case Screen.Practices:
                    panels.Practices(panels.Frame("Практики 1–16", 1100f, 900f, out back), p =>
                    {
                        Close();
                        PracticeCatalog.Show(p);
                    });
                    break;
                default:
                    DrawMain();
                    break;
            }
            if (back) screen = Screen.Main;
        }

        void DrawMain()
        {
            float w = 380f, h = 6 * 54f + 70f;
            var rect = new Rect((UnityEngine.Screen.width - w) * 0.5f, (UnityEngine.Screen.height - h) * 0.5f, w, h);
            GUI.Label(new Rect(rect.x, rect.y, w, 40f), "Пауза", panels.Header);
            float y = rect.y + 56f;
            if (Item(rect.x, ref y, w, "Продолжить")) Close();
            if (Item(rect.x, ref y, w, "Сохранить / Загрузить")) screen = Screen.Saves;
            if (Item(rect.x, ref y, w, "Настройки")) screen = Screen.Settings;
            if (Item(rect.x, ref y, w, "Практики")) screen = Screen.Practices;
            if (Item(rect.x, ref y, w, "Быстрое сохранение (F5)") && SaveSystem.Save(SaveSystem.QuickSlot)) Close();
            if (Item(rect.x, ref y, w, "В главное меню"))
            {
                Close();
                SceneNav.Load(SceneNav.MainMenu);
            }
        }

        bool Item(float x, ref float y, float w, string label)
        {
            bool pressed = GUI.Button(new Rect(x, y, w, 46f), label, panels.Button);
            y += 54f;
            return pressed;
        }
    }
}
