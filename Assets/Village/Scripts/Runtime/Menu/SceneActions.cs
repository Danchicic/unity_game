using System;
using System.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Village.Core;

namespace Village.Menu
{
    /// <summary>
    /// «Загрузить сцену, потом сделать»: загрузка из меню (сохранение, кнопка «Показать» на экране «Практики»).
    /// Действие выполняется через кадр после загрузки — к этому моменту у всех объектов сцены прошли
    /// Awake/OnEnable/Start (часы обнулили день, стадо расставлено по расписанию), и его можно переписать.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class SceneActions : MonoBehaviour
    {
        static SceneActions runner;
        static string pendingScene;
        static Action pending;

        /// <summary>Если сцена уже открыта — действие сразу (через кадр), иначе загрузка и действие после неё.</summary>
        public static void LoadThen(string scene, Action then, bool reloadIfActive = false)
        {
            Ensure();
            if (!reloadIfActive && SceneManager.GetActiveScene().name == scene)
            {
                runner.StartCoroutine(runner.Delayed(then, 1));
                return;
            }
            if (!Application.CanStreamedLevelBeLoaded(scene))
            {
                PhotoMode.Toast($"Сцена «{scene}» не добавлена в сборку (Деревня → Собрать всё)");
                return;
            }
            pendingScene = scene;
            pending = then;
            SceneNav.Load(scene);
        }

        /// <summary>Выполнить через frames кадров (для перелёта камеры после загрузки и т. п.).</summary>
        public static void Later(Action action, int frames = 1)
        {
            Ensure();
            runner.StartCoroutine(runner.Delayed(action, frames));
        }

        static void Ensure()
        {
            if (runner != null) return;
            var go = new GameObject("[SceneActions]");
            DontDestroyOnLoad(go);
            runner = go.AddComponent<SceneActions>();
        }

        void OnEnable() => SceneManager.sceneLoaded += OnLoaded;
        void OnDisable() => SceneManager.sceneLoaded -= OnLoaded;

        void OnLoaded(Scene scene, LoadSceneMode mode)
        {
            if (pending == null || scene.name != pendingScene) return;
            var action = pending;
            pending = null;
            pendingScene = null;
            StartCoroutine(Delayed(action, 1));
        }

        IEnumerator Delayed(Action action, int frames)
        {
            for (int i = 0; i < frames; i++) yield return null;
            try { action?.Invoke(); }
            catch (Exception e) { Debug.LogException(e); }
        }
    }
}
