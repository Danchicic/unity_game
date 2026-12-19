using System;
using System.Collections.Generic;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Сплайн Катмулла — Рома через точки P₀…Pₙ. Равномерный вариант (τ = ½) на участке Pᵢ→Pᵢ₊₁:
    /// P(t) = ½ [2Pᵢ + (−Pᵢ₋₁ + Pᵢ₊₁) t + (2Pᵢ₋₁ − 5Pᵢ + 4Pᵢ₊₁ − Pᵢ₊₂) t² + (−Pᵢ₋₁ + 3Pᵢ − 3Pᵢ₊₁ + Pᵢ₊₂) t³].
    /// У равномерного сплайна при соседних отрезках очень разной длины (проход 280 м рядом с дугой 25 м)
    /// появляются петли-«клювы», поэтому маршрут строится центростремительным вариантом (α = ½): узлы
    /// tᵢ₊₁ = tᵢ + |Pᵢ₊₁ − Pᵢ|^½, точка — пирамида линейных интерполяций Барри — Голдмана.
    /// Производные считаются численно (центральные разности по параметру), кривизна плоской кривой —
    /// κ = (x′z″ − z′x″) / (x′² + z′²)^{3/2} (знак «+» — поворот влево, против часовой при виде сверху);
    /// она не зависит от параметризации, поэтому годится любая.
    /// </summary>
    public static class CatmullRom
    {
        public static Vector3 Point(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * (2f * p1 + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        /// <summary>Центростремительный Катмулл — Ром: u ∈ [0, 1] на участке p1→p2.</summary>
        public static Vector3 Centripetal(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float u)
        {
            float t0 = 0f;
            float t1 = t0 + Mathf.Max(1e-3f, Mathf.Sqrt(Vector3.Distance(p0, p1)));
            float t2 = t1 + Mathf.Max(1e-3f, Mathf.Sqrt(Vector3.Distance(p1, p2)));
            float t3 = t2 + Mathf.Max(1e-3f, Mathf.Sqrt(Vector3.Distance(p2, p3)));
            float t = Mathf.LerpUnclamped(t1, t2, u);
            Vector3 a1 = Mix(p0, p1, t0, t1, t), a2 = Mix(p1, p2, t1, t2, t), a3 = Mix(p2, p3, t2, t3, t);
            Vector3 b1 = Mix(a1, a2, t0, t2, t), b2 = Mix(a2, a3, t1, t3, t);
            return Mix(b1, b2, t1, t2, t);
        }

        static Vector3 Mix(Vector3 a, Vector3 b, float ta, float tb, float t) => (tb - t) / (tb - ta) * a + (t - ta) / (tb - ta) * b;

        /// <summary>
        /// Первая и вторая производные по u центральными разностями: P′ ≈ (P₊ − P₋)/2h, P″ ≈ (P₊ − 2P + P₋)/h².
        /// Считаем в double и относительно p1 — у float в мировых координатах (~1000 м) не хватает разрядов на h².
        /// </summary>
        public static void Derivatives(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float u, out Vector3 d1, out Vector3 d2)
        {
            const double h = 1e-3;
            double[] x = { p0.x - p1.x, 0.0, p2.x - p1.x, p3.x - p1.x }, z = { p0.z - p1.z, 0.0, p2.z - p1.z, p3.z - p1.z };
            CentripetalD(x, z, u - h, out double ax, out double az);
            CentripetalD(x, z, u, out double bx, out double bz);
            CentripetalD(x, z, u + h, out double cx, out double cz);
            d1 = new Vector3((float)((cx - ax) / (2 * h)), 0f, (float)((cz - az) / (2 * h)));
            d2 = new Vector3((float)((cx - 2 * bx + ax) / (h * h)), 0f, (float)((cz - 2 * bz + az) / (h * h)));
        }

        static void CentripetalD(double[] x, double[] z, double u, out double px, out double pz)
        {
            double Knot(int i) => System.Math.Max(1e-3, System.Math.Sqrt(System.Math.Sqrt((x[i + 1] - x[i]) * (x[i + 1] - x[i]) + (z[i + 1] - z[i]) * (z[i + 1] - z[i]))));
            double t0 = 0, t1 = t0 + Knot(0), t2 = t1 + Knot(1), t3 = t2 + Knot(2);
            double t = t1 + (t2 - t1) * u;
            double M(double a, double b, double ta, double tb) => (tb - t) / (tb - ta) * a + (t - ta) / (tb - ta) * b;
            double a1x = M(x[0], x[1], t0, t1), a2x = M(x[1], x[2], t1, t2), a3x = M(x[2], x[3], t2, t3);
            double a1z = M(z[0], z[1], t0, t1), a2z = M(z[1], z[2], t1, t2), a3z = M(z[2], z[3], t2, t3);
            double b1x = M(a1x, a2x, t0, t2), b2x = M(a2x, a3x, t1, t3), b1z = M(a1z, a2z, t0, t2), b2z = M(a2z, a3z, t1, t3);
            px = M(b1x, b2x, t1, t2);
            pz = M(b1z, b2z, t1, t2);
        }

        /// <summary>Знаковая кривизна проекции на XZ по первой (d1) и второй (d2) производным.</summary>
        public static float SignedCurvature(Vector3 d1, Vector3 d2)
        {
            float speed2 = d1.x * d1.x + d1.z * d1.z;
            if (speed2 < 1e-8f) return 0f;
            return (d1.x * d2.z - d1.z * d2.x) / (speed2 * Mathf.Sqrt(speed2));
        }
    }

    /// <summary>Формулы полёта (проверяются без сцены).</summary>
    public static class FlightMath
    {
        public const float G = 9.81f;

        /// <summary>
        /// Крен координированного виража: подъёмная сила L·cos φ = mg, L·sin φ = m v²/r = m v² κ,
        /// откуда tg φ = v² κ / g. Знак как у κ: «+» — левый вираж (левое крыло вниз).
        /// </summary>
        public static float BankRadians(float speed, float kappa) => Mathf.Atan(speed * speed * kappa / G);

        /// <summary>Высота на глиссаде угла θ на расстоянии d до точки касания: h = d · tg θ.</summary>
        public static float GlideHeight(float distance, float glideDegrees) =>
            Mathf.Max(0f, distance) * Mathf.Tan(glideDegrees * Mathf.Deg2Rad);

        /// <summary>Разбег с ускорением a до скорости отрыва v: s = v² / 2a.</summary>
        public static float TakeoffDistance(float liftoffSpeed, float accel) => liftoffSpeed * liftoffSpeed / (2f * accel);
    }

    /// <summary>
    /// Маршрут полёта: сплайн Катмулла — Рома через точки, разложенный по длине дуги с шагом Step. В каждой
    /// выборке — позиция, касательная, знаковая кривизна, целевая высота над уровнем моря и скорость.
    /// Профили высоты и скорости сначала линейны между точками, затем ограничиваются: вперёд — набором
    /// (Δy ≤ Δs · v_y / v), назад — снижением (чтобы успеть снизиться к заходу на поле), скорость —
    /// v² ≤ v₀² + 2aΔs в обе стороны.
    /// </summary>
    public sealed class FlightRoute
    {
        public const float Step = 2f;

        [Serializable]
        public struct Waypoint
        {
            public Vector3 point;      // XZ мира, y игнорируется
            public float agl;          // целевая высота над землёй, м
            public float speed;        // целевая скорость, м/с
            public Waypoint(Vector3 point, float agl, float speed) { this.point = point; this.agl = agl; this.speed = speed; }
        }

        readonly List<Vector3> positions = new();
        readonly List<Vector3> tangents = new();
        readonly List<float> curvatures = new();
        readonly List<float> altitudes = new();
        readonly List<float> speeds = new();
        readonly List<float> grounds = new();
        readonly List<float> waypointS = new();

        public int Count => positions.Count;
        public float Length => (positions.Count - 1) * Step;
        /// <summary>Длина дуги до i-й исходной точки.</summary>
        public float WaypointDistance(int i) => waypointS[Mathf.Clamp(i, 0, waypointS.Count - 1)];

        /// <summary>
        /// Строит маршрут. ground(p) — высота земли в точке (мир); climbRate/sinkRate — вертикальные скорости, м/с;
        /// accel — продольное ускорение, м/с²; minAgl — минимальная высота над землёй вне участков с agl &lt; minAgl.
        /// </summary>
        public static FlightRoute Build(IReadOnlyList<Waypoint> wps, Func<Vector3, float> ground, float climbRate, float sinkRate,
            float accel, float minAgl)
        {
            var route = new FlightRoute();
            int n = wps.Count;
            if (n < 2) return route;
            Vector3 P(int i)
            {
                // Фиктивные концы: продолжение крайних отрезков (касательная на концах — вдоль них).
                if (i < 0) return Flat(2f * wps[0].point - wps[1].point);
                if (i >= n) return Flat(2f * wps[n - 1].point - wps[n - 2].point);
                return Flat(wps[i].point);
            }

            // 1. Таблица длины дуги: мелкие шаги по t на каждом участке.
            const int Sub = 64;
            var segT = new List<(int seg, float t, float s)>();
            float s = 0f;
            Vector3 prev = P(0);
            segT.Add((0, 0f, 0f));
            route.waypointS.Add(0f);
            for (int seg = 0; seg < n - 1; seg++)
            {
                for (int k = 1; k <= Sub; k++)
                {
                    float t = k / (float)Sub;
                    Vector3 p = CatmullRom.Centripetal(P(seg - 1), P(seg), P(seg + 1), P(seg + 2), t);
                    s += Vector3.Distance(prev, p);
                    prev = p;
                    segT.Add((seg, t, s));
                }
                route.waypointS.Add(s);
            }

            // 2. Равномерная по длине выборка: s = k·Step → (участок, t) линейной интерполяцией по таблице.
            int count = Mathf.Max(2, Mathf.FloorToInt(s / Step) + 1);
            int cursor = 0;
            var aglTarget = new float[count];
            for (int k = 0; k < count; k++)
            {
                float sk = Mathf.Min(k * Step, s);
                while (cursor < segT.Count - 2 && segT[cursor + 1].s < sk) cursor++;
                var a = segT[cursor];
                var b = segT[Mathf.Min(cursor + 1, segT.Count - 1)];
                float u = b.s > a.s ? (sk - a.s) / (b.s - a.s) : 0f;
                int seg = b.seg;
                float t = a.seg == b.seg ? Mathf.Lerp(a.t, b.t, u) : Mathf.Lerp(0f, b.t, u);
                Vector3 p0 = P(seg - 1), p1 = P(seg), p2 = P(seg + 1), p3 = P(seg + 2);
                Vector3 pos = CatmullRom.Centripetal(p0, p1, p2, p3, t);
                CatmullRom.Derivatives(p0, p1, p2, p3, t, out var d1, out var d2);
                route.positions.Add(pos);
                route.tangents.Add(Flat(d1).normalized);
                route.curvatures.Add(CatmullRom.SignedCurvature(d1, d2));
                float g = ground(pos);
                route.grounds.Add(g);
                // Целевые высота и скорость — линейно по длине между исходными точками.
                float s0 = route.waypointS[seg], s1 = route.waypointS[seg + 1];
                float f = s1 > s0 ? Mathf.Clamp01((sk - s0) / (s1 - s0)) : 0f;
                aglTarget[k] = Mathf.Lerp(wps[seg].agl, wps[seg + 1].agl, f);
                route.altitudes.Add(g + aglTarget[k]);
                route.speeds.Add(Mathf.Lerp(wps[seg].speed, wps[seg + 1].speed, f));
            }

            // 3. Скорость: разгон и торможение не резче accel (v² ≤ v₀² + 2aΔs вперёд и назад).
            for (int k = 1; k < count; k++)
                route.speeds[k] = Mathf.Min(route.speeds[k], Mathf.Sqrt(route.speeds[k - 1] * route.speeds[k - 1] + 2f * accel * Step));
            for (int k = count - 2; k >= 0; k--)
                route.speeds[k] = Mathf.Min(route.speeds[k], Mathf.Sqrt(route.speeds[k + 1] * route.speeds[k + 1] + 2f * accel * Step));

            // 4. Высота. Пол — не ниже min(agl, minAgl) над рельефом. Назад: чтобы быть на полу впереди, набор
            //    начинается заранее (y_k ≥ y_{k+1} − Δs·v_y/v). Вперёд: не круче набора 3 м/с (кроме отрыва — от земли).
            //    Назад ещё раз: снижение не круче sinkRate, чтобы успеть к заходу на поле.
            var floor = new float[count];
            for (int k = 0; k < count; k++)
            {
                floor[k] = route.grounds[k] + Mathf.Min(aglTarget[k], minAgl);
                route.altitudes[k] = Mathf.Max(route.altitudes[k], floor[k]);
            }
            for (int k = count - 2; k >= 0; k--)
                route.altitudes[k] = Mathf.Max(route.altitudes[k], route.altitudes[k + 1] - Step * climbRate / Mathf.Max(5f, route.speeds[k]));
            route.altitudes[0] = route.grounds[0] + aglTarget[0];
            for (int k = 1; k < count; k++)
                route.altitudes[k] = Mathf.Min(route.altitudes[k], route.altitudes[k - 1] + Step * climbRate / Mathf.Max(5f, route.speeds[k]));
            for (int k = count - 2; k >= 0; k--)
                route.altitudes[k] = Mathf.Min(route.altitudes[k], route.altitudes[k + 1] + Step * sinkRate / Mathf.Max(5f, route.speeds[k]));
            return route;
        }

        static Vector3 Flat(Vector3 p) => new(p.x, 0f, p.z);

        /// <summary>Значения маршрута на длине s (линейная интерполяция между выборками).</summary>
        public void Sample(float s, out Vector3 position, out Vector3 tangent, out float kappa, out float altitude, out float speed, out float ground)
        {
            float x = Mathf.Clamp(s / Step, 0f, Count - 1);
            int i = Mathf.Min(Mathf.FloorToInt(x), Count - 2);
            float u = x - i;
            position = Vector3.Lerp(positions[i], positions[i + 1], u);
            tangent = Vector3.Slerp(tangents[i], tangents[i + 1], u).normalized;
            kappa = Mathf.Lerp(curvatures[i], curvatures[i + 1], u);
            altitude = Mathf.Lerp(altitudes[i], altitudes[i + 1], u);
            speed = Mathf.Lerp(speeds[i], speeds[i + 1], u);
            ground = Mathf.Lerp(grounds[i], grounds[i + 1], u);
        }

        /// <summary>Наклон траектории dy/ds на длине s (по профилю высоты).</summary>
        public float Slope(float s)
        {
            int i = Mathf.Clamp(Mathf.FloorToInt(s / Step), 0, Count - 2);
            return (altitudes[i + 1] - altitudes[i]) / Step;
        }

        public float MaxAbsBankDegrees(out float atS)
        {
            float best = 0f;
            atS = 0f;
            for (int k = 0; k < Count; k++)
            {
                float b = Mathf.Abs(FlightMath.BankRadians(speeds[k], curvatures[k])) * Mathf.Rad2Deg;
                if (b > best) { best = b; atS = k * Step; }
            }
            return best;
        }

        public Vector3 PositionAt(int k) => positions[k];
        public float AltitudeAt(int k) => altitudes[k];
        public float GroundAt(int k) => grounds[k];
        public float SpeedAt(int k) => speeds[k];
        public float CurvatureAt(int k) => curvatures[k];
    }
}
