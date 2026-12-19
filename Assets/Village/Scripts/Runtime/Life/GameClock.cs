using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Village.Core;

namespace Village.Life
{
    /// <summary>
    /// Игровое время: сутки — 24 минуты при ×1 (одна игровая минута — одна секунда), скорость 0 / ×1 / ×3 / ×10
    /// через Time.timeScale. Солнце идёт по траектории для 55° с. ш. (высота и азимут из часового угла), ночью
    /// загораются фонари и окна. Ветер медленно меняет направление и силу — по нему встаёт ветроуказатель и
    /// выбирается курс взлёта Ан-2. Облачность от погоды (<see cref="Overcast"/>) гасит солнце и серит небо.
    /// Сохраняет время, запасы фермы и журнал (ключи "clock", "farm", "log").
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class GameClock : MonoBehaviour, ISaveable, Saving.IRestoreOrder
    {
        static readonly ProfilerMarker Marker = new("Life.GameClock");
        public static readonly float[] Speeds = { 0f, 1f, 3f, 10f };

        public static GameClock Instance { get; private set; }
        public static double TotalHours { get; private set; } = 9.5;
        public static float DeltaHours { get; private set; }
        public static int SpeedIndex { get; private set; } = 1;
        public static int Day => (int)(TotalHours / 24.0) + 1;
        public static float Hour => (float)(TotalHours % 24.0);
        public static float SunElevation { get; private set; } = 40f;
        public static bool IsNight => SunElevation < -2f;
        /// <summary>Облачность 0–1 (выставляет погода): солнце I = I₀·(1 − 0,75c), тени слабее, небо и туман серее.</summary>
        public static float Overcast;
        /// <summary>Maximum Allowed Timestep проекта (обычно 1/3 с) — запоминаем, чтобы вернуть при выходе.</summary>
        static float baseMaxDelta = 1f / 3f;

        public static string ClockText => $"{(int)Hour:00}:{(int)(Hour % 1f * 60f):00}";

        [Header("Время")]
        public float startHour = 9.5f;
        public float realMinutesPerDay = 24f;
        [Header("Солнце: средняя полоса, июль")]
        public Light sun;
        public float latitude = 55f;
        public float declination = 20f;
        public float sunIntensity = 1.6f;
        [Header("Ночь")]
        public Light[] nightLights;
        public Material[] windowMaterials;
        public Color windowNightEmission = new(1f, 0.72f, 0.38f);

        static readonly int ExposureId = Shader.PropertyToID("_Exposure");
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        Material skybox;
        Color[] windowOriginal;
        bool[] windowEmissive;      // был ли у материала включён _EMISSION — вернуть как было при выходе
        MaterialGlobalIlluminationFlags[] windowGi;
        Color fogDay;
        float shadowStrength = 0.85f;
        bool lightsOn;
        readonly FarmSave farmSave = new();
        readonly LogSave logSave = new();

        void Awake()
        {
            Instance = this;
            baseMaxDelta = Time.maximumDeltaTime;
            TotalHours = startHour;
            // Повторный вход в деревню из меню — снова день 1: склад, журнал и счётчики приёмки с нуля.
            FarmStock.ResetValues();
            EventLog.Clear();
            LifeStats.ResetValues();
            SetSpeed(1);
            if (RenderSettings.skybox != null)
            {
                skybox = new Material(RenderSettings.skybox);   // копия: общий ассет неба в редакторе не трогаем
                RenderSettings.skybox = skybox;
            }
            RenderSettings.ambientMode = AmbientMode.Trilight;
            fogDay = RenderSettings.fogColor;
            Overcast = 0f;
            if (sun != null) shadowStrength = sun.shadowStrength;
            windowOriginal = new Color[windowMaterials?.Length ?? 0];
            for (int i = 0; i < windowOriginal.Length; i++)
                windowOriginal[i] = windowMaterials[i].GetColor(EmissionId);
            windowEmissive = new bool[windowOriginal.Length];
            windowGi = new MaterialGlobalIlluminationFlags[windowOriginal.Length];
            for (int i = 0; i < windowEmissive.Length; i++)
            {
                windowEmissive[i] = windowMaterials[i].IsKeywordEnabled("_EMISSION");
                windowGi[i] = windowMaterials[i].globalIlluminationFlags;
            }
            Wind.Reset();
            UpdateSky(true);
        }

        void OnEnable()
        {
            SaveRegistry.Register(this);
            SaveRegistry.Register(farmSave);
            SaveRegistry.Register(logSave);
        }

        void OnDisable()
        {
            SaveRegistry.Unregister(this);
            SaveRegistry.Unregister(farmSave);
            SaveRegistry.Unregister(logSave);
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            Overcast = 0f;
            Time.timeScale = 1f;
            Time.maximumDeltaTime = baseMaxDelta;
            for (int i = 0; i < windowOriginal.Length; i++)
                if (windowMaterials[i] != null) SetWindow(i, false);
        }

        /// <summary>
        /// Окна ночью светятся: URP Lit учитывает _EmissionColor только при включённом ключевом слове _EMISSION,
        /// поэтому ночью включаем его, а днём и при выходе возвращаем исходные цвет и ключевое слово
        /// (материал — общий ассет, в редакторе изменения иначе останутся).
        /// </summary>
        void SetWindow(int i, bool night)
        {
            var m = windowMaterials[i];
            m.SetColor(EmissionId, night ? windowNightEmission * 1.4f : windowOriginal[i]);
            if (night || windowEmissive[i]) m.EnableKeyword("_EMISSION");
            else m.DisableKeyword("_EMISSION");
            m.globalIlluminationFlags = night ? MaterialGlobalIlluminationFlags.RealtimeIndirectEmission : windowGi[i];
        }

        public static void SetSpeed(int index)
        {
            SpeedIndex = Mathf.Clamp(index, 0, Speeds.Length - 1);
            Time.timeScale = Speeds[SpeedIndex];
            // Предохранитель от «спирали смерти»: после подвисания кадра Unity даёт dt до maximumDeltaTime·timeScale,
            // и при ×10 это 3,3 с — 166 физических шагов по 0,02 с в одном кадре, следующий кадр ещё дольше и т. д.
            // Делим предел на масштаб: в кадре не больше baseMaxDelta / fixedDeltaTime ≈ 17 шагов, игра лишь
            // ненадолго замедляется.
            Time.maximumDeltaTime = baseMaxDelta / Mathf.Max(1f, Time.timeScale);
        }

        public static void TogglePause() => SetSpeed(SpeedIndex == 0 ? 1 : 0);

        /// <summary>Сколько игровых часов проходит за секунду игрового (масштабированного) времени.</summary>
        public float HoursPerSecond => 24f / (realMinutesPerDay * 60f);

        /// <summary>Игровых минут за кадр.</summary>
        public static float DeltaMinutes => DeltaHours * 60f;

        void Update()
        {
            using (Marker.Auto())
            {
                DeltaHours = Time.deltaTime * HoursPerSecond;
                TotalHours += DeltaHours;
                Wind.Tick(Time.time);
                UpdateSky(false);
            }
        }

        static Color Overcasted(Color c, float cloud, float dim)
        {
            float y = c.grayscale;
            return Color.Lerp(c, new Color(y, y, y) * dim, cloud);
        }

        /// <summary>Проверка окна расписания с переходом через полночь (from 22, to 6).</summary>
        public static bool InWindow(float from, float to)
        {
            float h = Hour;
            return from <= to ? h >= from && h < to : h >= from || h < to;
        }

        void UpdateSky(bool force)
        {
            // Высота и азимут Солнца: sin h = sin φ sin δ + cos φ cos δ cos t, t = 15° · (час − 12).
            float phi = latitude * Mathf.Deg2Rad, delta = declination * Mathf.Deg2Rad;
            float t = (Hour - 12f) * 15f * Mathf.Deg2Rad;
            float sinAlt = Mathf.Sin(phi) * Mathf.Sin(delta) + Mathf.Cos(phi) * Mathf.Cos(delta) * Mathf.Cos(t);
            float alt = Mathf.Asin(Mathf.Clamp(sinAlt, -1f, 1f));
            float cosAz = (Mathf.Sin(delta) - Mathf.Sin(alt) * Mathf.Sin(phi)) / Mathf.Max(1e-4f, Mathf.Cos(alt) * Mathf.Cos(phi));
            float az = Mathf.Acos(Mathf.Clamp(cosAz, -1f, 1f));
            if (t > 0f) az = 2f * Mathf.PI - az;            // после полудня Солнце на западе
            SunElevation = alt * Mathf.Rad2Deg;

            float day = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-6f, 12f, SunElevation));
            float cloud = Mathf.Clamp01(Overcast);
            if (sun != null)
            {
                // Ночью свет даёт «луна» — то же направление, только выше горизонта и очень тускло.
                float shownAlt = Mathf.Max(alt, 8f * Mathf.Deg2Rad);
                var toSun = new Vector3(Mathf.Sin(az) * Mathf.Cos(shownAlt), Mathf.Sin(shownAlt), Mathf.Cos(az) * Mathf.Cos(shownAlt));
                sun.transform.rotation = Quaternion.LookRotation(-toSun);
                float warm = Mathf.InverseLerp(25f, 2f, SunElevation);
                sun.color = Color.Lerp(new Color(1f, 0.95f, 0.88f), new Color(1f, 0.62f, 0.36f), warm);
                sun.intensity = Mathf.Lerp(0.06f, sunIntensity, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-3f, 10f, SunElevation)))
                                * (1f - 0.75f * cloud);
                sun.shadowStrength = shadowStrength * (1f - 0.7f * cloud);
            }
            RenderSettings.ambientSkyColor = Color.Lerp(new Color(0.05f, 0.06f, 0.1f), new Color(0.62f, 0.68f, 0.78f), day);
            RenderSettings.ambientEquatorColor = Color.Lerp(new Color(0.04f, 0.04f, 0.06f), new Color(0.5f, 0.5f, 0.46f), day);
            RenderSettings.ambientGroundColor = Color.Lerp(new Color(0.02f, 0.02f, 0.03f), new Color(0.27f, 0.25f, 0.2f), day);
            RenderSettings.fogColor = Color.Lerp(new Color(0.06f, 0.07f, 0.11f), fogDay, day);
            if (cloud > 0f)
            {
                // Пасмурно: цвета неба и тумана уходят к серому той же яркости (яркость Y = 0,3R + 0,59G + 0,11B), чуть темнее.
                RenderSettings.ambientSkyColor = Overcasted(RenderSettings.ambientSkyColor, cloud, 0.8f);
                RenderSettings.ambientEquatorColor = Overcasted(RenderSettings.ambientEquatorColor, cloud, 0.9f);
                RenderSettings.fogColor = Overcasted(RenderSettings.fogColor, cloud, 0.95f);
            }
            if (skybox != null) skybox.SetFloat(ExposureId, Mathf.Lerp(0.05f, 1f, day) * (1f - 0.45f * cloud));

            bool night = SunElevation < 1f;
            if (night != lightsOn || force)
            {
                lightsOn = night;
                if (nightLights != null)
                    foreach (var l in nightLights) if (l != null) l.enabled = night;
                for (int i = 0; i < windowOriginal.Length; i++)
                    SetWindow(i, night);
            }
        }
    }

    /// <summary>Сохранение часов, запасов и журнала (контракт <see cref="ISaveable"/>).</summary>
    public sealed partial class GameClock
    {
        [System.Serializable]
        struct ClockState
        {
            public double totalHours;
            public int speed;
        }

        public string SaveKey => "clock";
        /// <summary>Часы восстанавливаются первыми: от времени зависят погода, стадо, расписания.</summary>
        public int RestoreOrder => -100;

        public string Capture() => JsonUtility.ToJson(new ClockState { totalHours = TotalHours, speed = SpeedIndex });

        public void Restore(string json)
        {
            var s = JsonUtility.FromJson<ClockState>(json);
            TotalHours = System.Math.Max(0.0, s.totalHours);
            DeltaHours = 0f;
            SetSpeed(s.speed);
            UpdateSky(true);
        }

        [System.Serializable]
        struct FarmState
        {
            public float grain, milk, fuel;
            public int eggs;
        }

        sealed class FarmSave : ISaveable
        {
            public string SaveKey => "farm";
            public string Capture() => JsonUtility.ToJson(new FarmState
            {
                grain = FarmStock.GrainTons, milk = FarmStock.MilkLiters, eggs = FarmStock.Eggs, fuel = FarmStock.FuelLiters,
            });

            public void Restore(string json)
            {
                var s = JsonUtility.FromJson<FarmState>(json);
                FarmStock.GrainTons = s.grain;
                FarmStock.MilkLiters = s.milk;
                FarmStock.Eggs = s.eggs;
                FarmStock.FuelLiters = s.fuel;
            }
        }

        [System.Serializable]
        struct LogLine
        {
            public string time, text;
            public Vector3 point;
        }

        [System.Serializable]
        sealed class LogState
        {
            public List<LogLine> lines = new();
        }

        /// <summary>Журнал: время, текст и точка «Показать» (ссылка на движущийся объект не сохраняется).</summary>
        sealed class LogSave : ISaveable
        {
            public string SaveKey => "log";
            public string Capture()
            {
                var state = new LogState();
                foreach (var e in EventLog.Entries) state.lines.Add(new LogLine { time = e.time, text = e.text, point = e.target != null ? e.target.position : e.point });
                return JsonUtility.ToJson(state);
            }

            public void Restore(string json)
            {
                var state = JsonUtility.FromJson<LogState>(json);
                var entries = new List<EventLog.Entry>();
                if (state?.lines != null)
                    foreach (var l in state.lines) entries.Add(new EventLog.Entry(l.time, l.text, l.point, null));
                EventLog.Replace(entries);
            }
        }
    }

    /// <summary>Ветер деревни: дует с востока-северо-востока, плавно гуляет на ±25° и 2–7 м/с.</summary>
    [AutoStaticsCleanup]
    public static partial class Wind
    {
        /// <summary>Направление, КУДА дует ветер (горизонтальный единичный вектор).</summary>
        public static Vector3 Direction { get; private set; } = Vector3.left;
        public static float Speed { get; private set; } = 4f;
        public static Vector3 Velocity => Direction * Speed;
        /// <summary>Множитель погоды: в дождь ×1,5, в грозу ×2,4, в тумане ×0,4 (выставляет Weather плавно).</summary>
        public static float WeatherFactor = 1f;

        public static void Reset()
        {
            Direction = Vector3.left;
            Speed = 4f;
            WeatherFactor = 1f;
        }

        public static void Tick(float time)
        {
            float angle = 250f + 25f * (Mathf.PerlinNoise(time * 0.01f, 3.1f) * 2f - 1f);
            Direction = Quaternion.Euler(0f, angle, 0f) * Vector3.forward;
            Speed = Mathf.Lerp(2f, 7f, Mathf.PerlinNoise(7.7f, time * 0.02f)) * WeatherFactor;
        }
    }
}
