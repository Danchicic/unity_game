using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace Village.Core
{
    /// <summary>Esc из любой сцены возвращает в главное меню, если клавишу не забрал кто-то раньше (например, выход из прямого управления).</summary>
    [AutoStaticsCleanup]
    public sealed partial class SceneNav : MonoBehaviour
    {
        public const string MainMenu = "MainMenu";
        public const string Lab = "00_Lab";
        public const string Village = "01_Village";
        /// <summary>Горница (практики 8–11): из деревни догружается аддитивно, можно открыть и отдельно.</summary>
        public const string House = "02_House";

        static int consumedFrame = -1;
        static SceneNav instance;

        /// <summary>Отметить, что Esc в этом кадре уже обработан.</summary>
        public static void ConsumeEscape() => consumedFrame = Time.frameCount;

        /// <summary>Esc в этом кадре уже забрал кто-то раньше (выход из машины, из прямого управления, закрытие меню).</summary>
        public static bool EscapeConsumed => consumedFrame == Time.frameCount;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (instance != null) return;
            var go = new GameObject("[SceneNav]");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<SceneNav>();
        }

        public static void Load(string scene) => SceneManager.LoadScene(scene);

        void LateUpdate()
        {
            var kb = Keyboard.current;
            if (kb == null || !kb.escapeKey.wasPressedThisFrame || consumedFrame == Time.frameCount) return;
            if (SceneManager.GetActiveScene().name != MainMenu && Application.CanStreamedLevelBeLoaded(MainMenu))
                Load(MainMenu);
        }
    }
}
