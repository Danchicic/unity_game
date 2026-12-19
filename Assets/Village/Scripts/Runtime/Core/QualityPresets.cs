using UnityEngine;

namespace Village.Core
{
    /// <summary>
    /// Пресеты качества «Низкое / Среднее / Высокое». При первом запуске пресет выбирается по
    /// видеокарте (SystemInfo.graphicsDeviceName и объём видеопамяти), затем берётся из настроек.
    /// </summary>
    public static class QualityPresets
    {
        public const string Low = "Низкое";
        public const string Medium = "Среднее";
        public const string High = "Высокое";
        const string PrefKey = "village.quality";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void ApplyOnStartup()
        {
            string saved = PlayerPrefs.GetString(PrefKey, null);
            string preset = string.IsNullOrEmpty(saved) ? Detect(SystemInfo.graphicsDeviceName, SystemInfo.graphicsMemorySize) : saved;
            if (!Apply(preset))
                Debug.LogWarning($"[Village] Пресет качества «{preset}» не найден в Quality Settings, оставлен текущий.");
        }

        /// <summary>Включает пресет по имени и запоминает выбор. Возвращает false, если такого уровня нет.</summary>
        public static bool Apply(string preset, bool remember = false)
        {
            string[] names = QualitySettings.names;
            for (int i = 0; i < names.Length; i++)
            {
                if (names[i] != preset) continue;
                QualitySettings.SetQualityLevel(i, true);
                if (remember)
                {
                    PlayerPrefs.SetString(PrefKey, preset);
                    PlayerPrefs.Save();
                }
                return true;
            }
            return false;
        }

        public static string Current => QualitySettings.names[QualitySettings.GetQualityLevel()];

        /// <summary>Эвристика по названию видеоядра: встроенная Intel UHD/HD → Низкое, Iris Xe / Vega / Apple → Среднее, дискретная → Высокое.</summary>
        public static string Detect(string deviceName, int videoMemoryMb)
        {
            string gpu = (deviceName ?? string.Empty).ToLowerInvariant();

            if (gpu.Contains("uhd") || gpu.Contains("hd graphics") || gpu.Contains("intel(r) graphics"))
                return Low;
            if (gpu.Contains("iris") || gpu.Contains("vega") || gpu.Contains("radeon(tm) graphics") || gpu.Contains("apple"))
                return Medium;
            if (gpu.Contains("geforce") || gpu.Contains("rtx") || gpu.Contains("gtx") || gpu.Contains("radeon rx") || gpu.Contains("arc"))
                return videoMemoryMb >= 3000 ? High : Medium;

            return videoMemoryMb >= 4000 ? High : Low;
        }
    }
}
