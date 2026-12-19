using System;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Ось пути как сплайн Катмулла — Рома через контрольные точки, параметризованный длиной дуги s.
    /// Сплайн задаётся параметром t, а поезду нужен путь s (метры вдоль рельса): строим таблицу s(t)
    /// мелкими хордами (s ≈ Σ |P(t_k+1) − P(t_k)|) и обращаем её бинарным поиском — тогда «тележка на 3 м впереди»
    /// означает ровно 3 м по рельсу, а не 3 м по параметру t.
    /// </summary>
    [Serializable]
    public sealed class RailPath
    {
        [Tooltip("Контрольные точки оси (мир, высота — головка рельса), s = 0 в первой точке.")]
        public Vector3[] points;
        [Tooltip("Шаг таблицы длины дуги, м.")]
        public float step = 0.5f;

        [NonSerialized] float[] lutS;
        [NonSerialized] Vector3[] lutP;

        public float Length => Ready ? lutS[^1] : 0f;
        bool Ready => lutS != null && lutS.Length > 1;

        /// <summary>Строит таблицу длины дуги (вызывается один раз при старте).</summary>
        public void Build()
        {
            if (points == null || points.Length < 2) { lutS = null; return; }
            int segments = points.Length - 1;
            var s = new System.Collections.Generic.List<float>();
            var p = new System.Collections.Generic.List<Vector3>();
            s.Add(0f);
            p.Add(points[0]);
            for (int i = 0; i < segments; i++)
            {
                int n = Mathf.Max(2, Mathf.CeilToInt(Vector3.Distance(points[i], points[i + 1]) / Mathf.Max(0.05f, step)));
                for (int k = 1; k <= n; k++)
                {
                    var q = CatmullRom(i, k / (float)n);
                    s.Add(s[^1] + Vector3.Distance(p[^1], q));
                    p.Add(q);
                }
            }
            lutS = s.ToArray();
            lutP = p.ToArray();
        }

        /// <summary>
        /// Катмулл — Ром на отрезке P1→P2: P(t) = ½·[2P1 + (−P0 + P2)t + (2P0 − 5P1 + 4P2 − P3)t² + (−P0 + 3P1 − 3P2 + P3)t³].
        /// Крайние соседи достраиваются отражением (P−1 = 2P0 − P1).
        /// </summary>
        Vector3 CatmullRom(int i, float t)
        {
            Vector3 p1 = points[i], p2 = points[i + 1];
            Vector3 p0 = i > 0 ? points[i - 1] : 2f * p1 - p2;
            Vector3 p3 = i + 2 < points.Length ? points[i + 2] : 2f * p2 - p1;
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (3f * p1 - p0 - 3f * p2 + p3) * t3);
        }

        /// <summary>Точка и касательная (единичная, в сторону роста s) на расстоянии s по пути; за концами — продолжение по прямой.</summary>
        public void Evaluate(float s, out Vector3 position, out Vector3 tangent)
        {
            if (!Ready) Build();
            int last = lutS.Length - 1;
            if (s <= 0f)
            {
                tangent = (lutP[1] - lutP[0]).normalized;
                position = lutP[0] + tangent * s;
                return;
            }
            if (s >= lutS[last])
            {
                tangent = (lutP[last] - lutP[last - 1]).normalized;
                position = lutP[last] + tangent * (s - lutS[last]);
                return;
            }
            // Бинарный поиск отрезка таблицы: lutS[lo] ≤ s < lutS[lo + 1].
            int lo = 0, hi = last;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (lutS[mid] <= s) lo = mid; else hi = mid;
            }
            float u = (s - lutS[lo]) / Mathf.Max(1e-6f, lutS[hi] - lutS[lo]);
            position = Vector3.LerpUnclamped(lutP[lo], lutP[hi], u);
            tangent = (lutP[hi] - lutP[lo]).normalized;
        }

        public Vector3 Position(float s)
        {
            Evaluate(s, out var p, out _);
            return p;
        }

        /// <summary>Ближайшее к точке значение s (проекция на путь; по горизонтали).</summary>
        public float Project(Vector3 world)
        {
            if (!Ready) Build();
            float best = float.MaxValue, bestS = 0f;
            for (int i = 0; i + 1 < lutP.Length; i++)
            {
                Vector3 a = lutP[i], b = lutP[i + 1];
                Vector3 ab = b - a;
                ab.y = 0f;
                Vector3 aw = world - a;
                aw.y = 0f;
                float len2 = ab.sqrMagnitude;
                float t = len2 > 1e-8f ? Mathf.Clamp01(Vector3.Dot(aw, ab) / len2) : 0f;
                float d = (aw - ab * t).sqrMagnitude;
                if (d < best)
                {
                    best = d;
                    bestS = Mathf.Lerp(lutS[i], lutS[i + 1], t);
                }
            }
            return bestS;
        }
    }
}
