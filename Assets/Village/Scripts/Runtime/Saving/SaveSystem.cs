using System;
using System.Collections.Generic;
using System.IO;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using Village.CameraRig;
using Village.Core;
using Village.Life;
using Village.Menu;

namespace Village.Saving
{
    /// <summary>
    /// Сохранения: JSON в Application.persistentDataPath/saves/{слот}.json. Слоты «1»–«3» (ручные), «quick»
    /// (F5 — сохранить, F8 — загрузить) и «auto» — автосохранение при смене игровых суток.
    /// Файл собирается из <see cref="SaveRegistry.All"/>: каждая система кладёт свой JSON под своим ключом
    /// (контракт Runtime/Core/SaveRegistry.cs). Загрузка: если файл из другой сцены (или мы в меню) — сначала
    /// загрузка сцены, потом Restore; в той же сцене — Restore сразу. Восстановление по <see cref="IRestoreOrder"/>
    /// (часы раньше всех), ошибка одной системы не мешает остальным. Пишем через временный файл и замену —
    /// сбой посреди записи не портит прошлое сохранение.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class SaveSystem : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Saving.SaveSystem");
        public const string QuickSlot = "quick";
        public const string AutoSlot = "auto";
        public static readonly string[] ManualSlots = { "1", "2", "3" };

        static SaveSystem instance;
        /// <summary>После загрузки сохранения (для систем, которым надо обновить вид).</summary>
        public static event Action Restored;

        int lastDay = -1;
        readonly CameraSave cameraSave = new();

        // Отложенное восстановление: системы, которые появляются позже загрузки сцены (горница 02_House
        // догружается аддитивно и асинхронно), получают свою запись, как только зарегистрируются (до 20 с).
        static SaveFile pendingFile;
        static readonly HashSet<string> pendingKeys = new();
        static float pendingUntil;
        const float PendingSeconds = 20f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (instance != null) return;
            var go = new GameObject("[SaveSystem]");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<SaveSystem>();
        }

        public static string Folder => Path.Combine(Application.persistentDataPath, "saves");
        public static string PathFor(string slot) => Path.Combine(Folder, slot + ".json");

        /// <summary>Можно ли сохраняться здесь: есть кому сохранять (не главное меню и не лаборатория).</summary>
        public static bool CanSave => SceneManager.GetActiveScene().name != SceneNav.MainMenu && SaveRegistry.All.Count > 0;

        public static string SlotName(string slot) => slot switch
        {
            QuickSlot => "Быстрое (F5)",
            AutoSlot => "Автосохранение",
            _ => "Слот " + slot,
        };

        // ---------- Сохранение ----------

        public static bool Save(string slot)
        {
            using (Marker.Auto())
            {
                if (!CanSave)
                {
                    PhotoMode.Toast("Здесь нечего сохранять — откройте деревню");
                    return false;
                }
                var file = Collect();
                try
                {
                    Directory.CreateDirectory(Folder);
                    string path = PathFor(slot), temp = path + ".tmp";
                    File.WriteAllText(temp, SaveFormat.Serialize(file));
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(temp, path);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    PhotoMode.Toast("Не удалось сохранить: " + e.Message);
                    return false;
                }
                PhotoMode.Toast($"Сохранено: {SlotName(slot)} — {file.Title}");
                return true;
            }
        }

        /// <summary>Снимок всех систем сцены (без записи на диск — для проверок и двойника).</summary>
        public static SaveFile Collect()
        {
            var file = new SaveFile
            {
                scene = SceneManager.GetActiveScene().name,
                savedAt = DateTime.Now.ToString("s"),
                day = GameClock.Instance != null ? GameClock.Day : 0,
                hour = GameClock.Instance != null ? GameClock.Hour : 0f,
            };
            var keys = new HashSet<string>();
            foreach (var s in SaveRegistry.All)
            {
                if (s == null || string.IsNullOrEmpty(s.SaveKey)) continue;
                if (!keys.Add(s.SaveKey))
                {
                    Debug.LogWarning($"[Village] Сохранение: ключ «{s.SaveKey}» повторяется, второй пропущен ({s.GetType().Name}).");
                    continue;
                }
                try { file.entries.Add(new SaveEntry { key = s.SaveKey, json = s.Capture() }); }
                catch (Exception e) { Debug.LogException(e); }
            }
            return file;
        }

        // ---------- Загрузка ----------

        public static bool Exists(string slot) => File.Exists(PathFor(slot));

        /// <summary>Заголовок слота для меню: «День 3, 14:20 · 01_Village · 19.12 13:05» или null, если пусто.</summary>
        public static string Describe(string slot)
        {
            if (!Exists(slot)) return null;
            if (!TryRead(slot, out var file, out string error)) return "не читается: " + error;
            string when = DateTime.TryParse(file.savedAt, out var t) ? t.ToString("dd.MM HH:mm") : file.savedAt;
            return $"{file.Title} · {file.scene} · {when}";
        }

        public static bool TryRead(string slot, out SaveFile file, out string error)
        {
            file = null;
            try { return SaveFormat.TryParse(File.ReadAllText(PathFor(slot)), out file, out error); }
            catch (Exception e) { error = e.Message; return false; }
        }

        public static bool Load(string slot)
        {
            if (!TryRead(slot, out var file, out string error))
            {
                PhotoMode.Toast("Не удалось загрузить: " + error);
                return false;
            }
            bool sameScene = SceneManager.GetActiveScene().name == file.scene && SaveRegistry.All.Count > 0;
            if (sameScene) Apply(file);
            else SceneActions.LoadThen(file.scene, () => Apply(file), reloadIfActive: true);
            return true;
        }

        public static void Delete(string slot)
        {
            if (Exists(slot)) File.Delete(PathFor(slot));
        }

        /// <summary>Раздать записи системам (по порядку восстановления). Возвращает число восстановленных.</summary>
        public static int Apply(SaveFile file)
        {
            using (Marker.Auto())
            {
                var list = new List<ISaveable>(SaveRegistry.All);
                list.Sort((a, b) => Order(a).CompareTo(Order(b)));
                int restored = 0;
                var missing = new List<string>();
                var done = new HashSet<string>();
                foreach (var s in list)
                {
                    if (s == null || !done.Add(s.SaveKey)) continue;       // повтор ключа — как и при сохранении, только первый
                    string json = file.Find(s.SaveKey);
                    if (json == null) { missing.Add(s.SaveKey); continue; }
                    try
                    {
                        s.Restore(json);
                        restored++;
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning($"[Village] Сохранение: «{s.SaveKey}» не восстановлено — {e.Message}");
                    }
                }
                if (missing.Count > 0) Debug.Log($"[Village] Сохранение: в файле нет ключей {string.Join(", ", missing)} — их системы остались как есть.");
                // Записи, для которых в сцене ещё нет системы, — ждут её регистрации (см. RestorePending).
                pendingKeys.Clear();
                foreach (var e in file.entries)
                    if (e != null && !string.IsNullOrEmpty(e.key) && !done.Contains(e.key)) pendingKeys.Add(e.key);
                pendingFile = pendingKeys.Count > 0 ? file : null;
                pendingUntil = Time.unscaledTime + PendingSeconds;
                if (instance != null) instance.lastDay = GameClock.Instance != null ? GameClock.Day : -1;
                PhotoMode.Toast($"Загружено: {file.Title}");
                Restored?.Invoke();
                return restored;
            }
        }

        static int Order(ISaveable s) => s is IRestoreOrder o ? o.RestoreOrder : 0;

        // ---------- Автосохранение и клавиши ----------

        void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            SaveRegistry.Unregister(cameraSave);
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            lastDay = -1;
            if (SimsCamera.Main != null) SaveRegistry.Register(cameraSave);
        }

        void OnSceneUnloaded(Scene scene)
        {
            SaveRegistry.Unregister(cameraSave);
            pendingFile = null;          // ушли со сцены — отложенные записи больше не к кому применять
            pendingKeys.Clear();
        }

        void Start()
        {
            if (SimsCamera.Main != null) SaveRegistry.Register(cameraSave);
        }

        /// <summary>Восстановить записи, чьи системы зарегистрировались после загрузки (горница).</summary>
        static void RestorePending()
        {
            if (pendingFile == null) return;
            if (Time.unscaledTime > pendingUntil)
            {
                Debug.Log($"[Village] Сохранение: для ключей {string.Join(", ", pendingKeys)} в сцене нет систем — пропущены.");
                pendingFile = null;
                pendingKeys.Clear();
                return;
            }
            var all = SaveRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var s = all[i];
                if (s == null || !pendingKeys.Remove(s.SaveKey)) continue;
                try
                {
                    s.Restore(pendingFile.Find(s.SaveKey));
                    Debug.Log($"[Village] Сохранение: «{s.SaveKey}» восстановлено после догрузки сцены.");
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[Village] Сохранение: «{s.SaveKey}» не восстановлено — {e.Message}");
                }
            }
            if (pendingKeys.Count == 0) pendingFile = null;
        }

        void Update()
        {
            RestorePending();
            if (GameClock.Instance != null)
            {
                int day = GameClock.Day;
                if (lastDay < 0) lastDay = day;
                else if (day != lastDay)
                {
                    lastDay = day;
                    Save(AutoSlot);
                }
            }

            var kb = Keyboard.current;
            if (kb == null || PauseMenu.IsOpen) return;
            if (kb.f5Key.wasPressedThisFrame && CanSave && SceneManager.GetActiveScene().name != SceneNav.Lab) Save(QuickSlot);
            if (kb.f8Key.wasPressedThisFrame && SceneManager.GetActiveScene().name != SceneNav.MainMenu)
            {
                if (Exists(QuickSlot)) Load(QuickSlot);
                else PhotoMode.Toast("Быстрого сохранения ещё нет (F5)");
            }
        }

        /// <summary>
        /// Камера обзора: точка, на которую смотрит, и расстояние (публичный API SimsCamera — LookAt).
        /// Поворот камеры не восстанавливается (у SimsCamera нет публичного сеттера угла).
        /// </summary>
        sealed class CameraSave : ISaveable
        {
            [Serializable]
            struct State
            {
                public Vector3 focus;
                public float distance;
            }

            public string SaveKey => "camera";

            public string Capture()
            {
                var cam = SimsCamera.Main;
                if (cam == null) return "{}";
                var t = cam.transform;
                float distance = 60f;
                Vector3 focus = t.position + t.forward * distance;
                if (Physics.Raycast(t.position, t.forward, out var hit, 2000f, ~0, QueryTriggerInteraction.Ignore))
                {
                    focus = hit.point;
                    distance = hit.distance;
                }
                return JsonUtility.ToJson(new State { focus = focus, distance = distance });
            }

            public void Restore(string json)
            {
                var s = JsonUtility.FromJson<State>(json);
                if (SimsCamera.Main != null && s.distance > 0f && SimsCamera.Main.FollowTarget == null)
                    SimsCamera.Main.LookAt(s.focus, s.distance);
            }
        }
    }
}
