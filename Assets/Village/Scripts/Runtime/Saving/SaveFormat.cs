using System;
using System.Collections.Generic;
using UnityEngine;

namespace Village.Saving
{
    /// <summary>
    /// Необязательное дополнение к <see cref="Core.ISaveable"/>: порядок восстановления (меньше — раньше).
    /// Часы −100 (от времени зависят расписания), погода −50, остальные по умолчанию 0.
    /// </summary>
    public interface IRestoreOrder
    {
        int RestoreOrder { get; }
    }

    /// <summary>Запись одной системы: ключ и её собственный JSON (строкой внутри общего файла).</summary>
    [Serializable]
    public sealed class SaveEntry
    {
        public string key;
        public string json;
    }

    /// <summary>Файл сохранения: заголовок (версия, сцена, игровое время, когда сохранено) и записи систем.</summary>
    [Serializable]
    public sealed class SaveFile
    {
        public int version;
        public string game = SaveFormat.GameId;
        public string scene;
        public string savedAt;          // ISO 8601, местное время
        public int day;
        public float hour;
        public List<SaveEntry> entries = new();

        public string Find(string key)
        {
            foreach (var e in entries) if (e.key == key) return e.json;
            return null;
        }

        public string Title => day > 0 ? $"День {day}, {(int)hour:00}:{(int)(hour % 1f * 60f):00}" : scene;
    }

    /// <summary>
    /// Формат файла сохранения (чистые функции — проверяются без сцены через script eval).
    /// Версия растёт при несовместимом изменении; старые файлы проходят <see cref="Migrate"/> по шагам
    /// v → v + 1, файлы новее текущей версии не читаются (их записала более новая сборка).
    /// </summary>
    public static class SaveFormat
    {
        public const int CurrentVersion = 1;
        public const string GameId = "Village";

        public static string Serialize(SaveFile file, bool pretty = true)
        {
            file.version = CurrentVersion;
            file.game = GameId;
            return JsonUtility.ToJson(file, pretty);
        }

        /// <summary>Разбор с проверками. При ошибке file = null и error — текст для игрока.</summary>
        public static bool TryParse(string text, out SaveFile file, out string error)
        {
            file = null;
            error = null;
            if (string.IsNullOrWhiteSpace(text)) { error = "файл пуст"; return false; }
            SaveFile parsed;
            try { parsed = JsonUtility.FromJson<SaveFile>(text); }
            catch (Exception e) { error = "файл повреждён: " + e.Message; return false; }
            if (parsed == null) { error = "файл повреждён"; return false; }
            if (parsed.game != GameId) { error = "это не сохранение «Деревни»"; return false; }
            if (parsed.version > CurrentVersion) { error = $"сохранение из более новой версии ({parsed.version} > {CurrentVersion})"; return false; }
            if (!Migrate(parsed, out error)) return false;
            parsed.entries ??= new List<SaveEntry>();
            file = parsed;
            return true;
        }

        /// <summary>Пошаговое обновление старых версий. Версия 0 — файл без поля version (черновой формат) — совпадает с 1.</summary>
        public static bool Migrate(SaveFile file, out string error)
        {
            error = null;
            while (file.version < CurrentVersion)
            {
                switch (file.version)
                {
                    case 0:
                        file.version = 1;
                        break;
                    default:
                        error = $"неизвестная версия {file.version}";
                        return false;
                }
            }
            return true;
        }
    }
}
