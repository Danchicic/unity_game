using Unity.Scripting.LifecycleManagement;
using Village.Core;

namespace Village.Interior
{
    /// <summary>
    /// Шесть пунктов методичек 8–9 и 10–11 для шпаргалки: отмечаются, когда игрок их показал.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class InteriorProgress
    {
        public enum Step { PortalIn, Furniture, Switch, PortalBack, Doors, FanBlinds }

        public static readonly string[] Titles =
        {
            "Портал в горницу (8–9)",
            "Мебель и предметы: взять, нести, бросить, двигать (8–9)",
            "Выключатель меняет освещение (8–9)",
            "Портал обратно во двор (8–9)",
            "Двери: входная и шкафы; из закрытого шкафа не взять (10–11)",
            "Вентилятор сдувает предметы, жалюзи (10–11)",
        };

        public static readonly string[] Hints =
        {
            "у крыльца дома игрока (двор 10): шагнуть в резную раму или ЛКМ по ней",
            "F — взять / тянуть / положить, ЛКМ — бросить; табурет, кружки, чугунок, стол",
            "у двери в сени, E: выкл → тёплый → холодный → + настольная лампа",
            "E — открыть дверь в сени, шагнуть в портал",
            "E — дверцы шкафа и буфета; F по закрытому — «Сначала откройте»",
            "G — скорость вентилятора (Shift+G — поворот), J — жалюзи",
        };

        static readonly bool[] done = new bool[6];
        static bool fanUsed, blindsUsed;

        public static bool Done(Step s) => done[(int)s];

        public static void Mark(Step s)
        {
            if (done[(int)s]) return;
            done[(int)s] = true;
            int count = 0;
            foreach (bool d in done) if (d) count++;
            PhotoMode.Toast($"Практики 8–11: «{Titles[(int)s]}» — показано ({count}/6)", 3f);
        }

        public static void FanUsed() { fanUsed = true; if (blindsUsed) Mark(Step.FanBlinds); }
        public static void BlindsUsed() { blindsUsed = true; if (fanUsed) Mark(Step.FanBlinds); }
    }
}
