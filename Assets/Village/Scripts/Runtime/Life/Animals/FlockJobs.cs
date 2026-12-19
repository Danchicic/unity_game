using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Область, в которой держится стая: прямоугольник (центр, полуразмеры, поворот) или круг (radius &gt; 0),
    /// плюс одно круглое препятствие внутри (ствол дерева, корыто). waterLevel — уровень воды (пруд), иначе -1000.
    /// Координаты мировые (x, z).
    /// </summary>
    [Serializable]
    public struct FlockZone
    {
        public Vector2 center;
        public Vector2 half;
        public float yaw;
        public float radius;
        public Vector2 obstacle;
        public float obstacleRadius;
        public float waterLevel;

        public static FlockZone Rect(Vector2 center, Vector2 half, float yaw = 0f) =>
            new() { center = center, half = half, yaw = yaw, waterLevel = -1000f };

        public static FlockZone Circle(Vector2 center, float radius) =>
            new() { center = center, radius = radius, waterLevel = -1000f };

        /// <summary>Мировая точка → локальная (ось X — поперёк, Z — вдоль): поворот на −yaw.</summary>
        public readonly Vector2 ToLocal(Vector2 p)
        {
            float a = yaw * Mathf.Deg2Rad, c = Mathf.Cos(a), s = Mathf.Sin(a);
            Vector2 d = p - center;
            return new Vector2(c * d.x - s * d.y, s * d.x + c * d.y);
        }

        public readonly Vector2 ToWorld(Vector2 q)
        {
            float a = yaw * Mathf.Deg2Rad, c = Mathf.Cos(a), s = Mathf.Sin(a);
            return center + new Vector2(c * q.x + s * q.y, -s * q.x + c * q.y);
        }

        public readonly bool Contains(Vector2 p)
        {
            if (radius > 0f) return (p - center).sqrMagnitude <= radius * radius;
            Vector2 q = ToLocal(p);
            return Mathf.Abs(q.x) <= half.x && Mathf.Abs(q.y) <= half.y;
        }

        /// <summary>Ближайшая точка области с отступом inset от края.</summary>
        public readonly Vector2 Clamp(Vector2 p, float inset)
        {
            if (radius > 0f)
            {
                Vector2 d = p - center;
                float r = Mathf.Max(0f, radius - inset);
                return d.sqrMagnitude > r * r ? center + d.normalized * r : p;
            }
            Vector2 q = ToLocal(p);
            float hx = Mathf.Max(0f, half.x - inset), hz = Mathf.Max(0f, half.y - inset);
            return ToWorld(new Vector2(Mathf.Clamp(q.x, -hx, hx), Mathf.Clamp(q.y, -hz, hz)));
        }

        /// <summary>Случайная точка области (равномерно; для круга — r = R·√u, чтобы плотность не росла к центру).</summary>
        public readonly Vector2 RandomPoint(ref Unity.Mathematics.Random rnd, float inset)
        {
            if (radius > 0f)
            {
                float r = Mathf.Max(0f, radius - inset) * math.sqrt(rnd.NextFloat());
                float a = rnd.NextFloat(0f, 2f * math.PI);
                return center + new Vector2(math.cos(a), math.sin(a)) * r;
            }
            float hx = Mathf.Max(0f, half.x - inset), hz = Mathf.Max(0f, half.y - inset);
            Vector2 p = ToWorld(new Vector2(rnd.NextFloat(-hx, hx), rnd.NextFloat(-hz, hz)));
            if (obstacleRadius > 0f && (p - obstacle).magnitude < obstacleRadius + inset)
                p = obstacle + (p - obstacle).normalized * (obstacleRadius + inset + 0.2f);
            return p;
        }

        internal readonly ZoneData ToData()
        {
            float a = yaw * Mathf.Deg2Rad;
            return new ZoneData
            {
                center = center, half = half, cosA = math.cos(a), sinA = math.sin(a), radius = radius,
                obstacle = obstacle, obstacleRadius = obstacleRadius, waterLevel = waterLevel,
            };
        }
    }

    /// <summary>Область стаи в виде, удобном для Burst.</summary>
    public struct ZoneData
    {
        public float2 center, half;
        public float cosA, sinA, radius;
        public float2 obstacle;
        public float obstacleRadius, waterLevel;

        public readonly float2 ToLocal(float2 p)
        {
            float2 d = p - center;
            return new float2(cosA * d.x - sinA * d.y, sinA * d.x + cosA * d.y);
        }

        public readonly float2 ToWorld(float2 q) => center + new float2(cosA * q.x + sinA * q.y, -sinA * q.x + cosA * q.y);
        public readonly float2 VectorToWorld(float2 q) => new(cosA * q.x + sinA * q.y, -sinA * q.x + cosA * q.y);
    }

    /// <summary>Флаги управления особью (выставляет поведение на главном потоке).</summary>
    public static class AgentFlags
    {
        public const int Hidden = 1;    // внутри постройки — не двигается и не рисуется
        public const int Free = 2;      // вне области (идёт к двери) — не держим в загоне
        public const int Graze = 4;     // стоя клюёт / щиплет траву (голова вниз)
        public const int Lie = 8;       // лежит / сидит
        public const int Crow = 16;     // петух кукарекает: голова вверх, взмахи крыльями
    }

    /// <summary>Состояние особи: позиция, курс (рад, 0 — +Z), скорость вдоль курса, пройденный путь (для фазы шага), страх.</summary>
    public struct AgentState
    {
        public float3 position;
        public float heading;
        public float speed;
        public float stride;
        public float fear;
        public int swimming;
    }

    /// <summary>Управление особью: цель и её вес, множитель скорости, флаги, группа (стая) и вид.</summary>
    public struct AgentCtl
    {
        public float3 goal;
        public float goalWeight;
        public float speedScale;
        public int flags;
        public int group;
        public int species;
        public float seed;
        public float scale;
        public int legStart;
    }

    /// <summary>Параметры вида для задач: движение (boids) и скелет из частей (голова, крылья, ноги).</summary>
    public struct SpeciesData
    {
        public int start, end;
        public float walkSpeed, runSpeed, turnRate, accel, arrive;
        public float separation, neighbor, wSeparation, wAlignment, wCohesion, wFear;
        public float stride, swing, bob, grazePitch, nod, peckRate, flap, lieDrop, draft, drawDistance;
        public int legCount, pecks;
        public float3 headPivot, wingPivot, hip0, hip1, hip2, hip3;
        public float4 gait;

        public readonly float3 Hip(int k) => k switch { 0 => hip0, 1 => hip1, 2 => hip2, _ => hip3 };
    }

    /// <summary>
    /// Шаг стаи (boids, Крейг Рейнольдс): желаемая скорость особи — сумма «сил»
    /// · разделение: Σ (p − q)/|p − q|² по соседям ближе separation — чем ближе сосед, тем сильнее отталкивание;
    /// · выравнивание: средняя скорость соседей (лететь/идти туда же, куда все);
    /// · сплочённость: (центр соседей − p) — держаться вместе;
    /// · цель: направление к goal, у цели линейно замедляемся (arrive);
    /// · страх: от угроз Threats, сила k = 1 − d/R;
    /// · удержание: выход за край области даёт возврат, пропорциональный выходу.
    /// Курс поворачивается к желаемому направлению с ограниченной угловой скоростью, а двигаемся только вдоль курса —
    /// так у животного нет бокового скольжения, и пройденный путь честно задаёт фазу шага ног.
    /// </summary>
    [BurstCompile]
    public struct BoidsJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<AgentState> stateIn;
        [ReadOnly] public NativeArray<AgentCtl> ctl;
        [ReadOnly] public NativeArray<SpeciesData> species;
        [ReadOnly] public NativeArray<ZoneData> zones;
        [ReadOnly] public NativeArray<float4> threats;
        [ReadOnly] public NativeArray<float> heights;
        public HeightGrid grid;
        public int threatCount;
        public float dt, time;
        [WriteOnly] public NativeArray<AgentState> stateOut;

        public void Execute(int i)
        {
            AgentCtl c = ctl[i];
            AgentState s = stateIn[i];
            if ((c.flags & AgentFlags.Hidden) != 0)
            {
                s.speed = 0f;
                s.fear = 0f;
                stateOut[i] = s;
                return;
            }
            SpeciesData sp = species[c.species];
            ZoneData z = zones[c.group];
            float2 p = s.position.xz;

            // 1. Соседи по своей стае: разделение, выравнивание, сплочённость.
            float2 sep = 0f, sumPos = 0f, sumVel = 0f;
            int n = 0;
            float sepR = sp.separation * c.scale, nR2 = sp.neighbor * sp.neighbor;
            for (int j = sp.start; j < sp.end; j++)
            {
                if (j == i) continue;
                AgentCtl cj = ctl[j];
                if (cj.group != c.group || (cj.flags & AgentFlags.Hidden) != 0) continue;
                AgentState sj = stateIn[j];
                float2 d = p - sj.position.xz;
                float d2 = math.lengthsq(d);
                if (d2 < nR2)
                {
                    sumPos += sj.position.xz;
                    sumVel += new float2(math.sin(sj.heading), math.cos(sj.heading)) * sj.speed;
                    n++;
                }
                if (d2 < sepR * sepR) sep += d2 > 1e-6f ? d / d2 * sepR : new float2(math.sin(i * 1.7f), math.cos(i * 1.7f));
            }

            float2 desired = sep * sp.wSeparation;
            if (n > 0)
            {
                desired += sumVel / n * sp.wAlignment;
                desired += (sumPos / n - p) * sp.wCohesion;
            }

            // 2. Цель с замедлением у неё (arrive): скорость ∝ min(1, d / arrive).
            float2 toGoal = c.goal.xz - p;
            float goalDist = math.length(toGoal);
            if (c.goalWeight > 0f && goalDist > 0.04f)
                desired += toGoal / goalDist * math.min(1f, goalDist / sp.arrive) * sp.walkSpeed * c.speedScale * c.goalWeight;

            // 3. Страх: отталкивание от угроз, k = 1 − d/R.
            float fearNow = 0f;
            float2 flee = 0f;
            for (int t = 0; t < threatCount; t++)
            {
                float4 th = threats[t];
                float2 d = p - th.xy;
                float len = math.length(d);
                float k = 1f - len / th.z;
                if (k <= 0f) continue;
                flee += (len > 0.05f ? d / len : new float2(1f, 0f)) * k;
                fearNow = math.max(fearNow, k);
            }
            desired += flee * sp.runSpeed * sp.wFear;

            // 4. Удержание в области и обход препятствия.
            bool free = (c.flags & AgentFlags.Free) != 0;
            float margin = 0.6f * c.scale;
            if (!free)
            {
                if (z.radius > 0f)
                {
                    float2 d = p - z.center;
                    float r = math.length(d);
                    float over = r - (z.radius - margin);
                    if (over > 0f && r > 1e-4f) desired -= d / r * over * 4f;
                }
                else
                {
                    float2 q = z.ToLocal(p);
                    float2 over = math.max(math.abs(q) - (z.half - margin), 0f) * math.sign(q);
                    desired -= z.VectorToWorld(over) * 4f;
                }
            }
            if (z.obstacleRadius > 0f)
            {
                float2 d = p - z.obstacle;
                float r = math.length(d), need = z.obstacleRadius + margin;
                if (r < need && r > 1e-4f) desired += d / r * (need - r) * 4f;
            }

            // 5. Целевая скорость: испуг — бег, лёжа — стоим (если не слишком страшно).
            float fear = math.max(fearNow, s.fear - dt * 0.35f);
            bool scared = fear > 0.15f;
            float maxSpeed = scared ? sp.runSpeed : sp.walkSpeed * c.speedScale;
            if ((c.flags & AgentFlags.Lie) != 0 && fear < 0.35f) maxSpeed = 0f;
            float want = math.length(desired);
            float targetSpeed = want < 0.05f ? 0f : math.min(want, maxSpeed);

            // 6. Поворот курса с ограниченной угловой скоростью; пока смотрим не туда — замедляемся (cos разницы).
            float heading = s.heading;
            if (want > 1e-3f)
            {
                float target = math.atan2(desired.x, desired.y);
                float delta = target - heading;
                delta -= math.round(delta / (2f * math.PI)) * 2f * math.PI;      // в диапазон −π..π
                float maxTurn = math.radians(sp.turnRate) * dt * (scared ? 2f : 1f);
                heading += math.clamp(delta, -maxTurn, maxTurn);
                targetSpeed *= math.saturate(math.cos(delta));
            }
            float accel = sp.accel * (scared ? 2f : 1f) * dt;
            float speed = s.speed + math.clamp(targetSpeed - s.speed, -accel * 1.5f, accel);

            // 7. Шаг вдоль курса и жёсткие ограничения области.
            float2 fwd = new float2(math.sin(heading), math.cos(heading));
            float2 np = p + fwd * speed * dt;
            if (!free)
            {
                if (z.radius > 0f)
                {
                    float2 d = np - z.center;
                    float r = math.length(d);
                    if (r > z.radius) np = z.center + d / r * z.radius;
                }
                else
                {
                    float2 q = z.ToLocal(np);
                    np = z.ToWorld(math.clamp(q, -z.half, z.half));
                }
            }
            if (z.obstacleRadius > 0f)
            {
                float2 d = np - z.obstacle;
                float r = math.length(d);
                if (r < z.obstacleRadius && r > 1e-4f) np = z.obstacle + d / r * z.obstacleRadius;
            }

            // 8. Высота: земля из сетки высот или вода (плывём с осадкой draft).
            float ground = grid.Sample(heights, np);
            int swim = z.waterLevel - sp.draft * c.scale > ground + 0.02f ? 1 : 0;
            float y = swim == 1 ? z.waterLevel - sp.draft * c.scale : ground;

            s.stride += math.length(np - p);     // путь для фазы шага — ровно столько, сколько прошли
            s.position = new float3(np.x, y, np.y);
            s.heading = heading;
            s.speed = speed;
            s.fear = fear;
            s.swimming = swim;
            stateOut[i] = s;
        }
    }

    /// <summary>
    /// Поза особи матрицами (анимация без шейдера и без костей): тело → голова → крылья → ноги.
    /// Фаза шага φ = путь / длина шага · 2π, угол ноги = A·sin(φ + сдвиг ноги·2π). Амплитуда A подобрана так,
    /// чтобы нога за половину цикла (опора) отводилась назад ровно на полшага: 2·L·sin A = stride/2 ⇒ A = asin(stride / 4L);
    /// тогда стопа в опоре стоит на месте — ноги не «скользят». Тело подпрыгивает |sin φ| (два толчка за цикл).
    /// </summary>
    [BurstCompile]
    public struct PoseJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<AgentState> state;
        [ReadOnly] public NativeArray<AgentCtl> ctl;
        [ReadOnly] public NativeArray<SpeciesData> species;
        public float time;
        public float3 camera;
        [WriteOnly] public NativeArray<float4x4> bodies;
        [WriteOnly] public NativeArray<float4x4> heads;
        [WriteOnly] public NativeArray<float4x4> wingsL;
        [WriteOnly] public NativeArray<float4x4> wingsR;
        [NativeDisableParallelForRestriction, WriteOnly] public NativeArray<float4x4> legs;

        public void Execute(int i)
        {
            AgentCtl c = ctl[i];
            AgentState s = state[i];
            SpeciesData sp = species[c.species];
            bool hidden = (c.flags & AgentFlags.Hidden) != 0 || math.distancesq(camera, s.position) > sp.drawDistance * sp.drawDistance;
            if (hidden)
            {
                bodies[i] = heads[i] = wingsL[i] = wingsR[i] = default;
                for (int k = 0; k < sp.legCount; k++) legs[c.legStart + k] = default;
                return;
            }

            float seed = c.seed * 17.3f;
            float phase = s.stride / math.max(0.01f, sp.stride * c.scale) * 2f * math.PI;
            float walk = math.saturate(s.speed / math.max(0.05f, 0.3f * sp.walkSpeed));
            bool lie = (c.flags & AgentFlags.Lie) != 0 && s.speed < 0.05f;
            bool graze = (c.flags & AgentFlags.Graze) != 0 && s.speed < 0.15f;
            bool crow = (c.flags & AgentFlags.Crow) != 0;
            bool swim = s.swimming != 0;

            // Тело: подпрыгивание на шагу, покачивание на воде, опускание лёжа.
            float bob = swim ? 0.012f * math.sin(time * 2.1f + seed) : sp.bob * math.abs(math.sin(phase)) * walk;
            float drop = lie && !swim ? sp.lieDrop : 0f;
            float roll = swim ? 0.04f * math.sin(time * 1.7f + seed) : 0f;
            quaternion rot = math.mul(quaternion.RotateY(s.heading), quaternion.RotateZ(roll));
            float4x4 body = float4x4.TRS(s.position + new float3(0f, (bob - drop) * c.scale, 0f), rot, new float3(c.scale));
            bodies[i] = body;

            // Голова: клевок (птицы) или опущенная к траве голова, кивок на ходу, у петуха — вверх.
            float pitch;
            if (crow) pitch = -0.7f;
            else if (graze)
                pitch = sp.pecks != 0
                    ? sp.grazePitch * math.sqrt(math.saturate(math.sin(time * sp.peckRate + seed)))
                    : sp.grazePitch * (0.85f + 0.15f * math.sin(time * 0.8f + seed));
            else pitch = sp.nod * math.sin(phase * 2f) * walk + (lie ? 0.15f : 0f);
            heads[i] = math.mul(body, float4x4.TRS(sp.headPivot, quaternion.RotateX(pitch), new float3(1f)));

            // Крылья: взмахи при испуге и у кукарекающего петуха (поворот вокруг продольной оси Z).
            float flap = 0f;
            if ((s.fear > 0.15f || crow) && !swim) flap = sp.flap * (0.5f + 0.5f * math.sin(time * 26f + seed * 7f));
            float3 wp = sp.wingPivot;
            wingsR[i] = math.mul(body, float4x4.TRS(wp, quaternion.RotateZ(flap), new float3(1f)));
            wingsL[i] = math.mul(body, float4x4.TRS(new float3(-wp.x, wp.y, wp.z), quaternion.RotateZ(-flap), new float3(1f)));

            // Ноги: угол A·sin(φ + сдвиг); лёжа передние подогнуты назад, задние вперёд; на воде ног не видно.
            for (int k = 0; k < sp.legCount; k++)
            {
                if (swim || (lie && sp.legCount == 2))
                {
                    legs[c.legStart + k] = default;
                    continue;
                }
                float angle = lie
                    ? (k < 2 ? 1.35f : -1.35f)
                    : sp.swing * math.sin(phase + sp.gait[k] * 2f * math.PI) * walk;
                legs[c.legStart + k] = math.mul(body, float4x4.TRS(sp.Hip(k), quaternion.RotateX(angle), new float3(1f)));
            }
        }
    }
}
