using Unity.Mathematics;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Стайный скот скотного двора и пруда (Jobs + Burst, RenderMeshInstanced):
    /// · овцы — плотной отарой за вожаком в загоне овчарни, на ночь уходят в овчарню;
    /// · свиньи — роются в загоне, толпятся у корыта в часы кормёжки, в жару лежат в грязи, ночью спят кучей;
    /// · лошади — пасутся в леваде, ночью стоят у конюшни;
    /// · гуси — ходят вереницей (каждый идёт за предыдущим) по берегу и в воду; утки плавают по пруду.
    /// Потребности: голод (пастьба/кормёжка), отдых (ночь, полдень), страх (угрозы в задаче стаи).
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class FarmFlocks : FlockSystem
    {
        static readonly ProfilerMarker ThinkMarker = new("Life.Animals.FarmFlocks");
        protected override ProfilerMarker Marker => ThinkMarker;

        public enum Kind { Sheep, Pigs, Horses, Geese, Ducks }

        enum Mode { Day, Rest, HomeOut, HomeIn, Inside, Exit }

        [Tooltip("Поведение для каждого вида (по индексу в species).")]
        public Kind[] kinds = new Kind[0];
        [Tooltip("Центр пруда и уровень воды — для гусей и уток.")]
        public Vector3 pondCenter;
        public float pondSwimRadius = 13f;
        public float pondShoreRadius = 24f;

        // Рантайм-состояние особей: NonSerialized, иначе после перезагрузки домена массивы приходят пустыми.
        [System.NonSerialized] Mode[] mode;
        [System.NonSerialized] float[] timer, hunger;
        [System.NonSerialized] bool[] onWater;

        Kind KindOf(Group g) => g.species < kinds.Length ? kinds[g.species] : Kind.Sheep;

        void EnsureArrays()
        {
            int n = 0;
            foreach (var g in groups) n += g.variants.Length;
            if (mode != null && mode.Length == n) return;
            mode = new Mode[n];
            timer = new float[n];
            hunger = new float[n];
            onWater = new bool[n];
        }

        protected override void Spawn(int agent, Group group, ref AgentState state, ref AgentCtl control)
        {
            EnsureArrays();
            hunger[agent] = random.NextFloat(0.2f, 0.6f);
            timer[agent] = random.NextFloat(0f, 20f);
            var kind = KindOf(group);
            if (kind == Kind.Sheep && SheepInside(control.seed))
            {
                state.position = group.doorIn;
                control.flags = AgentFlags.Hidden;
                mode[agent] = Mode.Inside;
                return;
            }
            mode[agent] = Mode.Day;
            if (kind == Kind.Ducks || kind == Kind.Geese)
            {
                bool water = kind == Kind.Ducks || random.NextFloat() < 0.4f;
                onWater[agent] = water;
                state.position = PondPoint(water);
            }
            else state.position = RandomIn(group, 0.8f);
            control.flags = AgentFlags.Graze;
        }

        /// <summary>Овцы в овчарне с 21:00 до 6:00; у каждой свой сдвиг до получаса — отара уходит цепочкой.</summary>
        static bool SheepInside(float seed) => !GameClock.InWindow(6f + seed * 0.5f, 21f + seed * 0.5f);

        Vector3 PondPoint(bool water)
        {
            float a = random.NextFloat(0f, 2f * math.PI);
            float r = water ? pondSwimRadius * math.sqrt(random.NextFloat()) : random.NextFloat(pondShoreRadius - 3f, pondShoreRadius + 2f);
            return Ground(new Vector2(pondCenter.x + math.cos(a) * r, pondCenter.z + math.sin(a) * r));
        }

        protected override void Think(int a, Group g, float dtHours)
        {
            float dt = dtHours * 60f;
            timer[a] -= dt;
            hunger[a] = Mathf.Clamp01(hunger[a] + dtHours / 8f);
            switch (KindOf(g))
            {
                case Kind.Sheep: Sheep(a, g); break;
                case Kind.Pigs: Pigs(a, g); break;
                case Kind.Horses: Horses(a, g); break;
                case Kind.Geese: Geese(a, g); break;
                case Kind.Ducks: Ducks(a, g); break;
            }
        }

        // ---------- Общие приёмы ----------

        /// <summary>Пастись: стоим и щиплем траву timer минут, потом переходим к новой точке.</summary>
        void Graze(int a, Group g, float speed, float minPause, float maxPause, float inset)
        {
            bool arrived = ctl[a].goalWeight <= 0f || Near(a, ctl[a].goal, 0.6f) || timer[a] <= 0f;
            if (arrived && (Flags(a) & AgentFlags.Graze) == 0)
            {
                timer[a] = random.NextFloat(minPause, maxPause);
                SetGoal(a, Position(a), 0f, 0f, AgentFlags.Graze);
                hunger[a] = Mathf.Max(0f, hunger[a] - 0.1f);
            }
            else if (timer[a] <= 0f && (Flags(a) & AgentFlags.Graze) != 0)
            {
                SetGoal(a, RandomIn(g, inset), 1f, speed, 0);
                timer[a] = 60f;
            }
        }

        /// <summary>Точка рядом с центром со сдвигом по seed (чтобы толпа не сходилась в одну точку).</summary>
        Vector3 Around(int a, Vector3 center, float radius)
        {
            float angle = Seed(a) * 53f, r = radius * (0.35f + 0.65f * Seed(a));
            return center + new Vector3(math.cos(angle) * r, 0f, math.sin(angle) * r);
        }

        // ---------- Овцы ----------

        void Sheep(int a, Group g)
        {
            bool inside = SheepInside(Seed(a));
            switch (mode[a])
            {
                case Mode.Inside:
                    if (!inside)
                    {
                        Teleport(a, g.doorIn);
                        SetGoal(a, g.doorOut, 1f, 0.8f, AgentFlags.Free);
                        mode[a] = Mode.Exit;
                    }
                    return;
                case Mode.Exit:
                    if (Near(a, g.doorOut, 2f)) { mode[a] = Mode.Day; SetGoal(a, Position(a), 0f, 0f, AgentFlags.Graze); }
                    return;
                case Mode.HomeOut:
                    // Отара толпится у входа: «дошла» — в 2,5 м от точки входа, дальше идёт внутрь вне загона.
                    if (Near(a, g.doorOut, 2.5f)) { SetGoal(a, g.doorIn, 1f, 0.7f, AgentFlags.Free); mode[a] = Mode.HomeIn; }
                    return;
                case Mode.HomeIn:
                    if (Near(a, g.doorIn, 1.2f)) { SetGoal(a, g.doorIn, 0f, 0f, AgentFlags.Hidden); mode[a] = Mode.Inside; }
                    return;
            }
            if (inside)
            {
                SetGoal(a, g.doorOut, 1f, 0.9f, 0);
                mode[a] = Mode.HomeOut;
                return;
            }

            // Вожак (первая овца) пасётся и переходит; остальные держатся рядом с ним (цель — вожак + свой сдвиг).
            int leader = g.members[0];
            if (a == leader || IsHidden(leader))
            {
                Graze(a, g, 0.55f, 20f, 50f, 1.5f);
                return;
            }
            Vector3 target = Around(a, Position(leader), 3.2f);
            target = Ground(g.zone.Clamp(new Vector2(target.x, target.z), 0.8f));
            bool leaderGrazes = (Flags(leader) & AgentFlags.Graze) != 0;
            if (Near(a, target, 1.2f) && leaderGrazes) SetGoal(a, target, 0f, 0f, AgentFlags.Graze);
            else SetGoal(a, target, 0.8f, 1f, 0);
        }

        // ---------- Свиньи ----------

        void Pigs(int a, Group g)
        {
            bool feeding = GameClock.InWindow(7.5f, 8.5f) || GameClock.InWindow(17.5f, 18.5f);
            bool night = GameClock.InWindow(21f, 6f);
            bool heat = GameClock.InWindow(12.5f, 15f) && GameClock.SunElevation > 40f;
            if (feeding)
            {
                // Толпятся у корыта: цель — корыто со сдвигом, разделение не даёт залезть друг на друга.
                Vector3 spot = Around(a, g.spotA, 1.6f);
                if (Near(a, spot, 0.5f)) { SetGoal(a, spot, 0.3f, 0.5f, AgentFlags.Graze); hunger[a] = 0f; }
                else SetGoal(a, spot, 1.2f, 1.3f, 0);
                mode[a] = Mode.Day;
                return;
            }
            if (night || heat)
            {
                // Ночью — куча у свинарника, в жару — в грязи; дошли — легли.
                Vector3 spot = Around(a, night ? g.doorOut : g.spotB, 1.8f);
                if (mode[a] == Mode.Rest || Near(a, spot, 0.6f))
                {
                    mode[a] = Mode.Rest;
                    SetGoal(a, spot, 0.2f, 0.3f, AgentFlags.Lie);
                }
                else SetGoal(a, spot, 1f, 0.8f, 0);
                return;
            }
            if (mode[a] == Mode.Rest)
            {
                mode[a] = Mode.Day;
                SetGoal(a, Position(a), 0f, 0f, AgentFlags.Graze);
                timer[a] = random.NextFloat(0f, 10f);
            }
            Graze(a, g, 0.6f, 8f, 30f, 1f);     // роются: «пастьба» с опущенным пятачком
        }

        // ---------- Лошади ----------

        void Horses(int a, Group g)
        {
            if (GameClock.InWindow(22f, 5f))
            {
                // Ночь: стоят у конюшни, изредка переступают.
                Vector3 spot = Around(a, g.doorOut, 3f);
                if (Near(a, spot, 1f)) SetGoal(a, spot, 0f, 0f, 0);
                else SetGoal(a, spot, 1f, 0.6f, 0);
                return;
            }
            Graze(a, g, 0.5f, 25f, 70f, 2f);
        }

        // ---------- Гуси и утки ----------

        void Geese(int a, Group g)
        {
            int index = g.members.IndexOf(a);
            if (index > 0)
            {
                // Вереница: каждый гусь идёт за предыдущим, на 0,9 м позади него.
                int prev = g.members[index - 1];
                Vector3 p = Position(prev);
                float heading = stateA[prev].heading;
                Vector3 behind = p - new Vector3(math.sin(heading), 0f, math.cos(heading)) * 0.9f;
                bool leaderStill = stateA[prev].speed < 0.05f;
                if (leaderStill && Near(a, behind, 0.6f)) SetGoal(a, behind, 0f, 0f, onWater[g.members[0]] ? 0 : AgentFlags.Graze);
                else SetGoal(a, behind, 1f, 1.1f, 0);
                return;
            }
            // Вожак: берег ↔ вода раз в 30–90 игровых минут; ночью — на воде.
            if (timer[a] <= 0f || (GameClock.IsNight && !onWater[a]))
            {
                onWater[a] = GameClock.IsNight || !onWater[a];
                timer[a] = random.NextFloat(30f, 90f);
                SetGoal(a, PondPoint(onWater[a]), 1f, 0.8f, 0);
                return;
            }
            if (Near(a, ctl[a].goal, 0.6f))
            {
                if (random.NextFloat() < 0.15f && !GameClock.IsNight) SetGoal(a, PondPoint(onWater[a]), 1f, 0.7f, 0);
                else SetGoal(a, Position(a), 0f, 0f, onWater[a] ? 0 : AgentFlags.Graze);
            }
        }

        void Ducks(int a, Group g)
        {
            if (Near(a, ctl[a].goal, 0.5f) || ctl[a].goalWeight <= 0f)
            {
                if (timer[a] > 0f) { SetGoal(a, Position(a), 0f, 0f, 0); return; }
                bool shore = random.NextFloat() < 0.12f && !GameClock.IsNight;
                onWater[a] = !shore;
                timer[a] = random.NextFloat(3f, 15f);
                SetGoal(a, PondPoint(!shore), 1f, random.NextFloat(0.5f, 1f), 0);
            }
        }
    }
}
