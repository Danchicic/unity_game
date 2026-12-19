using System.IO;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Village.EditorTools.World;

namespace Village.EditorTools
{
    /// <summary>
    /// Главное меню (экраны «Практики», «Сохранения», «Настройки», «Титры» — из Assets/Village/CREDITS.md,
    /// музыка меню на шине Music) и порядок сцен в сборке: MainMenu → 00_Lab → 01_Village → остальные.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class MenuSceneBuilder
    {
        public const string ScenePath = "Assets/Village/Scenes/MainMenu.unity";
        public const string CreditsPath = "Assets/Village/CREDITS.md";
        const string MusicPath = "Assets/SourceFiles/SoundFX/Music_Ethereal.ogg";
        static readonly string[] Order = { ScenePath, LabSceneBuilder.ScenePath, VillageBuilder.ScenePath };

        [MenuItem("Деревня/4. Собрать главное меню", priority = 4)]
        public static void Build()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var cam = new GameObject("Main Camera") { tag = "MainCamera" }.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.16f, 0.22f, 0.2f);
            cam.gameObject.AddComponent<AudioListener>();
            AudioMixerFactory.Ensure();
            var menu = new GameObject("Меню").AddComponent<Menu.MainMenu>();
            menu.credits = AssetDatabase.LoadAssetAtPath<TextAsset>(CreditsPath);
            menu.music = PrepareMusic(MusicPath);
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), ScenePath);
            SyncBuildScenes();
        }

        [MenuItem("Деревня/Собрать всё (настройки, меню, лаборатория, горница, деревня)", priority = 20)]
        public static void BuildAll()
        {
            ProjectSetup.Run();
            LabSceneBuilder.Build();
            // Горница раньше деревни: InteriorHook ставит портал по сохранённой сцене 02_House.
            Interior.HouseSceneBuilder.Build();
            VillageBuilder.Build();
            Build();
            EditorSceneManager.OpenScene(VillageBuilder.ScenePath);
        }

        /// <summary>Музыка меню: потоковая загрузка в фоне (не держать распакованный трек в памяти), 2D.</summary>
        static AudioClip PrepareMusic(string path)
        {
            if (AssetImporter.GetAtPath(path) is AudioImporter importer)
            {
                var settings = importer.defaultSampleSettings;
                if (settings.loadType != AudioClipLoadType.Streaming || !importer.loadInBackground)
                {
                    settings.loadType = AudioClipLoadType.Streaming;
                    settings.compressionFormat = AudioCompressionFormat.Vorbis;
                    importer.defaultSampleSettings = settings;
                    importer.loadInBackground = true;
                    importer.SaveAndReimport();
                }
            }
            return AssetDatabase.LoadAssetAtPath<AudioClip>(path);
        }

        public static void SyncBuildScenes()
        {
            // Сначала фиксированный порядок (меню первым), затем остальные сцены папки по имени (02_House, …).
            var extra = Directory.GetFiles(Path.GetDirectoryName(ScenePath)!, "*.unity")
                .Select(f => f.Replace('\\', '/')).Where(f => !Order.Contains(f)).OrderBy(f => f);
            EditorBuildSettings.scenes = Order.Concat(extra).Where(File.Exists).Select(p => new EditorBuildSettingsScene(p, true)).ToArray();
        }
    }
}
