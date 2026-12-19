using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;

namespace Village.Core
{
    /// <summary>
    /// Контракт сохранений: система, которой есть что сохранить, реализует ISaveable и регистрируется в
    /// SaveRegistry (OnEnable/OnDisable). Сохранение/загрузку файла делает SaveSystem (агент «Полировка»):
    /// собирает Capture() всех зарегистрированных по ключу и при загрузке вызывает Restore(json) у того же ключа.
    /// </summary>
    public interface ISaveable
    {
        /// <summary>Уникальный стабильный ключ, например "clock", "field:north", "construction".</summary>
        string SaveKey { get; }
        /// <summary>Состояние в JSON (JsonUtility.ToJson от сериализуемого struct/class).</summary>
        string Capture();
        void Restore(string json);
    }

    [AutoStaticsCleanup]
    public static partial class SaveRegistry
    {
        static readonly List<ISaveable> items = new();
        public static IReadOnlyList<ISaveable> All => items;
        public static void Register(ISaveable s) { if (!items.Contains(s)) items.Add(s); }
        public static void Unregister(ISaveable s) => items.Remove(s);
    }
}
