using Unity.Profiling;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Процедурный звук мотора: секунда PCM-сигнала с основным тоном f₀ и гармониками k·f₀ (амплитуда ~1/k),
    /// «вспышки» цилиндров — амплитудная модуляция с частотой f₀, плюс немного шума. Все частоты кратны
    /// 1 Гц, поэтому секундный клип зацикливается без щелчка. Обороты меняют pitch (частота ∝ оборотам),
    /// нагрузка — громкость. Клип одинаковых параметров общий для всех экземпляров.
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(AudioSource))]
    public sealed partial class EngineSound : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.EngineSound");
        static readonly Dictionary<int, AudioClip> clips = new();

        [Tooltip("Основной тон на холостых, Гц (целое).")]
        public int baseFrequency = 38;
        [Range(1, 12)] public int harmonics = 8;
        [Range(0f, 1f)] public float noise = 0.12f;
        [Range(0f, 1f)] public float firingPulse = 0.5f;
        [Tooltip("pitch на холостых и на максимальных оборотах.")]
        public Vector2 pitchRange = new(0.75f, 1.6f);
        public Vector2 volumeRange = new(0.25f, 0.8f);

        /// <summary>Обороты 0..1 (0 — холостые). Выставляет владелец.</summary>
        public float Rpm01 { get; set; }
        /// <summary>Мотор работает.</summary>
        public bool Running { get; set; }

        AudioSource source;
        float level;

        void Awake()
        {
            source = GetComponent<AudioSource>();
            source.clip = Clip(baseFrequency, harmonics, noise, firingPulse);
            source.loop = true;
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            source.dopplerLevel = 0.6f;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.volume = 0f;
        }

        void Update()
        {
            using var _ = Marker.Auto();
            // Плавный запуск/глушение: уровень догоняет цель с постоянной времени ~0,5 с.
            level = Mathf.MoveTowards(level, Running ? 1f : 0f, Time.deltaTime * 1.5f);
            if (level <= 0f)
            {
                if (source.isPlaying) source.Stop();
                return;
            }
            if (!source.isPlaying) source.Play();
            float rpm = Mathf.Clamp01(Rpm01);
            source.pitch = Mathf.Lerp(pitchRange.x, pitchRange.y, rpm) * Mathf.Lerp(0.5f, 1f, level);
            source.volume = Mathf.Lerp(volumeRange.x, volumeRange.y, rpm) * level;
        }

        static AudioClip Clip(int f0, int harmonics, float noise, float pulse)
        {
            int key = f0 * 10000 + harmonics * 1000 + Mathf.RoundToInt(noise * 30f) * 30 + Mathf.RoundToInt(pulse * 29f);
            if (clips.TryGetValue(key, out var cached) && cached != null) return cached;
            const int rate = 22050;
            var data = new float[rate];
            var rnd = new System.Random(f0 * 31 + harmonics);
            float smoothNoise = 0f, peak = 0f;
            for (int i = 0; i < rate; i++)
            {
                float t = i / (float)rate;
                float s = 0f;
                // Сумма гармоник: Σ sin(2π k f₀ t) / k (пилообразный «тембр» мотора).
                for (int k = 1; k <= harmonics; k++)
                    s += Mathf.Sin(2f * Mathf.PI * k * f0 * t + k * 0.7f) / k;
                // Вспышки в цилиндрах: огибающая (½ + ½ cos 2π f₀ t)^4 поднимает «тук-тук».
                float env = Mathf.Pow(0.5f + 0.5f * Mathf.Cos(2f * Mathf.PI * f0 * t), 4f);
                s *= 1f - pulse + pulse * 2f * env;
                smoothNoise = Mathf.Lerp(smoothNoise, (float)rnd.NextDouble() * 2f - 1f, 0.25f);
                s += smoothNoise * noise * 3f;
                data[i] = s;
                peak = Mathf.Max(peak, Mathf.Abs(s));
            }
            float norm = peak > 0f ? 0.9f / peak : 1f;
            for (int i = 0; i < rate; i++) data[i] *= norm;
            var clip = AudioClip.Create($"Engine_{f0}Hz", rate, 1, rate, false);
            clip.SetData(data, 0);
            clips[key] = clip;
            return clip;
        }
    }
}
