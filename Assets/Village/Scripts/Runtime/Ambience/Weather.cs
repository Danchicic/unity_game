using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Core;
using Village.Life;

namespace Village.Ambience
{
    public enum WeatherKind { Clear, Cloudy, Rain, Storm, Fog }

    /// <summary>
    /// Погода деревни: ясно → облачно → дождь / гроза, утренний туман. Каждая погода держится 2–7 игровых часов,
    /// следующая выбирается случайно с учётом времени суток (туман — только на рассвете). Параметры не
    /// переключаются скачком, а плавно идут к целевым: x += clamp(x* − x, ±v·Δt) — переход ~40 игровых минут.
    /// <list type="bullet">
    /// <item>облачность c гасит солнце (I = I₀·(1 − 0,75c)) и тени, небо и туман сереют (через <see cref="GameClock.Overcast"/>);</item>
    /// <item>дождь — одна система частиц вокруг камеры (а не на весь мир), капли сносит ветер;</item>
    /// <item>мокрые поверхности: у общих материалов растёт гладкость и темнеет цвет (снимок и откат при выходе),
    /// плюс глобальный параметр шейдеров _VillageWetness; лужи растут медленнее и высыхают дольше;</item>
    /// <item>туман — RenderSettings (линейный, ближе в тумане и дожде);</item>
    /// <item>ветер усиливается в непогоду (<see cref="Wind.WeatherFactor"/>) — его видят колдун, Ан-2, звук;</item>
    /// <item>гроза: вспышка молнии сразу, гром — с задержкой t = d / 343 м/с (d — расстояние до удара).</item>
    /// </list>
    /// Демо и двойник: <c>Weather.Instance.Set(WeatherKind.Rain)</c>.
    /// </summary>
    [AutoStaticsCleanup]
    [DefaultExecutionOrder(-40)]
    public sealed partial class Weather : MonoBehaviour, ISaveable, Saving.IRestoreOrder
    {
        static readonly ProfilerMarker Marker = new("Ambience.Weather");
        static readonly int WetnessId = Shader.PropertyToID("_VillageWetness");
        static readonly int RainId = Shader.PropertyToID("_VillageRain");
        static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        public const float SpeedOfSound = 343f;

        public static Weather Instance { get; private set; }
        /// <summary>Текущая погода (Clear вне деревни) — для HUD, двойника, других систем.</summary>
        public static WeatherKind Current => Instance != null ? Instance.kind : WeatherKind.Clear;
        /// <summary>Мокрость 0–1 (скользкая пашня, звук шагов и т. п.).</summary>
        public static float Wetness => Instance != null ? Instance.wet : 0f;

        [Header("Расписание")]
        public bool randomWeather = true;
        public WeatherKind startKind = WeatherKind.Clear;
        public Vector2 holdHours = new(2f, 7f);
        [Tooltip("За сколько игровых часов параметры доходят до новой погоды.")]
        public float transitionHours = 0.66f;
        public int seed = 2026;

        [Header("Сцена (заполняет AmbienceBuilder)")]
        public ParticleSystem rain;
        public float maxRainRate = 5000f;
        public Light lightning;
        public Transform[] puddles;
        [Tooltip("Общие материалы, которые блестят под дождём (снимок и откат при выходе).")]
        public Material[] wetMaterials;
        public TerrainLayer[] wetTerrainLayers;
        public AudioSource thunderSource;

        [Header("Туман (линейный): ясно / туман")]
        public Vector2 clearFog = new(260f, 720f);
        public Vector2 denseFog = new(12f, 150f);

        WeatherKind kind;
        double holdUntil;
        float overcast, rainAmount, fogAmount, windFactor = 1f, wet, puddle;
        float appliedWet = -1f, appliedPuddle = -1f;
        float nextStrike;
        System.Random random;
        Camera cam;
        readonly List<(float at, float volume, bool near)> pendingThunder = new();
        float flashTime = -1f, flashPower;

        // Снимок общих ассетов: в редакторе изменения материалов в Play Mode иначе остались бы в файлах.
        float[] baseSmoothness, layerSmoothness;
        Vector4[] baseColor;   // для мокрого затемнения в игре
        // Копии общих материалов на момент старта: откат при выходе — CopyPropertiesFromMaterial (бит в бит).
        // SetVector/SetColor цветового свойства в Linear-пространстве не идемпотентны (пересчёт гамма ↔ линейный
        // теряет ~1e-7 за цикл) — после каждого Play Mode ассеты на диске «дрейфовали».
        [System.NonSerialized] Material[] originals;
        bool[] hasSmoothness, hasColor;
        bool fogWas;
        FogMode fogModeWas;
        float fogStartWas, fogEndWas;
        bool restored;

        public WeatherKind Kind => kind;
        public float Overcast => overcast;
        public float Rain => rainAmount;
        public float Fog => fogAmount;

        // ---------- Публичный API ----------

        /// <summary>Сменить погоду (демо, двойник, F6). instant — без плавного перехода. Держится 3 игровых часа.</summary>
        public void Set(WeatherKind next, bool instant = false)
        {
            kind = next;
            holdUntil = GameClock.TotalHours + 3.0;
            if (instant) SnapToTargets();
            if (next == WeatherKind.Storm) nextStrike = Time.time + 2f;
        }

        /// <summary>Следующая погода по кругу (клавиша F6).</summary>
        public void Cycle() => Set((WeatherKind)(((int)kind + 1) % 5));

        public static string Name(WeatherKind k) => k switch
        {
            WeatherKind.Cloudy => "облачно",
            WeatherKind.Rain => "дождь",
            WeatherKind.Storm => "гроза",
            WeatherKind.Fog => "туман",
            _ => "ясно",
        };

        /// <summary>Строка для HUD: «дождь, ветер 6 м/с, мокро».</summary>
        public static string Describe()
        {
            string text = Name(Current) + $", ветер {Wind.Speed:0} м/с";
            if (Wetness > 0.35f) text += ", мокро";
            return text;
        }

        // ---------- Жизненный цикл ----------

        void Awake()
        {
            Instance = this;
            random = new System.Random(seed);
            kind = startKind;
            Snapshot();
            SnapToTargets();
            if (lightning != null) lightning.enabled = false;
            if (thunderSource != null) VillageAudio.Configure(thunderSource, AudioBus.Ambience, 0f, 40);
            Application.quitting += RestoreAssets;
        }

        // Срок первой погоды — в Start: к нему GameClock.Awake уже выставил время старта (статическое время
        // могло остаться от прошлого захода в деревню).
        void Start()
        {
            if (holdUntil <= 0.0) holdUntil = GameClock.TotalHours + Range(holdHours.x, holdHours.y);
        }

        void OnEnable() => SaveRegistry.Register(this);
        void OnDisable() => SaveRegistry.Unregister(this);

        void OnDestroy()
        {
            Application.quitting -= RestoreAssets;
            RestoreAssets();
            GameClock.Overcast = 0f;
            Wind.WeatherFactor = 1f;
            Shader.SetGlobalFloat(WetnessId, 0f);
            Shader.SetGlobalFloat(RainId, 0f);
            if (Instance == this) Instance = null;
        }

        void Update()
        {
            using (Marker.Auto())
            {
                if (randomWeather && GameClock.TotalHours >= holdUntil) PickNext();
                float dtHours = GameClock.Instance != null ? GameClock.DeltaHours : Time.deltaTime / 60f;
                Approach(dtHours);
                Apply();
                Lightning();
            }
        }

        void LateUpdate()
        {
            if (rain == null) return;
            if (cam == null) cam = Camera.main;
            if (cam == null) return;
            // Частицы живут в мировых координатах, а «облако» эмиттера едет над камерой (чуть вперёд по взгляду):
            // капли падают ~1 с, поэтому вокруг камеры всегда есть дождь, а на всю карту — нет.
            Vector3 forward = cam.transform.forward;
            forward.y = 0f;
            rain.transform.position = cam.transform.position + forward.normalized * 8f + Vector3.up * 14f;
        }

        // ---------- Выбор погоды ----------

        /// <summary>
        /// Цепь Маркова по погоде: вероятности перехода зависят от текущей погоды; туман возможен только
        /// с 3 до 8 утра, гроза — только днём после облачности или дождя.
        /// </summary>
        void PickNext()
        {
            float h = GameClock.Hour;
            bool dawn = h >= 3f && h < 8f;
            double roll = random.NextDouble();
            WeatherKind next = kind switch
            {
                WeatherKind.Clear => dawn && roll < 0.35 ? WeatherKind.Fog : roll < 0.75 ? WeatherKind.Clear : WeatherKind.Cloudy,
                WeatherKind.Cloudy => roll < 0.35 ? WeatherKind.Clear : roll < 0.65 ? WeatherKind.Cloudy : roll < 0.9 || h < 11f || h > 20f ? WeatherKind.Rain : WeatherKind.Storm,
                WeatherKind.Rain => roll < 0.55 ? WeatherKind.Cloudy : roll < 0.85 ? WeatherKind.Rain : WeatherKind.Clear,
                WeatherKind.Storm => roll < 0.7 ? WeatherKind.Rain : WeatherKind.Cloudy,
                _ => WeatherKind.Clear,                                     // туман рассеивается к утру
            };
            kind = next;
            float hold = Range(holdHours.x, holdHours.y);
            if (kind == WeatherKind.Fog) hold = Mathf.Max(1f, 8.5f - h);
            if (kind == WeatherKind.Storm) hold = Mathf.Min(hold, 2f);
            holdUntil = GameClock.TotalHours + hold;
            if (kind == WeatherKind.Storm) nextStrike = Time.time + 5f;
        }

        float Range(float a, float b) => a + (b - a) * (float)random.NextDouble();

        static void Targets(WeatherKind k, out float overcast, out float rain, out float fog, out float wind)
        {
            switch (k)
            {
                case WeatherKind.Cloudy: overcast = 0.6f; rain = 0f; fog = 0.12f; wind = 1.2f; break;
                case WeatherKind.Rain: overcast = 0.85f; rain = 0.6f; fog = 0.35f; wind = 1.5f; break;
                case WeatherKind.Storm: overcast = 1f; rain = 1f; fog = 0.45f; wind = 2.4f; break;
                case WeatherKind.Fog: overcast = 0.45f; rain = 0f; fog = 1f; wind = 0.4f; break;
                default: overcast = 0f; rain = 0f; fog = 0f; wind = 1f; break;
            }
        }

        void SnapToTargets()
        {
            Targets(kind, out overcast, out rainAmount, out fogAmount, out windFactor);
            wet = puddle = rainAmount > 0f ? rainAmount : 0f;
        }

        /// <summary>Плавное приближение к целям; мокрость растёт за ~20 мин дождя, сохнет ~2 ч (лужи — 3 ч).</summary>
        void Approach(float dtHours)
        {
            Targets(kind, out float tOver, out float tRain, out float tFog, out float tWind);
            float step = dtHours / Mathf.Max(0.05f, transitionHours);
            overcast = Mathf.MoveTowards(overcast, tOver, step);
            rainAmount = Mathf.MoveTowards(rainAmount, tRain, step * 1.5f);
            fogAmount = Mathf.MoveTowards(fogAmount, tFog, step);
            windFactor = Mathf.MoveTowards(windFactor, tWind, step * 2f);
            if (rainAmount > 0.05f)
            {
                wet = Mathf.MoveTowards(wet, 1f, dtHours * 3f * rainAmount);
                puddle = Mathf.MoveTowards(puddle, rainAmount, dtHours * 1f);
            }
            else
            {
                float sun = 1f - overcast;
                wet = Mathf.MoveTowards(wet, 0f, dtHours * (0.3f + 0.5f * sun));
                puddle = Mathf.MoveTowards(puddle, 0f, dtHours * (0.2f + 0.3f * sun));
            }
        }

        // ---------- Применение ----------

        void Apply()
        {
            GameClock.Overcast = overcast;
            Wind.WeatherFactor = windFactor;
            Shader.SetGlobalFloat(RainId, rainAmount);

            if (rain != null)
            {
                var emission = rain.emission;
                // Пресет качества: на «Низком» капель вдвое меньше.
                float quality = Mathf.Lerp(0.5f, 1f, QualitySettings.GetQualityLevel() / Mathf.Max(1f, QualitySettings.count - 1));
                // В горнице (камера у комнаты за картой) капли не идут: эмиттер едет над камерой и иначе
                // лил бы сквозь крышу; уже летящие капли убираем.
                bool indoors = Village.Interior.InteriorLink.PlayerInside;
                emission.rateOverTime = indoors ? 0f : rainAmount * maxRainRate * quality;
                if (indoors && rain.particleCount > 0) rain.Clear(true);
                var velocity = rain.velocityOverLifetime;
                Vector3 drift = Wind.Velocity * 0.5f;
                velocity.x = drift.x;
                velocity.z = drift.z;
                if (rainAmount > 0.01f && !rain.isPlaying) rain.Play();
                else if (rainAmount <= 0.01f && rain.isPlaying) rain.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }

            if (RenderSettings.fogMode == FogMode.Linear)
            {
                float f = Mathf.SmoothStep(0f, 1f, fogAmount);
                RenderSettings.fogStartDistance = Mathf.Lerp(clearFog.x, denseFog.x, f);
                RenderSettings.fogEndDistance = Mathf.Lerp(clearFog.y, denseFog.y, f);
            }

            if (Mathf.Abs(wet - appliedWet) > 0.01f) ApplyWetness();
            if (Mathf.Abs(puddle - appliedPuddle) > 0.01f) ApplyPuddles();
        }

        /// <summary>Мокрая поверхность: гладкость s = lerp(s₀, max(s₀, 0,8), w), цвет темнеет до 75 % (вода в порах).</summary>
        void ApplyWetness()
        {
            appliedWet = wet;
            Shader.SetGlobalFloat(WetnessId, wet);
            if (wetMaterials != null)
                for (int i = 0; i < wetMaterials.Length; i++)
                {
                    var m = wetMaterials[i];
                    if (m == null) continue;
                    if (hasSmoothness[i]) m.SetFloat(SmoothnessId, Mathf.Lerp(baseSmoothness[i], Mathf.Max(baseSmoothness[i], 0.8f), wet));
                    if (hasColor[i]) m.SetVector(BaseColorId, Vector4.Lerp(baseColor[i], new Vector4(baseColor[i].x * 0.75f, baseColor[i].y * 0.75f, baseColor[i].z * 0.75f, baseColor[i].w), wet));
                }
            if (wetTerrainLayers != null)
                for (int i = 0; i < wetTerrainLayers.Length; i++)
                    if (wetTerrainLayers[i] != null)
                        wetTerrainLayers[i].smoothness = Mathf.Lerp(layerSmoothness[i], Mathf.Max(layerSmoothness[i], 0.6f), wet);
        }

        /// <summary>Лужи — плоские зеркальные пятна; растут по площади ∝ уровню (масштаб по XZ = √уровня).</summary>
        void ApplyPuddles()
        {
            appliedPuddle = puddle;
            if (puddles == null) return;
            float s = Mathf.Sqrt(Mathf.Clamp01(puddle));
            foreach (var p in puddles)
            {
                if (p == null) continue;
                bool on = s > 0.05f;
                if (p.gameObject.activeSelf != on) p.gameObject.SetActive(on);
                if (on) p.localScale = new Vector3(s, 1f, s);
            }
        }

        /// <summary>
        /// Молния: удар в случайной точке на расстоянии d = 300–3000 м от камеры, раз в 6–25 с (игровых).
        /// Вспышка видна сразу, а гром приходит через t = d / 343 с (реальных — звук не ускоряется с игрой);
        /// яркость и громкость ∝ 1 / (1 + d / 800).
        /// </summary>
        void Lightning()
        {
            if (lightning != null && flashTime >= 0f)
            {
                float t = Time.unscaledTime - flashTime;
                // Две короткие вспышки: 0–0,08 с и 0,15–0,3 с.
                float k = t < 0.08f ? 1f : t > 0.15f && t < 0.3f ? 0.7f * (1f - (t - 0.15f) / 0.15f) : 0f;
                lightning.enabled = k > 0f;
                lightning.intensity = 3.5f * flashPower * k;
                if (t > 0.35f) { flashTime = -1f; lightning.enabled = false; }
            }

            for (int i = pendingThunder.Count - 1; i >= 0; i--)
            {
                if (Time.unscaledTime < pendingThunder[i].at) continue;
                if (thunderSource != null)
                    thunderSource.PlayOneShot(SoundSynth.Get(pendingThunder[i].near ? SynthSound.ThunderNear : SynthSound.ThunderFar), pendingThunder[i].volume);
                pendingThunder.RemoveAt(i);
            }

            if (kind != WeatherKind.Storm || rainAmount < 0.6f || Time.timeScale <= 0f || Time.time < nextStrike) return;
            nextStrike = Time.time + Range(6f, 25f);
            float d = Range(300f, 3000f);
            Strike(d);
        }

        /// <summary>Удар молнии на расстоянии d метров: вспышка сейчас, гром через d / 343 с.</summary>
        public void Strike(float distance)
        {
            float k = 1f / (1f + distance / 800f);
            flashTime = Time.unscaledTime;
            flashPower = Mathf.Clamp01(k * 1.6f);
            if (lightning != null) lightning.transform.rotation = Quaternion.Euler(Range(40f, 75f), Range(0f, 360f), 0f);
            pendingThunder.Add((Time.unscaledTime + distance / SpeedOfSound, Mathf.Clamp01(k * 1.5f), distance < 900f));
        }

        // ---------- Снимок и откат общих ассетов ----------

        void Snapshot()
        {
            int n = wetMaterials?.Length ?? 0;
            baseSmoothness = new float[n];
            baseColor = new Vector4[n];
            hasSmoothness = new bool[n];
            hasColor = new bool[n];
            originals = new Material[n];
            for (int i = 0; i < n; i++)
            {
                var m = wetMaterials[i];
                if (m == null) continue;
                originals[i] = new Material(m) { hideFlags = HideFlags.HideAndDontSave };
                hasSmoothness[i] = m.HasProperty(SmoothnessId);
                hasColor[i] = m.HasProperty(BaseColorId);
                if (hasSmoothness[i]) baseSmoothness[i] = m.GetFloat(SmoothnessId);
                if (hasColor[i]) baseColor[i] = m.GetVector(BaseColorId);
            }
            int l = wetTerrainLayers?.Length ?? 0;
            layerSmoothness = new float[l];
            for (int i = 0; i < l; i++) if (wetTerrainLayers[i] != null) layerSmoothness[i] = wetTerrainLayers[i].smoothness;
            fogWas = RenderSettings.fog;
            fogModeWas = RenderSettings.fogMode;
            fogStartWas = RenderSettings.fogStartDistance;
            fogEndWas = RenderSettings.fogEndDistance;
            if (fogModeWas == FogMode.Linear) clearFog = new Vector2(fogStartWas, fogEndWas);    // ясная погода — как собрана сцена
            restored = false;
        }

        void RestoreAssets()
        {
            if (restored) return;
            restored = true;
            for (int i = 0; i < (wetMaterials?.Length ?? 0); i++)
            {
                var m = wetMaterials[i];
                if (m == null) continue;
                if (originals != null && i < originals.Length && originals[i] != null)
                {
                    m.CopyPropertiesFromMaterial(originals[i]);
                    DestroyImmediate(originals[i]);
                    originals[i] = null;
                    continue;
                }
                if (hasSmoothness[i]) m.SetFloat(SmoothnessId, baseSmoothness[i]);
                if (hasColor[i]) m.SetVector(BaseColorId, baseColor[i]);
            }
            for (int i = 0; i < (wetTerrainLayers?.Length ?? 0); i++)
                if (wetTerrainLayers[i] != null) wetTerrainLayers[i].smoothness = layerSmoothness[i];
            RenderSettings.fog = fogWas;
            RenderSettings.fogMode = fogModeWas;
            RenderSettings.fogStartDistance = fogStartWas;
            RenderSettings.fogEndDistance = fogEndWas;
        }

        // ---------- Сохранение ----------

        [System.Serializable]
        struct State
        {
            public int kind;
            public double holdUntil;
            public float overcast, rain, fog, wind, wet, puddle;
            public bool random;
        }

        public string SaveKey => "weather";
        public int RestoreOrder => -50;     // после часов (-100): holdUntil считается от восстановленного времени

        public string Capture() => JsonUtility.ToJson(new State
        {
            kind = (int)kind, holdUntil = holdUntil, overcast = overcast, rain = rainAmount, fog = fogAmount,
            wind = windFactor, wet = wet, puddle = puddle, random = randomWeather,
        });

        public void Restore(string json)
        {
            var s = JsonUtility.FromJson<State>(json);
            kind = (WeatherKind)Mathf.Clamp(s.kind, 0, 4);
            holdUntil = s.holdUntil;
            overcast = s.overcast;
            rainAmount = s.rain;
            fogAmount = s.fog;
            windFactor = s.wind <= 0f ? 1f : s.wind;
            wet = s.wet;
            puddle = s.puddle;
            randomWeather = s.random;
            appliedWet = appliedPuddle = -1f;
            Apply();
        }
    }
}
