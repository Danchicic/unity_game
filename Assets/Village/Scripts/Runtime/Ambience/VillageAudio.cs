using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;

namespace Village.Ambience
{
    /// <summary>Шины микшера VillageMixer (Resources): у каждой выставлен параметр громкости «{имя}Volume».</summary>
    public enum AudioBus { Master, Music, Ambience, Effects, UI }

    /// <summary>
    /// Микшер проекта и громкости из настроек. Громкость в интерфейсе — линейная доля v ∈ [0, 1], микшер
    /// принимает децибелы: L = 20·lg v (v = 0,5 → −6 дБ, v = 0,1 → −20 дБ); ниже 0,0001 — тишина (−80 дБ).
    /// Источники звука других систем (поезд, моторы, шаги), у которых не задан выход, раз в 3 с переводятся
    /// на шину Effects — так ползунок «Эффекты» действует на всё, не трогая чужие префабы.
    /// </summary>
    [AutoStaticsCleanup]
    [DefaultExecutionOrder(-200)]
    public sealed partial class VillageAudio : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Ambience.AudioRouting");
        public const string MixerResource = "VillageMixer";
        static readonly string[] Names = { "Master", "Music", "Ambience", "Effects", "UI" };
        static readonly float[] Defaults = { 0.9f, 0.5f, 0.8f, 0.9f, 0.7f };

        static VillageAudio instance;
        static AudioMixer mixer;
        static AudioMixerGroup[] groups;
        static float[] volumes;
        float nextSweep, applyAt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (instance != null) return;
            var go = new GameObject("[VillageAudio]");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<VillageAudio>();
        }

        public static AudioMixer Mixer
        {
            get
            {
                if (mixer == null)
                {
                    groups ??= new AudioMixerGroup[Names.Length];
                    mixer = Resources.Load<AudioMixer>(MixerResource);
                    if (mixer != null)
                        for (int i = 0; i < Names.Length; i++)
                        {
                            var found = mixer.FindMatchingGroups(Names[i]);
                            groups[i] = found != null && found.Length > 0 ? found[0] : null;
                        }
                }
                return mixer;
            }
        }

        /// <summary>Группа микшера для шины (null, если микшер ещё не создан — звук идёт мимо микшера).</summary>
        public static AudioMixerGroup Group(AudioBus bus) => Mixer != null ? groups[(int)bus] : null;

        /// <summary>Громкость шины 0–1 (сохраняется в PlayerPrefs).</summary>
        public static float GetVolume(AudioBus bus)
        {
            int i = (int)bus;
            volumes ??= new[] { -1f, -1f, -1f, -1f, -1f };
            if (volumes[i] < 0f) volumes[i] = PlayerPrefs.GetFloat("village.volume." + Names[i], Defaults[i]);
            return volumes[i];
        }

        public static void SetVolume(AudioBus bus, float value)
        {
            int i = (int)bus;
            GetVolume(bus);
            volumes[i] = Mathf.Clamp01(value);
            PlayerPrefs.SetFloat("village.volume." + Names[i], volumes[i]);
            Apply(bus);
        }

        public static float ToDecibels(float linear) => linear <= 0.0001f ? -80f : 20f * Mathf.Log10(linear);

        static void Apply(AudioBus bus)
        {
            float v = GetVolume(bus);
            if (Mixer != null) Mixer.SetFloat(Names[(int)bus] + "Volume", ToDecibels(v));
            // Без микшера (не собран) общая громкость — хотя бы через слушателя.
            else if (bus == AudioBus.Master) AudioListener.volume = v;
        }

        public static void ApplyAll()
        {
            for (int i = 0; i < Names.Length; i++) Apply((AudioBus)i);
        }

        /// <summary>Настроить источник: шина, 3D/2D, приоритет (0 — важнейший, 256 — первым отключается при нехватке голосов).</summary>
        public static AudioSource Configure(AudioSource source, AudioBus bus, float spatial, int priority)
        {
            source.outputAudioMixerGroup = Group(bus);
            source.spatialBlend = spatial;
            source.priority = priority;
            source.playOnAwake = false;
            source.dopplerLevel = 0f;
            return source;
        }

        void OnEnable() => SceneManager.sceneLoaded += OnSceneLoaded;
        void OnDisable() => SceneManager.sceneLoaded -= OnSceneLoaded;

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            // AudioMixer.SetFloat в момент загрузки иногда не применяется — повторяем через кадр.
            applyAt = Time.unscaledTime + 0.05f;
            nextSweep = Time.unscaledTime + 0.5f;
        }

        void Start()
        {
            ApplyAll();
            applyAt = Time.unscaledTime + 0.1f;
        }

        void Update()
        {
            if (applyAt > 0f && Time.unscaledTime >= applyAt)
            {
                applyAt = 0f;
                ApplyAll();
            }
            if (Time.unscaledTime < nextSweep) return;
            nextSweep = Time.unscaledTime + 3f;
            var effects = Group(AudioBus.Effects);
            if (effects == null) return;
            using (Marker.Auto())
                foreach (var s in FindObjectsByType<AudioSource>())
                    if (s.outputAudioMixerGroup == null) s.outputAudioMixerGroup = effects;
        }
    }
}
