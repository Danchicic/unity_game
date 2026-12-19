using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Life;

namespace Village.Ambience
{
    /// <summary>
    /// 3D-голос животного (мычание, кудахтанье, лай, хрюканье, блеяние): короткий клип раз в
    /// [minInterval, maxInterval] игровых секунд, только в окне часов [fromHour, toHour) и только если
    /// слушатель ближе maxDistance — дальние источники не занимают голоса (лимит одновременных — 32).
    /// Громкость с расстоянием падает логарифмически (как в жизни: −6 дБ на каждое удвоение расстояния).
    /// Висит на объекте животного или постройки (ставит AmbienceBuilder), чужие скрипты не меняет.
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(AudioSource))]
    public sealed partial class AmbientEmitter : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Ambience.Emitter");

        public SynthSound sound = SynthSound.Moo;
        public int variants = 2;
        public Vector2 interval = new(12f, 40f);
        [Tooltip("Окно часов, когда звук слышен (from > to — через полночь). 0–24 — всегда.")]
        public float fromHour = 0f, toHour = 24f;
        public float volume = 0.8f;
        [Tooltip("Базовая высота голоса (бык ниже коровы); каждый раз ещё ±8 %.")]
        public float pitch = 1f;
        public float minDistance = 4f, maxDistance = 90f;

        [System.NonSerialized] AudioSource source;
        [System.NonSerialized] AudioClip[] clips;
        float timer;
        static Transform listener;

        void Awake()
        {
            source = VillageAudio.Configure(GetComponent<AudioSource>(), AudioBus.Ambience, 1f, 170);
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = minDistance;
            source.maxDistance = maxDistance;
            clips = new AudioClip[Mathf.Max(1, variants)];
            for (int i = 0; i < clips.Length; i++) clips[i] = SoundSynth.Get(sound, i);
            timer = Random.Range(1f, interval.y);
        }

        void Update()
        {
            using (Marker.Auto())
            {
                timer -= Time.deltaTime;
                if (timer > 0f) return;
                timer = Random.Range(interval.x, interval.y);
                if (!InHours()) return;
                if (listener == null)
                {
                    var l = FindAnyObjectByType<AudioListener>();
                    if (l == null) return;
                    listener = l.transform;
                }
                if ((listener.position - transform.position).sqrMagnitude > maxDistance * maxDistance) return;
                source.pitch = pitch * Random.Range(0.92f, 1.08f);
                source.PlayOneShot(clips[Random.Range(0, clips.Length)], volume);
            }
        }

        bool InHours()
        {
            if (toHour - fromHour >= 24f || GameClock.Instance == null) return true;
            return GameClock.InWindow(fromHour, toHour);
        }
    }
}
