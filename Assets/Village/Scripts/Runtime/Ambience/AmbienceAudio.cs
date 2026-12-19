using Unity.Profiling;
using UnityEngine;
using Village.Life;

namespace Village.Ambience
{
    /// <summary>
    /// Фоновые слои звука деревни по времени суток, погоде и месту:
    /// <list type="bullet">
    /// <item>птицы — утренний хор 4:30–9:00 (громче всего), днём тише, к ночи смолкают;</item>
    /// <item>сверчки — с вечера до рассвета;</item>
    /// <item>ветер — громкость ∝ скорости ветра (Wind.Speed, усиливается в непогоду) и высоте камеры;</item>
    /// <item>дождь — ∝ силе дождя (Weather.Rain), под ним птицы и сверчки затихают;</item>
    /// <item>река — 3D-источники вдоль русла (точки ставит AmbienceBuilder), слышны в пределах ~70 м.</item>
    /// </list>
    /// Громкости не прыгают: v += (v* − v)·(1 − e^(−Δt/τ)), τ ≈ 1,5 с. Высоко над деревней (обзор) птиц и
    /// сверчков почти не слышно, ветра — больше. В горнице (InteriorLink.PlayerInside) улица глуше:
    /// громкость ×0,35 и фильтр низких частот 22 кГц → 900 Гц — как сквозь бревенчатую стену.
    /// </summary>
    public sealed class AmbienceAudio : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Ambience.Audio");

        public Vector3[] riverPoints = new Vector3[0];
        public float riverRadius = 70f;
        [Range(0f, 1f)] public float bedVolume = 0.7f;

        [System.NonSerialized] AudioSource birds, crickets, wind, rain;
        [System.NonSerialized] AudioLowPassFilter[] walls;
        [System.NonSerialized] float indoor;
        Camera cam;

        void Awake()
        {
            birds = Bed("Птицы", SynthSound.Birds, 20);
            crickets = Bed("Сверчки", SynthSound.Crickets, 22);
            wind = Bed("Ветер", SynthSound.Wind, 15);
            rain = Bed("Дождь", SynthSound.Rain, 12);
            walls = new[] { Wall(birds), Wall(crickets), Wall(wind), Wall(rain) };
            for (int i = 0; i < riverPoints.Length; i++)
            {
                var source = Source($"Река {i + 1}", SynthSound.River, 1f, 60);
                source.transform.position = riverPoints[i];
                source.rolloffMode = AudioRolloffMode.Linear;
                source.minDistance = 6f;
                source.maxDistance = riverRadius;
                source.volume = 0.55f;
                source.Play();
            }
        }

        /// <summary>Фильтр «стены» на фоновом слое: снаружи открыт (22 кГц), в горнице — 900 Гц.</summary>
        static AudioLowPassFilter Wall(AudioSource source)
        {
            var f = source.gameObject.AddComponent<AudioLowPassFilter>();
            f.cutoffFrequency = 22000f;
            return f;
        }

        AudioSource Bed(string name, SynthSound sound, int priority)
        {
            var source = Source(name, sound, 0f, priority);
            source.volume = 0f;
            source.Play();
            return source;
        }

        AudioSource Source(string name, SynthSound sound, float spatial, int priority)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var source = VillageAudio.Configure(go.AddComponent<AudioSource>(), AudioBus.Ambience, spatial, priority);
            source.clip = SoundSynth.Get(sound);
            source.loop = true;
            source.timeSamples = Random.Range(0, source.clip.samples);      // разные фазы петель — без «эха» одинаковых слоёв
            return source;
        }

        void Update()
        {
            using (Marker.Auto())
            {
                if (cam == null) cam = Camera.main;
                float hour = GameClock.Instance != null ? GameClock.Hour : 12f;
                float rainAmount = Weather.Instance != null ? Weather.Instance.Rain : 0f;
                float altitude = 0f;
                if (cam != null)
                {
                    var terrain = Terrain.activeTerrain;
                    float ground = terrain != null ? terrain.SampleHeight(cam.transform.position) + terrain.transform.position.y : 0f;
                    altitude = Mathf.InverseLerp(15f, 120f, cam.transform.position.y - ground);
                }
                float near = 1f - 0.65f * altitude;

                float birdsT = BirdCurve(hour) * (1f - 0.85f * rainAmount) * near;
                float cricketsT = CricketCurve(hour) * (1f - rainAmount) * near;
                float windT = (0.12f + 0.88f * Mathf.InverseLerp(1.5f, 14f, Wind.Speed)) * (0.7f + 0.5f * altitude);
                float rainT = rainAmount * (1f - 0.3f * altitude);

                float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime / 1.5f);
                // В горнице улица за стеной: тише и глуше (переход ~0,3 с — под шторку портала).
                float indoorK = 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.3f);
                indoor = Mathf.Lerp(indoor, Village.Interior.InteriorLink.PlayerInside ? 1f : 0f, indoorK);
                float outside = Mathf.Lerp(1f, 0.35f, indoor);
                float cutoff = Mathf.Lerp(22000f, 900f, Mathf.Sqrt(indoor));
                for (int i = 0; i < walls.Length; i++) walls[i].cutoffFrequency = cutoff;
                Fade(birds, birdsT * 0.8f * outside, k);
                Fade(crickets, cricketsT * 0.6f * outside, k);
                Fade(wind, windT * 0.7f * outside, k);
                Fade(rain, rainT * outside, k);
                wind.pitch = Mathf.Lerp(0.85f, 1.25f, Mathf.InverseLerp(2f, 14f, Wind.Speed));
            }
        }

        void Fade(AudioSource s, float target, float k) => s.volume = Mathf.Lerp(s.volume, target * bedVolume, k);

        /// <summary>Птицы: рассветный хор (пик 5–8 ч), днём 0,5, вечером 0,4, ночью тишина.</summary>
        static float BirdCurve(float h)
        {
            if (h < 4f || h >= 21.5f) return 0f;
            if (h < 5f) return h - 4f;
            if (h < 8.5f) return 1f;
            if (h < 10f) return Mathf.Lerp(1f, 0.5f, (h - 8.5f) / 1.5f);
            if (h < 18f) return 0.5f;
            if (h < 20.5f) return 0.45f;
            return Mathf.Lerp(0.45f, 0f, h - 20.5f);
        }

        /// <summary>Сверчки: с 19:30 нарастают, ночью полная громкость, к 5:00 смолкают.</summary>
        static float CricketCurve(float h)
        {
            if (h >= 21f || h < 4f) return 1f;
            if (h >= 19.5f) return (h - 19.5f) / 1.5f;
            if (h < 5f) return 5f - h;
            return 0f;
        }
    }
}
