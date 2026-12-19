using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Звуки железной дороги, синтезированные процедурно (без аудиофайлов): двухтональный тифон тепловоза
    /// и глухой удар автосцепки. Сигнал — сумма синусоид sin(2π·f·t) с огибающей; насыщение tanh даёт «медный» тембр.
    /// </summary>
    public static class RailSounds
    {
        const int Rate = 22050;

        /// <summary>Тифон: высокий тон ≈ 370 Гц, пауза, низкий ≈ 311 Гц; гармоники 1–5 и лёгкое вибрато 5,5 Гц.</summary>
        public static AudioClip Horn()
        {
            const float duration = 2.7f;
            int n = (int)(duration * Rate);
            var data = new float[n];
            double phase = 0.0;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate;
                float f, env;
                if (t < 1.0f) { f = 370f; env = Envelope(t, 0f, 1.0f); }
                else if (t < 1.12f) { f = 311f; env = 0f; }
                else { f = 311f; env = Envelope(t, 1.12f, duration); }
                f *= 1f + 0.004f * Mathf.Sin(2f * Mathf.PI * 5.5f * t);
                phase += 2.0 * System.Math.PI * f / Rate;
                float p = (float)phase;
                float s = Mathf.Sin(p) + 0.6f * Mathf.Sin(2f * p) + 0.4f * Mathf.Sin(3f * p) + 0.25f * Mathf.Sin(4f * p) + 0.12f * Mathf.Sin(5f * p);
                data[i] = (float)System.Math.Tanh(1.4f * s * env) * 0.65f;
            }
            return Make("Тифон тепловоза", data);
        }

        /// <summary>«Бух» сцепки: низкий удар 48 Гц с затуханием e^(−t/τ), шумовой щелчок и металлический призвук.</summary>
        public static AudioClip Clunk()
        {
            const float duration = 0.5f;
            int n = (int)(duration * Rate);
            var data = new float[n];
            var random = new System.Random(11);
            float lp = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate;
                float noise = (float)(random.NextDouble() * 2.0 - 1.0);
                lp += 0.22f * (noise - lp);                                     // простой ФНЧ первого порядка
                float s = 0.9f * Mathf.Sin(2f * Mathf.PI * 48f * t) * Mathf.Exp(-t / 0.09f)
                        + 0.7f * lp * Mathf.Exp(-t / 0.03f)
                        + 0.22f * Mathf.Sin(2f * Mathf.PI * 410f * t) * Mathf.Exp(-t / 0.12f)
                        + 0.1f * Mathf.Sin(2f * Mathf.PI * 1130f * t) * Mathf.Exp(-t / 0.07f);
                data[i] = Mathf.Clamp(s * Mathf.Min(1f, t / 0.002f), -1f, 1f) * 0.8f;
            }
            return Make("Удар сцепки", data);
        }

        static float Envelope(float t, float a, float b) => Mathf.Clamp01((t - a) / 0.06f) * Mathf.Clamp01((b - t) / 0.15f);

        static AudioClip Make(string name, float[] data)
        {
            var clip = AudioClip.Create(name, data.Length, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
