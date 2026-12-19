using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Village.EditorTools
{
    /// <summary>
    /// Откат общих ассетов деревни после Play Mode. Погода (мокрые материалы), часы (светящиеся окна, фонари),
    /// светофоры, свет и печь горницы меняют общие материалы и слои террейна прямо в ассетах; компоненты
    /// возвращают значения сами, но часть цветов возвращается с ошибкой округления ~1e-7 (0,55 → 0,549999952),
    /// а ключевые слова — в состоянии на момент выхода; при следующем сохранении проекта ассет переписывается.
    /// Поэтому при выходе в редактор каждый материал, слой и TerrainData из Assets/Village, ставший «грязным»
    /// за время игры, перечитывается с диска бит в бит. Несохранённые правки, сделанные до запуска игры, не трогаются.
    /// </summary>
    [InitializeOnLoad]
    [NoAutoStaticsCleanup]
    static class PlayModeAssetGuard
    {
        const string Root = "Assets/Village";
        const string DirtyBeforeKey = "Village.PlayModeAssetGuard.DirtyBefore";

        static PlayModeAssetGuard() => EditorApplication.playModeStateChanged += OnChanged;

        static string[] Paths() => AssetDatabase.FindAssets("t:Material t:TerrainLayer t:TerrainData", new[] { Root })
            .Select(AssetDatabase.GUIDToAssetPath).Distinct().ToArray();

        static void OnChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode)
            {
                var dirty = Paths().Where(p => AssetDatabase.LoadMainAssetAtPath(p) is { } a && EditorUtility.IsDirty(a));
                SessionState.SetString(DirtyBeforeKey, string.Join("\n", dirty));
            }
            else if (change == PlayModeStateChange.EnteredEditMode)
            {
                int restored = Restore(SessionState.GetString(DirtyBeforeKey, "").Split('\n'));
                if (restored > 0) Debug.Log($"[Village] Play Mode: {restored} общих ассетов (материалы, слои террейна) возвращены к сохранённому состоянию.");
            }
        }

        /// <summary>Перечитать с диска «грязные» ассеты, кроме keep (правки, сделанные до игры). Возвращает число откатов.</summary>
        public static int Restore(string[] keep)
        {
            int count = 0;
            foreach (string path in Paths())
            {
                if (keep.Contains(path)) continue;
                var asset = AssetDatabase.LoadMainAssetAtPath(path);
                if (asset == null || !EditorUtility.IsDirty(asset)) continue;
                var disk = InternalEditorUtility.LoadSerializedFileAndForget(path);
                var source = disk.FirstOrDefault(o => o != null && o.GetType() == asset.GetType());
                if (source != null)
                {
                    EditorUtility.CopySerialized(source, asset);
                    EditorUtility.ClearDirty(asset);
                    count++;
                }
                foreach (var o in disk) if (o != null) Object.DestroyImmediate(o);
            }
            return count;
        }
    }
}
