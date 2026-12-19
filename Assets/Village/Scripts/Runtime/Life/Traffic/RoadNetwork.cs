using System;
using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Дорожная сеть деревни — граф из полилиний дорог (мировые координаты, их передаёт сборщик сцены).
    /// Каждая вершина полилинии — узел; полилинии режутся в Т-образных примыканиях (конец одной дороги лежит
    /// на отрезке другой), узлы ближе 1,5 м сливаются. Маршрут — Дейкстра по длинам рёбер от проекции
    /// старта до проекции финиша; затем ось сдвигается вправо на четверть ширины дороги (правостороннее
    /// движение). Однополосные проезды (ширина &lt; 5 м: весовая, заправка) едут по оси.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class RoadNetwork : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.RoadNetwork.FindPath");
        public static RoadNetwork Instance { get; private set; }

        [Serializable]
        public sealed class Polyline
        {
            public string name;
            public float width = 7f;
            public Vector3[] points;
        }

        public List<Polyline> roads = new();
        [Tooltip("Узлы ближе этого расстояния сливаются, м.")]
        public float mergeDistance = 1.5f;

        struct Edge
        {
            public int a, b;
            public float length, width;
        }

        readonly List<Vector3> nodes = new();
        readonly List<Edge> edges = new();
        readonly List<List<int>> adjacency = new();   // индексы рёбер у узла
        bool built;

        public int NodeCount { get { Build(); return nodes.Count; } }
        public int EdgeCount { get { Build(); return edges.Count; } }

        void Awake()
        {
            Instance = this;
            Build();
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        /// <summary>Строит граф (повторный вызов — только после Rebuild()).</summary>
        public void Build()
        {
            if (built) return;
            built = true;
            nodes.Clear();
            edges.Clear();
            adjacency.Clear();

            // 1. Точки разреза каждой полилинии: свои вершины + вершины других полилиний, лежащие на её отрезках.
            foreach (var road in roads)
            {
                if (road.points == null || road.points.Length < 2) continue;
                for (int i = 0; i < road.points.Length - 1; i++)
                {
                    Vector3 a = Flat(road.points[i]), b = Flat(road.points[i + 1]);
                    var cuts = new List<(float t, Vector3 p)> { (0f, a), (1f, b) };
                    Vector3 ab = b - a;
                    foreach (var other in roads)
                    {
                        if (other == road || other.points == null) continue;
                        foreach (var q0 in other.points)
                        {
                            Vector3 q = Flat(q0);
                            float t = Vector3.Dot(q - a, ab) / ab.sqrMagnitude;
                            if (t <= 0.001f || t >= 0.999f) continue;
                            if ((a + ab * t - q).sqrMagnitude < mergeDistance * mergeDistance) cuts.Add((t, a + ab * t));
                        }
                    }
                    cuts.Sort((x, y) => x.t.CompareTo(y.t));
                    for (int c = 0; c < cuts.Count - 1; c++)
                    {
                        int na = NodeAt(cuts[c].p), nb = NodeAt(cuts[c + 1].p);
                        if (na == nb) continue;
                        AddEdge(na, nb, road.width);
                    }
                }
            }
        }

        public void Rebuild()
        {
            built = false;
            Build();
        }

        static Vector3 Flat(Vector3 p) => new(p.x, 0f, p.z);

        int NodeAt(Vector3 p)
        {
            for (int i = 0; i < nodes.Count; i++)
                if ((nodes[i] - p).sqrMagnitude < mergeDistance * mergeDistance) return i;
            nodes.Add(p);
            adjacency.Add(new List<int>());
            return nodes.Count - 1;
        }

        void AddEdge(int a, int b, float width)
        {
            foreach (int e in adjacency[a])
                if ((edges[e].a == a && edges[e].b == b) || (edges[e].a == b && edges[e].b == a)) return;
            edges.Add(new Edge { a = a, b = b, length = Vector3.Distance(nodes[a], nodes[b]), width = width });
            adjacency[a].Add(edges.Count - 1);
            adjacency[b].Add(edges.Count - 1);
        }

        /// <summary>Ближайшая к точке позиция на сети: ребро и параметр t вдоль него (0 — узел a, 1 — узел b).</summary>
        public bool Nearest(Vector3 p, out int edge, out float t, out Vector3 onRoad)
        {
            Build();
            p = Flat(p);
            edge = -1;
            t = 0f;
            onRoad = p;
            float best = float.MaxValue;
            for (int i = 0; i < edges.Count; i++)
            {
                Vector3 a = nodes[edges[i].a], ab = nodes[edges[i].b] - a;
                float u = Mathf.Clamp01(Vector3.Dot(p - a, ab) / ab.sqrMagnitude);
                Vector3 q = a + ab * u;
                float d = (q - p).sqrMagnitude;
                if (d < best) { best = d; edge = i; t = u; onRoad = q; }
            }
            return edge >= 0;
        }

        /// <summary>
        /// Маршрут по дорогам от from до to (обе точки проецируются на ближайшие рёбра). Результат — ось
        /// дороги, уже сдвинутая на правую полосу. Пустой список, если сети нет.
        /// </summary>
        public List<Vector3> FindPath(Vector3 from, Vector3 to)
        {
            using (Marker.Auto())
            {
                var axis = new List<Vector3>();
                var widths = new List<float>();
                if (!Nearest(from, out int e0, out float t0, out Vector3 p0) || !Nearest(to, out int e1, out float t1, out Vector3 p1))
                    return axis;

                if (e0 == e1)
                {
                    axis.Add(p0);
                    axis.Add(p1);
                    widths.Add(edges[e0].width);
                    widths.Add(edges[e0].width);
                    return RoadPath.OffsetRight(axis, Lanes(widths));
                }

                // Дейкстра: виртуальный старт S (индекс n) и финиш F (n + 1) поверх узлов графа.
                int n = nodes.Count, start = n, finish = n + 1;
                var dist = new float[n + 2];
                var prev = new int[n + 2];
                var prevWidth = new float[n + 2];
                var done = new bool[n + 2];
                for (int i = 0; i < dist.Length; i++) { dist[i] = float.MaxValue; prev[i] = -1; }
                dist[start] = 0f;
                Edge E0 = edges[e0], E1 = edges[e1];

                while (true)
                {
                    int u = -1;
                    float best = float.MaxValue;
                    for (int i = 0; i < dist.Length; i++)
                        if (!done[i] && dist[i] < best) { best = dist[i]; u = i; }
                    if (u < 0 || u == finish) break;
                    done[u] = true;

                    if (u == start)
                    {
                        Relax(start, E0.a, t0 * E0.length, E0.width);
                        Relax(start, E0.b, (1f - t0) * E0.length, E0.width);
                        continue;
                    }
                    foreach (int ei in adjacency[u])
                    {
                        var e = edges[ei];
                        Relax(u, e.a == u ? e.b : e.a, e.length, e.width);
                    }
                    // С ребра финиша можно сойти в точку финиша.
                    if (u == E1.a) Relax(u, finish, t1 * E1.length, E1.width);
                    if (u == E1.b) Relax(u, finish, (1f - t1) * E1.length, E1.width);
                }

                void Relax(int u, int v, float w, float width)
                {
                    if (done[v] || dist[u] + w >= dist[v]) return;
                    dist[v] = dist[u] + w;
                    prev[v] = u;
                    prevWidth[v] = width;
                }

                if (prev[finish] < 0) return axis;
                var chain = new List<int>();
                for (int v = finish; v >= 0; v = prev[v]) chain.Add(v);
                chain.Reverse();
                for (int i = 0; i < chain.Count; i++)
                {
                    int v = chain[i];
                    axis.Add(v == start ? p0 : v == finish ? p1 : nodes[v]);
                    widths.Add(i + 1 < chain.Count ? prevWidth[chain[i + 1]] : prevWidth[v]);
                }
                Simplify(axis, widths);
                return RoadPath.OffsetRight(axis, Lanes(widths));
            }
        }

        /// <summary>Смещение полосы от оси: четверть ширины дороги, у однополосных проездов — 0.</summary>
        static List<float> Lanes(List<float> widths)
        {
            var lanes = new List<float>(widths.Count);
            foreach (float w in widths) lanes.Add(w >= 5f ? w * 0.25f : 0f);
            return lanes;
        }

        static void Simplify(List<Vector3> pts, List<float> widths)
        {
            for (int i = pts.Count - 1; i > 0; i--)
                if ((pts[i] - pts[i - 1]).sqrMagnitude < 0.25f)
                {
                    // Отрезок i-1 → i нулевой: ширина следующего отрезка переходит к точке i-1.
                    if (i < pts.Count - 1) widths[i - 1] = widths[i];
                    pts.RemoveAt(i);
                    widths.RemoveAt(i);
                }
        }

        /// <summary>Длина маршрута по оси (для оценок времени пути).</summary>
        public static float Length(List<Vector3> pts)
        {
            float s = 0f;
            for (int i = 1; i < pts.Count; i++) s += Vector3.Distance(pts[i - 1], pts[i]);
            return s;
        }

#if UNITY_EDITOR
        void OnDrawGizmosSelected()
        {
            built = false;
            Build();
            Gizmos.color = Color.yellow;
            float y = Terrain.activeTerrain != null ? Terrain.activeTerrain.GetPosition().y + 21f : 21f;
            foreach (var e in edges)
                Gizmos.DrawLine(nodes[e.a] + Vector3.up * y, nodes[e.b] + Vector3.up * y);
            Gizmos.color = Color.cyan;
            foreach (var p in nodes) Gizmos.DrawSphere(p + Vector3.up * y, 1.2f);
        }
#endif
    }
}
