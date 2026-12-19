using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Interior
{
    /// <summary>
    /// Процедурные звуки горницы (без внешних файлов): щелчок выключателя — затухающий шум 30 мс,
    /// скрип двери — пилообразный тон 170–260 Гц с «дрожанием» частоты и огибающей sin(π·t/T).
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class InteriorSounds
    {
        const int Rate = 44100;
        static AudioClip click, creak;

        public static AudioClip Click => click != null ? click : click = Make("Щелчок", 0.035f, (t, rnd) =>
        {
            float env = Mathf.Exp(-t * 160f);
            return ((float)rnd.NextDouble() * 2f - 1f) * env * 0.8f;
        });

        public static AudioClip Creak => creak != null ? creak : creak = Make("Скрип", 0.6f, (t, rnd) =>
        {
            float f = 215f + 45f * Mathf.Sin(t * 9f) + 20f * Mathf.Sin(t * 31f);
            float phase = t * f % 1f;                                  // пила: 0..1
            float env = Mathf.Sin(Mathf.PI * t / 0.6f);
            float noise = ((float)rnd.NextDouble() * 2f - 1f) * 0.15f;
            return (phase * 2f - 1f + noise) * env * 0.25f;
        });

        static AudioClip Make(string name, float seconds, System.Func<float, System.Random, float> wave)
        {
            int n = Mathf.CeilToInt(seconds * Rate);
            var data = new float[n];
            var rnd = new System.Random(name.Length * 7919);
            for (int i = 0; i < n; i++) data[i] = wave(i / (float)Rate, rnd);
            var clip = AudioClip.Create(name, n, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
