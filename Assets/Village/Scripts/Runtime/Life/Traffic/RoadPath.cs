using System.Collections.Generic;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Ломаная маршрута в плоскости XZ с накопленной длиной s: точка по длине пути, проекция машины на путь,
    /// дискретная кривизна. Высота (y) не хранится — машины ставит на землю террейн.
    /// </summary>
    public sealed class RoadPath
    {
        readonly List<Vector3> points = new();
        readonly List<float> cumulative = new();

        public int Count => points.Count;
        public float Length => cumulative.Count > 0 ? cumulative[^1] : 0f;
        public Vector3 this[int i] => points[i];
        public Vector3 End => points.Count > 0 ? points[^1] : Vector3.zero;

        public RoadPath() { }
        public RoadPath(IEnumerable<Vector3> pts) => AddRange(pts);

        public void Clear()
        {
            points.Clear();
            cumulative.Clear();
        }

        public void Add(Vector3 p)
        {
            p.y = 0f;
            if (points.Count > 0)
            {
                float d = Vector3.Distance(points[^1], p);
                if (d < 0.05f) return;
                cumulative.Add(cumulative[^1] + d);
            }
            else cumulative.Add(0f);
            points.Add(p);
        }

        public void AddRange(IEnumerable<Vector3> pts)
        {
            foreach (var p in pts) Add(p);
        }

        /// <summary>Индекс отрезка [i, i+1], на котором лежит длина s.</summary>
        public int SegmentAt(float s)
        {
            if (points.Count < 2) return 0;
            int lo = 0, hi = points.Count - 2;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (cumulative[mid] <= s) lo = mid; else hi = mid - 1;
            }
            return lo;
        }

        /// <summary>Точка пути на длине s (за концами — продолжение крайних отрезков).</summary>
        public Vector3 PointAt(float s)
        {
            if (points.Count == 0) return Vector3.zero;
            if (points.Count == 1) return points[0];
            int i = SegmentAt(Mathf.Clamp(s, 0f, Length));
            float len = cumulative[i + 1] - cumulative[i];
            float t = (s - cumulative[i]) / Mathf.Max(1e-4f, len);
            return Vector3.LerpUnclamped(points[i], points[i + 1], t);
        }

        public Vector3 DirectionAt(float s)
        {
            if (points.Count < 2) return Vector3.forward;
            int i = SegmentAt(Mathf.Clamp(s, 0f, Length));
            return (points[i + 1] - points[i]).normalized;
        }

        /// <summary>
        /// Проекция точки на путь: ищем ближайший отрезок в окне от подсказки hint (машина не «перепрыгивает»
        /// на соседнюю ветку пути, когда он проходит рядом сам с собой). Возвращает длину s.
        /// </summary>
        public float Project(Vector3 p, ref int hint, int window = 6)
        {
            p.y = 0f;
            if (points.Count < 2) return 0f;
            int from = Mathf.Max(0, hint - 1), to = Mathf.Min(points.Count - 2, hint + window);
            float best = float.MaxValue, bestS = cumulative[from];
            int bestI = hint;
            for (int i = from; i <= to; i++)
            {
                Vector3 a = points[i], ab = points[i + 1] - a;
                float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(1e-6f, ab.sqrMagnitude));
                float d = (a + ab * t - p).sqrMagnitude;
                if (d < best)
                {
                    best = d;
                    bestS = cumulative[i] + t * Mathf.Sqrt(ab.sqrMagnitude);
                    bestI = i;
                }
            }
            hint = bestI;
            return bestS;
        }

        /// <summary>
        /// Кривизна по трём точкам (окружность Менгера): κ = 4·S / (a·b·c), S — площадь треугольника
        /// P(s−h), P(s), P(s+h). Шаг h сглаживает излом ломаной так же, как его срезает pure pursuit.
        /// </summary>
        public float CurvatureAt(float s, float h)
        {
            Vector3 a = PointAt(s - h), b = PointAt(s), c = PointAt(s + h);
            return Menger(a, b, c);
        }

        public static float Menger(Vector3 a, Vector3 b, Vector3 c)
        {
            float ab = Vector3.Distance(a, b), bc = Vector3.Distance(b, c), ca = Vector3.Distance(c, a);
            float area2 = Mathf.Abs((b.x - a.x) * (c.z - a.z) - (b.z - a.z) * (c.x - a.x));   // 2S
            float denom = ab * bc * ca;
            return denom < 1e-5f ? 0f : 2f * area2 / denom;
        }

        /// <summary>
        /// Сдвиг ломаной вправо по ходу на offset[i] (правостороннее движение: полоса = ось + n·w/4).
        /// Нормаль вправо для направления (dx, dz) — (dz, −dx). В изломе — «митра»: биссектриса нормалей
        /// соседних отрезков с длиной offset / cos(β/2), чтобы полоса шла параллельно оси.
        /// </summary>
        public static List<Vector3> OffsetRight(IReadOnlyList<Vector3> pts, IReadOnlyList<float> offset)
        {
            var result = new List<Vector3>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                Vector3 nPrev = Vector3.zero, nNext = Vector3.zero;
                if (i > 0) nPrev = RightNormal(pts[i] - pts[i - 1]);
                if (i < pts.Count - 1) nNext = RightNormal(pts[i + 1] - pts[i]);
                float offPrev = i > 0 ? offset[i - 1] : offset[i];
                float offNext = offset[i];
                if (i == 0) { result.Add(pts[i] + nNext * offNext); continue; }
                if (i == pts.Count - 1) { result.Add(pts[i] + nPrev * offPrev); continue; }
                float off = Mathf.Max(offPrev, offNext);
                Vector3 m = nPrev + nNext;
                if (m.sqrMagnitude < 1e-4f) { result.Add(pts[i] + nNext * off); continue; }   // разворот на 180°
                m.Normalize();
                float cos = Mathf.Max(0.5f, Vector3.Dot(m, nNext));
                result.Add(pts[i] + m * (off / cos));
            }
            return result;
        }

        public static Vector3 RightNormal(Vector3 d)
        {
            d.y = 0f;
            d.Normalize();
            return new Vector3(d.z, 0f, -d.x);
        }
    }

    /// <summary>
    /// Математика машины (вынесена отдельно, чтобы проверять её без сцены).
    /// Кинематическая модель велосипеда для задней оси: ẋ = v cos θ, ż = v sin θ, θ̇ = v / L · tg δ
    /// (θ — курс от оси +X против часовой, L — база, δ — угол поворота передних колёс, δ &gt; 0 — влево).
    /// Pure pursuit: дуга через заднюю ось и точку на пути в ld впереди; α — угол между курсом и
    /// направлением на эту точку; кривизна дуги κ = 2 sin α / ld, отсюда δ = atg(2 L sin α / ld).
    /// </summary>
    public static class VehicleMath
    {
        /// <summary>Курс θ (рад, от +X против часовой) по направлению XZ.</summary>
        public static float Heading(Vector3 dir) => Mathf.Atan2(dir.z, dir.x);
        public static Vector3 Forward(float theta) => new(Mathf.Cos(theta), 0f, Mathf.Sin(theta));
        /// <summary>Unity-рыскание (град, от +Z по часовой) ↔ θ.</summary>
        public static float YawDegrees(float theta) => 90f - theta * Mathf.Rad2Deg;
        public static float ThetaFromYaw(float yawDeg) => (90f - yawDeg) * Mathf.Deg2Rad;

        /// <summary>
        /// Pure pursuit: угол поворота колёс δ = atan(2L·sin α / l_d) на точку target (α — угол на цель от курса).
        /// Цель позади (|α| > 90°): sin α → 0 при α → 180°, и машина ехала бы прямо, удаляясь от цели (так трактор
        /// с края поля уезжал за карту). Поэтому сзади берём sin α = ±1 — максимальная кривизна в сторону цели
        /// (разворот), знак — по α (ровно 180° — влево).
        /// </summary>
        public static float PurePursuit(Vector3 rearAxle, float theta, Vector3 target, float wheelbase, out float lookDistance) =>
            PurePursuit(rearAxle, theta, target, wheelbase, out lookDistance, out _);

        /// <summary>То же, плюс угол на цель α (рад, −π…π) — по нему сбрасывают скорость на развороте.</summary>
        public static float PurePursuit(Vector3 rearAxle, float theta, Vector3 target, float wheelbase, out float lookDistance, out float alpha)
        {
            Vector3 d = target - rearAxle;
            d.y = 0f;
            lookDistance = Mathf.Max(0.1f, d.magnitude);
            alpha = Mathf.DeltaAngle(theta * Mathf.Rad2Deg, Mathf.Atan2(d.z, d.x) * Mathf.Rad2Deg) * Mathf.Deg2Rad;
            float s = Mathf.Abs(alpha) > Mathf.PI * 0.5f ? (alpha >= 0f ? 1f : -1f) : Mathf.Sin(alpha);
            return Mathf.Atan2(2f * wheelbase * s, lookDistance);
        }

        /// <summary>
        /// Один шаг модели велосипеда (точное решение для постоянных v и δ — движение по дуге). За шаг курс
        /// меняется на Δθ = ω·dt, а точка проходит хорду длиной v·dt · sin(Δθ/2)/(Δθ/2) в направлении θ + Δθ/2.
        /// Эта форма устойчива и при почти прямом движении (в отличие от R·(sin θ₁ − sin θ) с огромным R).
        /// </summary>
        public static void Step(ref Vector3 rearAxle, ref float theta, float v, float delta, float wheelbase, float dt)
        {
            float dTheta = v / wheelbase * Mathf.Tan(delta) * dt;   // Δθ = θ̇·dt
            float half = dTheta * 0.5f;
            float chord = v * dt * (Mathf.Abs(half) < 1e-4f ? 1f : Mathf.Sin(half) / half);
            rearAxle += Forward(theta + half) * chord;
            theta = Mathf.Repeat(theta + dTheta + Mathf.PI, 2f * Mathf.PI) - Mathf.PI;   // держим θ в (−π, π]
        }

        /// <summary>
        /// Разворот «омега» с конца ряда (или прохода самолёта) E (курс f) в начало соседнего ряда S = E + n·w (курс −f), когда
        /// w &lt; 2R: дуга R в сторону от соседнего ряда, большая дуга R в обратную сторону, снова дуга R.
        /// Центры: C₁ = E − nR, C₃ = S + nR, средний C₂ касается обоих: |C₂C₁| = |C₂C₃| = 2R, отсюда
        /// C₂ = (C₁ + C₃)/2 + f·√(4R² − ((w + 2R)/2)²). Точки касания — середины отрезков между центрами.
        /// </summary>
        public static void OmegaTurn(Vector3 e, Vector3 f, Vector3 n, float w, float r, List<Vector3> output, float step = 1.5f)
        {
            Vector3 P(float x, float z) => e + f * x + n * z;   // локальные координаты (вперёд, вбок)
            if (w >= 2f * r)
            {
                // Широкий ряд: обычная петля-полуокружность радиуса w/2.
                float rr = w * 0.5f;
                int k = Mathf.Max(4, Mathf.CeilToInt(Mathf.PI * rr / step));
                for (int i = 1; i <= k; i++)
                {
                    float a = Mathf.PI * i / k;
                    output.Add(P(rr * Mathf.Sin(a), rr - rr * Mathf.Cos(a)));
                }
                return;
            }
            var c1 = new Vector2(0f, -r);
            var c3 = new Vector2(0f, w + r);
            float half = (w + 2f * r) * 0.5f;
            var c2 = new Vector2(Mathf.Sqrt(4f * r * r - half * half), w * 0.5f);
            Vector2 t1 = (c1 + c2) * 0.5f, t2 = (c2 + c3) * 0.5f;
            Arc(c1, new Vector2(0f, 0f), t1, false);
            Arc(c2, t1, t2, true);
            Arc(c3, t2, new Vector2(0f, w), false);

            void Arc(Vector2 c, Vector2 from, Vector2 to, bool ccw)
            {
                float a0 = Mathf.Atan2(from.y - c.y, from.x - c.x), a1 = Mathf.Atan2(to.y - c.y, to.x - c.x);
                float sweep = ccw ? a1 - a0 : a0 - a1;
                while (sweep <= 0f) sweep += 2f * Mathf.PI;
                int k = Mathf.Max(2, Mathf.CeilToInt(sweep * r / step));
                for (int i = 1; i <= k; i++)
                {
                    float a = a0 + (ccw ? 1f : -1f) * sweep * i / k;
                    output.Add(P(c.x + r * Mathf.Cos(a), c.y + r * Mathf.Sin(a)));
                }
            }
        }

        /// <summary>Скорость, допустимая в повороте кривизны κ при боковом ускорении aLat: v ≤ √(aLat / κ).</summary>
        public static float CornerSpeed(float kappa, float aLat) => kappa < 1e-4f ? float.MaxValue : Mathf.Sqrt(aLat / kappa);

        /// <summary>Скорость, с которой ещё можно успеть затормозить до v1 на дистанции d: v = √(v1² + 2ad).</summary>
        public static float BrakingSpeed(float v1, float distance, float decel) =>
            Mathf.Sqrt(v1 * v1 + 2f * decel * Mathf.Max(0f, distance));
    }
}
