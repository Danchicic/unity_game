using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>Журнал событий деревни («Поезд прибывает», «Ан-2 взлетает») с точкой, куда перелетает камера по «Показать».</summary>
    [AutoStaticsCleanup]
    public static partial class EventLog
    {
        public readonly struct Entry
        {
            public readonly string time, text;
            public readonly Vector3 point;
            public readonly Transform target;
            public Entry(string time, string text, Vector3 point, Transform target)
            { this.time = time; this.text = text; this.point = point; this.target = target; }
        }

        static readonly List<Entry> entries = new();
        public static IReadOnlyList<Entry> Entries => entries;

        public static void Add(string text, Vector3 point, Transform target = null)
        {
            entries.Add(new Entry(GameClock.ClockText, text, point, target));
            if (entries.Count > 40) entries.RemoveAt(0);
        }

        /// <summary>Новая деревня (повторный вход из меню) — журнал с чистого листа.</summary>
        public static void Clear() => entries.Clear();

        /// <summary>Заменить журнал целиком (загрузка сохранения).</summary>
        public static void Replace(IEnumerable<Entry> saved)
        {
            entries.Clear();
            entries.AddRange(saved);
            while (entries.Count > 40) entries.RemoveAt(0);
        }
    }

    /// <summary>Запасы фермы: зерно на току, молоко в танке, яйца, топливо.</summary>
    [AutoStaticsCleanup]
    public static partial class FarmStock
    {
        public static float GrainTons = 520f;
        public static float MilkLiters;
        public static int Eggs;
        public static float FuelLiters = 1800f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void ResetValues()
        {
            GrainTons = 520f;
            MilkLiters = 0f;
            Eggs = 0;
            FuelLiters = 1800f;
        }
    }

    /// <summary>Счётчики для приёмки этапа «Жизнь»: застревания, «скольжения», активные агенты, точность остановки поезда.</summary>
    [AutoStaticsCleanup]
    public static partial class LifeStats
    {
        public static int StuckEvents, GaveUp, SlideEvents, ActiveAgents, PathMovers, ActionsDone;
        public static float TrainStopError = float.NaN;
        /// <summary>Где было последнее застревание (для оверлея F10 и поиска причины).</summary>
        public static string LastStuck = "";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void ResetValues()
        {
            StuckEvents = GaveUp = SlideEvents = ActiveAgents = PathMovers = ActionsDone = 0;
            TrainStopError = float.NaN;
            LastStuck = "";
        }

        public static string Describe() =>
            $"Жители: агентов {ActiveAgents}, по пути {PathMovers}, действий {ActionsDone}, застреваний {StuckEvents}, отказов {GaveUp}, скольжений {SlideEvents}" +
            (float.IsNaN(TrainStopError) ? "" : $" | поезд: ошибка остановки {TrainStopError * 100f:0.0} см") +
            (LastStuck.Length > 0 ? $"\nПоследнее застревание: {LastStuck}" : "");
    }
}
