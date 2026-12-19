using System.Collections.Generic;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Динамика состава без сцены (её можно гонять в тестах). Две части:
    /// 1) «Номинальное» движение тепловоза по пути — кинематика с постоянным ускорением: s += v·Δt ± a·Δt²/2.
    ///    Торможение начинается ровно там, где остаток пути равен тормозному: s_ост = v² / (2a); дальше держим
    ///    a = v² / (2·s_ост), поэтому скорость плавно падает до нуля ровно в точке остановки.
    /// 2) Упругие сцепки: вагоны не прибиты к тепловозу — у каждого своё отклонение x (м) и скорость отклонения u
    ///    от номинального движения. Между соседями — люфт (свободный ход) и пружина-демпфер:
    ///    F = −k·Δx − c·Δv, где Δx — сжатие/растяжение сверх люфта. Интегрирование — полунеявный Эйлер
    ///    (сначала u += a·h, потом x += u·h), он устойчив для пружин при ω·h &lt; 2.
    /// Координата s растёт по ходу прибытия (с востока на запад); единица 0 — тепловоз (ведущий, кинематический).
    /// </summary>
    public sealed class TrainDynamics
    {
        public readonly struct Impact
        {
            public readonly int coupler;
            public readonly float speed;
            public Impact(int coupler, float speed) { this.coupler = coupler; this.speed = speed; }
        }

        public float brakeDecel = 0.3f;          // a торможения, м/с²
        public float tractionAccel = 0.15f;      // a разгона, м/с²
        public float stiffness = 6e5f;           // k, Н/м
        public float damping = 2.4e5f;           // c, Н·с/м (только пока сцепка в упоре)
        public float slack = 0.08f;              // полный люфт сцепки, м
        public float carBrakeShare = 0.8f;       // доля торможения, которую дают тормоза самих вагонов
        public float trackDamping = 1f;          // γ, 1/с: сопротивление движению вагона относительно состава
        public int substeps = 4;
        public float impactThreshold = 0.03f;    // скорость удара в сцепке, с которой слышно «бух», м/с

        public readonly int Count;
        public readonly float[] offset;          // от передней сцепки состава до центра единицы i, м
        public readonly float[] mass;            // кг
        public readonly float[] x, u;            // отклонение от номинала и его скорость
        public readonly float[] penetration;     // упругое сжатие(−)/растяжение(+) сцепки j (между j−1 и j), м
        readonly bool[] contact;
        readonly float[] force;
        public readonly List<Impact> Impacts = new();

        /// <summary>Номинальная координата передней сцепки тепловоза, скорость и ускорение вдоль s.</summary>
        public double S;
        public float V, A;
        public bool Braking { get; private set; }
        public bool HasGoal => goal >= 0;
        /// <summary>true в том шаге, где поезд встал в точке цели.</summary>
        public bool JustStopped { get; private set; }
        public float BrakeStartDistance { get; private set; }
        public float BrakeStartSpeed { get; private set; }

        int goal = -1, dir;
        float goalS, maxSpeed, pseudo;

        public TrainDynamics(float[] offsets, float[] masses)
        {
            Count = offsets.Length;
            offset = offsets;
            mass = masses;
            x = new float[Count];
            u = new float[Count];
            penetration = new float[Count];
            contact = new bool[Count];
            force = new float[Count + 1];
        }

        /// <summary>Фактический s центра единицы i (с учётом смещения в сцепках).</summary>
        public float CenterS(int i) => (float)(S - offset[i]) + x[i];

        /// <summary>
        /// Где окажется центр единицы i, когда пружины разожмутся: x_покоя = x + Σ Δx_упр по сцепкам до неё.
        /// По этой оценке машинист «прицеливается» люком под трубу.
        /// </summary>
        public float RestS(int i)
        {
            float r = CenterS(i);
            for (int j = 1; j <= i; j++) r += penetration[j];
            return r;
        }

        /// <summary>Наибольшая скорость колебаний вагонов относительно состава — для «успокоения» после остановки.</summary>
        public float MaxRelativeSpeed()
        {
            float m = 0f;
            for (int i = 1; i < Count; i++) m = Mathf.Max(m, Mathf.Abs(u[i]));
            return m;
        }

        /// <summary>Довести центр единицы unit до targetS, разгоняясь не выше vmax.</summary>
        public void GoTo(int unit, float targetS, float vmax)
        {
            goal = unit;
            goalS = targetS;
            maxSpeed = vmax;
            dir = targetS >= RestS(unit) ? 1 : -1;
            if (V * dir < 0f) V = 0f;
            Braking = false;
        }

        /// <summary>Ехать в сторону direction (+1 — на запад, −1 — на восток) с разгоном до vmax, без точки остановки.</summary>
        public void Run(int direction, float vmax)
        {
            goal = -1;
            dir = direction;
            maxSpeed = vmax;
            Braking = false;
        }

        public void Step(float dt)
        {
            JustStopped = false;
            Impacts.Clear();
            StepNominal(dt);
            StepCouplers(dt);
        }

        // ---------- 1. Номинальное движение ----------

        void StepNominal(float dt)
        {
            pseudo = 0f;
            if (dir == 0) { A = 0f; return; }
            float speed = Mathf.Max(0f, V * dir);

            if (goal < 0)
            {
                float a = Accel(speed, dt);
                Advance(a, dt, ref speed);
                pseudo = -A;                        // тянет/толкает только тепловоз: вагоны чувствуют всё ускорение
                return;
            }

            float d = (goalS - RestS(goal)) * dir;  // остаток пути до точки остановки по ходу
            float rest = dt;
            if (!Braking)
            {
                float a = Accel(speed, dt);
                if (speed > 0f && d <= speed * speed / (2f * brakeDecel))
                {
                    StartBraking(d, speed);
                }
                else if (Remaining(d, speed, a, dt) <= 0f)
                {
                    // Момент начала торможения внутри шага: f(τ) = d − (vτ + aτ²/2) − (v + aτ)² / (2a_т) = 0, бисекцией.
                    float lo = 0f, hi = dt;
                    for (int k = 0; k < 24; k++)
                    {
                        float mid = 0.5f * (lo + hi);
                        if (Remaining(d, speed, a, mid) > 0f) lo = mid; else hi = mid;
                    }
                    float before = speed;
                    Advance(a, hi, ref speed);
                    d -= before * hi + 0.5f * a * hi * hi;
                    rest = dt - hi;
                    StartBraking(d, speed);
                }
                else
                {
                    if (speed <= 0f && d <= 1e-4f) { Finish(d); return; }
                    Advance(a, dt, ref speed);
                    pseudo = -A;
                    return;
                }
            }
            BrakeStep(d, speed, rest);
            // Тормозят и тепловоз, и вагоны (их тормоза дают carBrakeShare замедления), через сцепки идёт остаток.
            pseudo = -A * (1f - carBrakeShare);
        }

        float Accel(float speed, float dt) => speed < maxSpeed ? Mathf.Min(tractionAccel, (maxSpeed - speed) / dt) : 0f;

        float Remaining(float d, float v, float a, float tau)
        {
            float vt = v + a * tau;
            return d - (v * tau + 0.5f * a * tau * tau) - vt * vt / (2f * brakeDecel);
        }

        void StartBraking(float d, float speed)
        {
            Braking = true;
            BrakeStartDistance = d;          // = v² / (2a) с точностью до шага бисекции
            BrakeStartSpeed = speed;
        }

        void Advance(float a, float dt, ref float speed)
        {
            S += dir * (speed * dt + 0.5f * a * dt * dt);
            speed += a * dt;
            V = speed * dir;
            A = a * dir;
        }

        void BrakeStep(float d, float speed, float dt)
        {
            if (d <= 1e-4f || speed <= 1e-5f) { Finish(d); return; }
            // Замедление, при котором останемся ровно в точке: a = v² / (2·s_ост). В начале торможения это и есть 0,3 м/с²;
            // дальше a лишь чуть подстраивается, если вагоны «наехали» в люфтах и точка сместилась.
            float a = speed * speed / (2f * d);
            float tStop = speed / a;
            if (tStop <= dt)
            {
                // Последний шаг: при постоянном a путь до нуля скорости v·t − a·t²/2 = v²/(2a) = s_ост — доводка без перескока.
                Finish(d);
                return;
            }
            S += dir * (speed * dt - 0.5f * a * dt * dt);
            speed -= a * dt;
            V = speed * dir;
            A = -a * dir;
        }

        void Finish(float d)
        {
            if (d > 0f) S += dir * d;
            V = 0f;
            A = 0f;
            goal = -1;
            dir = 0;
            Braking = false;
            JustStopped = true;
        }

        // ---------- 2. Упругие сцепки ----------

        void StepCouplers(float dt)
        {
            int n = Mathf.Max(1, substeps);
            float h = dt / n, half = slack * 0.5f;
            for (int sub = 0; sub < n; sub++)
            {
                // Сила в сцепке j на заднюю единицу j (на переднюю j−1 — та же с минусом): F = k·Δx + c·Δv, Δx — сверх люфта.
                for (int j = 1; j < Count; j++)
                {
                    float e = x[j - 1] - x[j];                       // > 0 — растянута, < 0 — сжата
                    float p = e > half ? e - half : e < -half ? e + half : 0f;
                    float rel = u[j - 1] - u[j];
                    float f = 0f;
                    bool touch = p != 0f;
                    if (touch)
                    {
                        f = stiffness * p + damping * rel;
                        f = p > 0f ? Mathf.Max(0f, f) : Mathf.Min(0f, f);   // сцепка не «липнет»: только толкает или тянет
                        if (!contact[j] && Mathf.Abs(rel) > impactThreshold) Impacts.Add(new Impact(j, Mathf.Abs(rel)));
                    }
                    contact[j] = touch;
                    penetration[j] = p;
                    force[j] = f;
                }
                force[Count] = 0f;
                // Полунеявный Эйлер: u_{n+1} = u_n + h·a(x_n, u_n); x_{n+1} = x_n + h·u_{n+1}. Тепловоз (i = 0) — кинематический.
                for (int i = 1; i < Count; i++)
                {
                    float acc = (force[i] - force[i + 1]) / mass[i] + pseudo - trackDamping * u[i];
                    u[i] += h * acc;
                    x[i] += h * u[i];
                }
            }
        }
    }
}
