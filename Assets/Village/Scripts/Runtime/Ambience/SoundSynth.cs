using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Ambience
{
    /// <summary>Звуки, которые синтезирует <see cref="SoundSynth"/>.</summary>
    public enum SynthSound { Birds, Crickets, Wind, Rain, River, Moo, Cluck, Bark, Grunt, Bleat, ThunderNear, ThunderFar }

    /// <summary>
    /// Процедурные звуки окружения (как гудок тепловоза и мотор тракторов): без скачанных файлов и лицензий.
    /// Частота 22 050 Гц, моно. Фоновые петли склеены без щелчка: хвост длиной F отсчётов плавно
    /// переходит в начало (равная мощность: a = cos(πt/2), b = sin(πt/2), a² + b² = 1).
    /// Голоса животных — источник (пила с гармониками до 3 кГц) через полосовые фильтры-форманты
    /// (резонансы глотки: F1 300–800 Гц, F2 900–1800 Гц), как в синтезе речи.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class SoundSynth
    {
        public const int Rate = 22050;
        static readonly Dictionary<int, AudioClip> cache = new();

        /// <summary>Клип звука (variant — вариант одного звука: разная высота и ритм). Синтезируется один раз.</summary>
        public static AudioClip Get(SynthSound sound, int variant = 0)
        {
            int key = (int)sound * 16 + variant;
            if (cache.TryGetValue(key, out var clip) && clip != null) return clip;
            var rnd = new Rng((uint)(key * 7919 + 17));
            float[] data = sound switch
            {
                SynthSound.Birds => Birds(rnd, 9f),
                SynthSound.Crickets => Crickets(rnd, 6f),
                SynthSound.Wind => Wind(rnd, 10f),
                SynthSound.Rain => Rain(rnd, 6f),
                SynthSound.River => River(rnd, 8f),
                SynthSound.Moo => Moo(rnd, variant),
                SynthSound.Cluck => Cluck(rnd, variant),
                SynthSound.Bark => Bark(rnd, variant),
                SynthSound.Grunt => Grunt(rnd),
                SynthSound.Bleat => Bleat(rnd, variant),
                SynthSound.ThunderNear => Thunder(rnd, true),
                _ => Thunder(rnd, false),
            };
            Normalize(data, 0.85f);
            clip = AudioClip.Create($"Synth_{sound}_{variant}", data.Length, 1, Rate, false);
            clip.SetData(data, 0);
            clip.hideFlags = HideFlags.DontSave;
            cache[key] = clip;
            return clip;
        }

        public static bool IsLoop(SynthSound s) => s <= SynthSound.River;

        // ---------- Фоновые петли ----------

        /// <summary>Птицы: свисты с глиссандо 2–5 кГц и трели (частотная модуляция 20–30 Гц), между ними паузы.</summary>
        static float[] Birds(Rng r, float seconds)
        {
            int n = (int)(seconds * Rate);
            var d = new float[n + Fade];
            float t = r.Range(0.1f, 0.6f);
            while (t < seconds)
            {
                int type = r.Int(3);
                float f0 = r.Range(2200f, 4200f), amp = r.Range(0.25f, 1f);
                int notes = type == 2 ? 1 : r.Int(2, 6);
                for (int k = 0; k < notes; k++)
                {
                    float dur = type == 2 ? r.Range(0.5f, 0.9f) : r.Range(0.06f, 0.16f);
                    float glide = type == 0 ? r.Range(-1500f, 1500f) : r.Range(-300f, 300f);
                    int start = (int)(t * Rate), len = (int)(dur * Rate);
                    double phase = 0;
                    for (int i = 0; i < len && start + i < d.Length; i++)
                    {
                        float u = (float)i / len;
                        float f = f0 + glide * u + (type == 2 ? 600f * Mathf.Sin(2f * Mathf.PI * 26f * i / Rate) : 0f);
                        phase += 2 * Mathf.PI * f / Rate;
                        float env = Mathf.Sin(Mathf.PI * u);
                        d[start + i] += amp * env * env * (float)(System.Math.Sin(phase) + 0.15 * System.Math.Sin(2 * phase));
                    }
                    t += dur + r.Range(0.03f, 0.12f);
                }
                t += r.Range(0.25f, 1.4f);
            }
            Echo(d, 0.09f, 0.25f);
            return Loop(d, n);
        }

        /// <summary>Сверчки: несущая 4–5 кГц, «чирк» = 3 импульса по 18 мс, раз в 0,5–0,7 с; три сверчка не в такт.</summary>
        static float[] Crickets(Rng r, float seconds)
        {
            int n = (int)(seconds * Rate);
            var d = new float[n + Fade];
            for (int c = 0; c < 3; c++)
            {
                float carrier = r.Range(4100f, 4900f), period = r.Range(0.5f, 0.7f), amp = r.Range(0.4f, 1f);
                for (float t = r.Range(0f, period); t < seconds; t += period * r.Range(0.95f, 1.05f))
                    for (int p = 0; p < 3; p++)
                    {
                        int start = (int)((t + p * 0.03f) * Rate), len = (int)(0.018f * Rate);
                        for (int i = 0; i < len && start + i < d.Length; i++)
                        {
                            float env = Mathf.Sin(Mathf.PI * i / len);
                            d[start + i] += amp * env * Mathf.Sin(2f * Mathf.PI * carrier * (start + i) / Rate);
                        }
                    }
            }
            return Loop(d, n);
        }

        /// <summary>Ветер: розовый шум через полосовой фильтр, центр гуляет 250–700 Гц, громкость — медленные порывы.</summary>
        static float[] Wind(Rng r, float seconds)
        {
            int n = (int)(seconds * Rate);
            var d = new float[n + Fade];
            var pink = new Pink();
            var band = new Biquad();
            float p1 = r.Range(0f, 6f), p2 = r.Range(0f, 6f);
            for (int i = 0; i < d.Length; i++)
            {
                float t = (float)i / Rate;
                float center = 450f + 220f * Mathf.Sin(0.37f * t + p1) + 80f * Mathf.Sin(1.3f * t + p2);
                if ((i & 31) == 0) band.BandPass(center, 0.9f);
                float gust = 0.55f + 0.3f * Mathf.Sin(0.5f * t + p2) + 0.15f * Mathf.Sin(1.7f * t + p1);
                d[i] = band.Run(pink.Next(ref r)) * gust;
            }
            return Loop(d, n);
        }

        /// <summary>Дождь: шум выше 1 кГц (шорох) + капли — затухающие щелчки 2–6 кГц, ~70 в секунду.</summary>
        static float[] Rain(Rng r, float seconds)
        {
            int n = (int)(seconds * Rate);
            var d = new float[n + Fade];
            var hp = new Biquad();
            hp.HighPass(1000f, 0.7f);
            for (int i = 0; i < d.Length; i++) d[i] = hp.Run(r.Signed()) * 0.35f;
            int drops = (int)(seconds * 70f);
            for (int k = 0; k < drops; k++)
            {
                int start = r.Int(d.Length);
                float f = r.Range(2000f, 6000f), amp = r.Range(0.1f, 0.6f);
                int len = (int)(0.012f * Rate);
                for (int i = 0; i < len && start + i < d.Length; i++)
                    d[start + i] += amp * Mathf.Exp(-i / (0.0025f * Rate)) * Mathf.Sin(2f * Mathf.PI * f * i / Rate);
            }
            return Loop(d, n);
        }

        /// <summary>Река: «коричневый» шум (интеграл белого, низкий гул) + бульканье — короткие синусы с растущей частотой.</summary>
        static float[] River(Rng r, float seconds)
        {
            int n = (int)(seconds * Rate);
            var d = new float[n + Fade];
            float brown = 0f;
            var lp = new Biquad();
            lp.LowPass(900f, 0.7f);
            for (int i = 0; i < d.Length; i++)
            {
                brown = (brown + 0.02f * r.Signed()) * 0.995f;
                d[i] = lp.Run(brown * 3f + 0.15f * r.Signed());
            }
            int bubbles = (int)(seconds * 35f);
            for (int k = 0; k < bubbles; k++)
            {
                int start = r.Int(d.Length);
                float f = r.Range(300f, 900f), amp = r.Range(0.05f, 0.25f), dur = r.Range(0.02f, 0.06f);
                int len = (int)(dur * Rate);
                double phase = 0;
                for (int i = 0; i < len && start + i < d.Length; i++)
                {
                    float u = (float)i / len;
                    phase += 2 * Mathf.PI * f * (1f + 0.8f * u) / Rate;     // пузырёк: частота растёт
                    d[start + i] += amp * Mathf.Sin(Mathf.PI * u) * (float)System.Math.Sin(phase);
                }
            }
            return Loop(d, n);
        }

        // ---------- Голоса ----------

        /// <summary>Мычание: основной тон 105→135→95 Гц, гласная «у→а→у» (F1 300→700→300 Гц), «м» в начале — закрытый рот (НЧ-фильтр).</summary>
        static float[] Moo(Rng r, int variant)
        {
            float dur = 1.4f + 0.4f * variant + r.Range(0f, 0.3f), pitch = 1f - 0.12f * variant;
            int n = (int)(dur * Rate);
            var d = new float[n];
            var f1 = new Biquad(); var f2 = new Biquad(); var lp = new Biquad();
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                float u = (float)i / n;
                float f0 = pitch * (u < 0.35f ? Mathf.Lerp(105f, 135f, u / 0.35f) : Mathf.Lerp(135f, 95f, (u - 0.35f) / 0.65f));
                f0 *= 1f + 0.012f * Mathf.Sin(2f * Mathf.PI * 5f * i / Rate);
                phase += f0 / Rate;
                float open = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.05f, 0.3f, u)) * Mathf.SmoothStep(1f, 0.3f, Mathf.InverseLerp(0.7f, 1f, u));
                if ((i & 63) == 0)
                {
                    f1.BandPass(300f + 400f * open, 2.5f);
                    f2.BandPass(900f + 300f * open, 3f);
                    lp.LowPass(400f + 2600f * open, 0.7f);
                }
                float src = Saw(phase, f0) + 0.08f * r.Signed();
                float s = lp.Run(f1.Run(src) * 1.4f + f2.Run(src) * 0.8f + src * 0.15f);
                d[i] = s * Env(u, 0.12f, 0.3f);
            }
            return d;
        }

        /// <summary>Кудахтанье: 3–5 коротких «ко» (тон 450–600 Гц, форманта 1,5 кГц) и длинное «ко-о» с подъёмом в конце.</summary>
        static float[] Cluck(Rng r, int variant)
        {
            int count = 3 + variant + r.Int(2);
            float total = count * 0.2f + 0.5f;
            var d = new float[(int)(total * Rate)];
            float t = 0.02f;
            for (int k = 0; k <= count; k++)
            {
                bool last = k == count;
                float dur = last ? 0.32f : r.Range(0.07f, 0.11f), f0 = r.Range(450f, 600f);
                Voice(d, t, dur, u => f0 * (last ? 1f + 0.5f * u : 1f - 0.2f * u), 1500f, 700f, 0.25f, r);
                t += dur + r.Range(0.08f, 0.15f);
            }
            return d;
        }

        /// <summary>Лай: два «гав» по 0,2 с — тон 380→250 Гц, много шума, форманты 800/1600 Гц, резкая атака.</summary>
        static float[] Bark(Rng r, int variant)
        {
            float scale = variant == 0 ? 1f : 0.8f;
            var d = new float[(int)(0.9f * Rate)];
            Voice(d, 0.01f, 0.18f, u => scale * Mathf.Lerp(380f, 250f, u), 800f * scale, 1600f, 0.45f, r);
            Voice(d, 0.42f, 0.2f, u => scale * Mathf.Lerp(360f, 240f, u), 800f * scale, 1600f, 0.45f, r);
            return d;
        }

        /// <summary>Хрюканье: низкий тон ~95 Гц с сильным шумом и формантой 500 Гц, 2 «хрю».</summary>
        static float[] Grunt(Rng r)
        {
            var d = new float[(int)(0.8f * Rate)];
            Voice(d, 0.02f, 0.22f, u => 95f - 15f * u, 500f, 1100f, 0.6f, r);
            Voice(d, 0.36f, 0.3f, u => 90f - 20f * u, 480f, 1000f, 0.6f, r);
            return d;
        }

        /// <summary>Блеяние: тон ~300 Гц с дрожанием громкости 7 Гц («бе-е-е»), гласная «э» (600/1800 Гц).</summary>
        static float[] Bleat(Rng r, int variant)
        {
            float dur = 0.8f + 0.2f * variant;
            var d = new float[(int)(dur * Rate) + 400];
            float f = variant == 0 ? 300f : 380f;
            Voice(d, 0.01f, dur, u => f * (1f + 0.04f * Mathf.Sin(2f * Mathf.PI * 7f * u * dur)), 600f, 1800f, 0.12f, r, tremolo: 7f);
            return d;
        }

        /// <summary>
        /// Гром: близкий — треск (ВЧ-шум 0,3 с), затем раскаты; дальний — только раскаты. Раскаты — коричневый шум
        /// ниже 140 Гц с несколькими волнами громкости и экспоненциальным спадом.
        /// </summary>
        static float[] Thunder(Rng r, bool near)
        {
            float dur = near ? 6f : 7.5f;
            int n = (int)(dur * Rate);
            var d = new float[n];
            var lp = new Biquad();
            lp.LowPass(near ? 220f : 140f, 0.7f);
            float brown = 0f;
            var swells = new float[5];
            for (int k = 0; k < swells.Length; k++) swells[k] = r.Range(0.3f, dur * 0.7f);
            float env = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / Rate;
                brown = (brown + 0.05f * r.Signed()) * 0.997f;
                if ((i & 63) == 0)      // огибающая меняется медленно — считаем раз в 64 отсчёта
                {
                    env = Mathf.Exp(-t / (dur * 0.35f)) * Mathf.Clamp01(t / 0.15f);
                    foreach (var s in swells) env += 0.6f * Mathf.Exp(-(t - s) * (t - s) / 0.25f) * Mathf.Exp(-t / dur);
                }
                d[i] = lp.Run(brown * 4f) * env;
                if (near && t < 0.35f) d[i] += r.Signed() * 0.9f * Mathf.Exp(-t / 0.08f);
            }
            return d;
        }

        // ---------- Помощники ----------

        const int Fade = 4410;      // 0,2 с склейки петли

        /// <summary>Склейка петли: последние Fade отсчётов «наплывают» на первые с равной мощностью.</summary>
        static float[] Loop(float[] d, int n)
        {
            var result = new float[n];
            System.Array.Copy(d, result, n);
            for (int i = 0; i < Fade; i++)
            {
                float t = (float)i / Fade;
                result[i] = d[i] * Mathf.Sin(t * Mathf.PI * 0.5f) + d[n + i] * Mathf.Cos(t * Mathf.PI * 0.5f);
            }
            return result;
        }

        /// <summary>Голос: пила с тоном f(u) + шум через две форманты, огибающая атака/спад; tremolo — дрожание громкости, Гц.</summary>
        static void Voice(float[] d, float at, float dur, System.Func<float, float> pitch, float formant1, float formant2, float noise, Rng r, float tremolo = 0f)
        {
            int start = (int)(at * Rate), len = (int)(dur * Rate);
            var a = new Biquad(); var b = new Biquad();
            a.BandPass(formant1, 3f);
            b.BandPass(formant2, 4f);
            double phase = 0;
            for (int i = 0; i < len && start + i < d.Length; i++)
            {
                float u = (float)i / len;
                float f0 = pitch(u);
                phase += f0 / Rate;
                float src = Saw(phase, f0) + noise * r.Signed();
                float trem = tremolo > 0f ? 0.65f + 0.35f * Mathf.Sin(2f * Mathf.PI * tremolo * i / Rate) : 1f;
                d[start + i] += (a.Run(src) * 1.5f + b.Run(src) * 0.7f + src * 0.1f) * Env(u, 0.08f, 0.25f) * trem;
            }
        }

        /// <summary>
        /// Пила без «звона» наложения спектра (PolyBLEP): наивная пила 2t − 1 минус полиномиальная поправка
        /// у скачка, где t — доля периода, dt = f0 / Fs. Одна операция на отсчёт вместо суммы гармоник.
        /// </summary>
        static float Saw(double phase, float f0)
        {
            float t = (float)(phase - System.Math.Floor(phase));
            float dt = f0 / Rate;
            float v = 2f * t - 1f;
            if (t < dt) { float x = t / dt; v -= x + x - x * x - 1f; }
            else if (t > 1f - dt) { float x = (t - 1f) / dt; v -= x * x + x + x + 1f; }
            return v * 0.5f;
        }

        /// <summary>Огибающая: нарастание attack и спад release (доли длительности), sin² по краям.</summary>
        static float Env(float u, float attack, float release)
        {
            float a = u < attack ? Mathf.Sin(0.5f * Mathf.PI * u / attack) : 1f;
            float r = u > 1f - release ? Mathf.Sin(0.5f * Mathf.PI * (1f - u) / release) : 1f;
            return a * a * r * r;
        }

        /// <summary>Простое эхо (гребенчатый фильтр): y[i] += g · y[i − D].</summary>
        static void Echo(float[] d, float delaySeconds, float gain)
        {
            int delay = (int)(delaySeconds * Rate);
            for (int i = delay; i < d.Length; i++) d[i] += gain * d[i - delay];
        }

        static void Normalize(float[] d, float peak)
        {
            float max = 1e-6f;
            foreach (var v in d) max = Mathf.Max(max, Mathf.Abs(v));
            float k = peak / max;
            for (int i = 0; i < d.Length; i++) d[i] *= k;
        }

        /// <summary>Генератор xorshift32: одинаковый звук при каждом запуске, без System.Random в цикле.</summary>
        struct Rng
        {
            uint s;
            public Rng(uint seed) { s = seed == 0 ? 1u : seed; }
            uint Next() { s ^= s << 13; s ^= s >> 17; s ^= s << 5; return s; }
            public float Value() => (Next() & 0xFFFFFF) / 16777216f;
            public float Signed() => Value() * 2f - 1f;
            public float Range(float a, float b) => a + (b - a) * Value();
            public int Int(int max) => (int)(Value() * max);
            public int Int(int min, int max) => min + Int(max - min);
        }

        /// <summary>Розовый шум (−3 дБ/октаву) по Полу Келлету: сумма трёх затухающих интеграторов белого шума.</summary>
        sealed class Pink
        {
            float b0, b1, b2;
            public float Next(ref Rng r)
            {
                float w = r.Signed();
                b0 = 0.99765f * b0 + w * 0.0990460f;
                b1 = 0.96300f * b1 + w * 0.2965164f;
                b2 = 0.57000f * b2 + w * 1.0526913f;
                return (b0 + b1 + b2 + w * 0.1848f) * 0.25f;
            }
        }

        /// <summary>
        /// Биквадратный фильтр (формулы RBJ): y = (b0 x + b1 x₁ + b2 x₂ − a1 y₁ − a2 y₂) / a0,
        /// ω = 2πf/Fs, α = sin ω / (2Q).
        /// </summary>
        sealed class Biquad
        {
            float b0, b1, b2, a1, a2, x1, x2, y1, y2;

            public void LowPass(float f, float q)
            {
                Coefs(f, q, out float cos, out float alpha);
                Set((1f - cos) / 2f, 1f - cos, (1f - cos) / 2f, 1f + alpha, -2f * cos, 1f - alpha);
            }

            public void HighPass(float f, float q)
            {
                Coefs(f, q, out float cos, out float alpha);
                Set((1f + cos) / 2f, -(1f + cos), (1f + cos) / 2f, 1f + alpha, -2f * cos, 1f - alpha);
            }

            public void BandPass(float f, float q)
            {
                Coefs(f, q, out float cos, out float alpha);
                Set(alpha, 0f, -alpha, 1f + alpha, -2f * cos, 1f - alpha);
            }

            static void Coefs(float f, float q, out float cos, out float alpha)
            {
                float w = 2f * Mathf.PI * Mathf.Clamp(f, 10f, Rate * 0.45f) / Rate;
                cos = Mathf.Cos(w);
                alpha = Mathf.Sin(w) / (2f * q);
            }

            void Set(float nb0, float nb1, float nb2, float a0, float na1, float na2)
            {
                b0 = nb0 / a0; b1 = nb1 / a0; b2 = nb2 / a0; a1 = na1 / a0; a2 = na2 / a0;
            }

            public float Run(float x)
            {
                float y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
                x2 = x1; x1 = x; y2 = y1; y1 = y;
                return y;
            }
        }
    }
}
