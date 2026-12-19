using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Construction
{
    /// <summary>
    /// Куча грунта — поле высот h(i, j) поверх террейна на сетке с шагом Δ (по умолчанию 0,5 м). Объём кучи
    /// V = Σ h·Δ² — все операции (насыпать, зачерпнуть, срезать отвалом) только ПЕРЕНОСЯТ объём, поэтому масса
    /// сохраняется. После каждой правки работает «осыпание»: соседние узлы не могут отличаться по высоте больше,
    /// чем на Δ·tg φ (φ — угол естественного откоса, ~35° для сухого грунта); излишек делится пополам между
    /// соседями — так любая насыпь сама оплывает в конус/вал с правильным откосом.
    /// Объект стоит в минимальном углу прямоугольника (мировые оси), меш и MeshCollider пересобираются при правках
    /// (меш не чаще 10 раз/с, коллайдер — 2 раза/с).
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class SoilHeap : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Construction.SoilHeap");
        static readonly List<SoilHeap> all = new();
        public static IReadOnlyList<SoilHeap> All => all;

        public string displayName = "Куча грунта";
        public Terrain terrain;
        [Tooltip("Размер по мировым X × Z от позиции объекта, м.")]
        public Vector2 size = new(30f, 16f);
        public float cell = 0.5f;
        [Tooltip("Угол естественного откоса, градусы.")]
        public float reposeDeg = 35f;
        public Material material;
        [Header("Отвал-вал (ручной грунт)")]
        [Tooltip("Предельная высота насыпи для Pour, м (0 — без предела, конус).")]
        public float maxHeight;
        [Tooltip("Полудлина гребня вала вдоль мировой X для Pour, м (0 — усечённый конус).")]
        public float ridgeHalfLength;
        [Header("Начальная насыпь")]
        public float initialVolume;
        [Tooltip("Центр начальной насыпи от угла кучи (локальные X, Z), м.")]
        public Vector2 initialCenter = new(15f, 8f);

        public int NodesX => nx;
        public int NodesZ => nz;
        public float Volume { get; private set; }
        public float CellArea => cell * cell;

        [System.NonSerialized] float[] h, ground;
        [System.NonSerialized] int nx, nz;
        [System.NonSerialized] Mesh mesh;
        [System.NonSerialized] MeshCollider meshCollider;
        [System.NonSerialized] Vector3[] vertices;
        [System.NonSerialized] bool meshDirty, colliderDirty, ready;
        [System.NonSerialized] float meshTimer, colliderTimer;
        [System.NonSerialized] int di0, dj0, di1, dj1;      // прямоугольник правок для осыпания (пусто: di0 > di1)

        void Awake() => Init();

        void OnEnable() => all.Add(this);
        void OnDisable() => all.Remove(this);

        void OnDestroy()
        {
            if (mesh != null) { if (Application.isPlaying) Destroy(mesh); else DestroyImmediate(mesh); }
        }

        /// <summary>Создаёт сетку, меш и коллайдер (вызывается в Awake; повторный вызов ничего не делает).</summary>
        public void Init()
        {
            if (ready) return;
            ready = true;
            if (terrain == null) terrain = Terrain.activeTerrain;
            transform.rotation = Quaternion.identity;
            nx = Mathf.Max(3, Mathf.RoundToInt(size.x / cell) + 1);
            nz = Mathf.Max(3, Mathf.RoundToInt(size.y / cell) + 1);
            h = new float[nx * nz];
            ground = new float[nx * nz];
            Vector3 o = transform.position;
            for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                var p = new Vector3(o.x + i * cell, 0f, o.z + j * cell);
                float y = terrain != null ? terrain.SampleHeight(p) + terrain.GetPosition().y : o.y;
                ground[j * nx + i] = y - o.y;
            }
            BuildMesh();
            ClearDirty();
            if (initialVolume > 0f)
            {
                var c = o + new Vector3(initialCenter.x, 0f, initialCenter.y);
                if (maxHeight > 0f) Pour(c, initialVolume);
                else
                {
                    Deposit(c, initialVolume, ConstructionMath.ConeRadius(initialVolume, reposeDeg));
                    Relax(24);
                }
            }
            FlushMesh(true);
        }

        // ---------- Запросы ----------

        public bool ContainsXZ(Vector3 world, float margin = 0f)
        {
            Vector3 p = world - transform.position;
            return p.x >= -margin && p.z >= -margin && p.x <= size.x + margin && p.z <= size.y + margin;
        }

        /// <summary>Высота поверхности кучи (террейн + насыпь) в мировой точке, билинейно.</summary>
        public float SurfaceY(Vector3 world)
        {
            Vector3 p = world - transform.position;
            float fx = Mathf.Clamp(p.x / cell, 0f, nx - 1.001f), fz = Mathf.Clamp(p.z / cell, 0f, nz - 1.001f);
            int i = (int)fx, j = (int)fz;
            float tx = fx - i, tz = fz - j;
            float a = S(i, j), b = S(i + 1, j), c = S(i, j + 1), d = S(i + 1, j + 1);
            return transform.position.y + Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), tz);
        }

        /// <summary>Толщина насыпи в точке, м.</summary>
        public float DepthAt(Vector3 world)
        {
            var (i, j) = Index(world);
            return h[j * nx + i];
        }

        float S(int i, int j) => ground[j * nx + i] + h[j * nx + i];

        (int, int) Index(Vector3 world)
        {
            Vector3 p = world - transform.position;
            return (Mathf.Clamp(Mathf.RoundToInt(p.x / cell), 1, nx - 2), Mathf.Clamp(Mathf.RoundToInt(p.z / cell), 1, nz - 2));
        }

        Vector3 Node(int i, int j) => transform.position + new Vector3(i * cell, ground[j * nx + i] + h[j * nx + i], j * cell);

        static bool InCircle(Vector3 node, Vector3 c, float r) => (node.x - c.x) * (node.x - c.x) + (node.z - c.z) * (node.z - c.z) <= r * r;

        /// <summary>Самая высокая точка насыпи в круге (для выбора места копания); false — насыпи толще minDepth там нет.</summary>
        public bool HighestPoint(Vector3 center, float radius, float minDepth, out Vector3 point, out float depth)
        {
            point = center;
            depth = 0f;
            float best = float.MinValue;
            Bounds(center, radius, out int i0, out int j0, out int i1, out int j1);
            for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                int k = j * nx + i;
                if (h[k] < minDepth) continue;
                var n = Node(i, j);
                if (!InCircle(n, center, radius)) continue;
                if (n.y > best) { best = n.y; point = n; depth = h[k]; }
            }
            return best > float.MinValue;
        }

        /// <summary>Объём насыпи в круге, м³.</summary>
        public float VolumeInCircle(Vector3 center, float radius)
        {
            float v = 0f;
            Bounds(center, radius, out int i0, out int j0, out int i1, out int j1);
            for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
                if (InCircle(Node(i, j), center, radius)) v += h[j * nx + i];
            return v * CellArea;
        }

        /// <summary>Центр масс насыпи (мировой) — Σ h·x / Σ h.</summary>
        public Vector3 CenterOfMass()
        {
            double sx = 0, sz = 0, sh = 0;
            for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                float v = h[j * nx + i];
                sx += v * i; sz += v * j; sh += v;
            }
            if (sh < 1e-6) return transform.position + new Vector3(size.x * 0.5f, 0f, size.y * 0.5f);
            var p = transform.position + new Vector3((float)(sx / sh) * cell, 0f, (float)(sz / sh) * cell);
            p.y = SurfaceY(p);
            return p;
        }

        void Bounds(Vector3 c, float r, out int i0, out int j0, out int i1, out int j1)
        {
            Vector3 p = c - transform.position;
            i0 = Mathf.Clamp(Mathf.FloorToInt((p.x - r) / cell), 1, nx - 2);
            i1 = Mathf.Clamp(Mathf.CeilToInt((p.x + r) / cell), 1, nx - 2);
            j0 = Mathf.Clamp(Mathf.FloorToInt((p.z - r) / cell), 1, nz - 2);
            j1 = Mathf.Clamp(Mathf.CeilToInt((p.z + r) / cell), 1, nz - 2);
        }

        // ---------- Правки (только перенос объёма) ----------

        /// <summary>
        /// Насыпать объём V конусом радиуса r: вес узла w = 1 − d/r, приращение Δh = V·w / (Σw·Δ²).
        /// Точка вне кучи прижимается внутрь (на рамку из одного узла насыпь не ложится — край меша на земле).
        /// </summary>
        public void Deposit(Vector3 world, float volume, float radius = 0.8f)
        {
            if (volume <= 0f || h == null) return;
            using (Marker.Auto())
            {
                Vector3 o = transform.position;
                world.x = Mathf.Clamp(world.x, o.x + 2f * cell, o.x + size.x - 2f * cell);
                world.z = Mathf.Clamp(world.z, o.z + 2f * cell, o.z + size.y - 2f * cell);
                radius = Mathf.Max(radius, cell * 1.01f);
                Bounds(world, radius, out int i0, out int j0, out int i1, out int j1);
                float sum = 0f;
                for (int pass = 0; pass < 2; pass++)
                for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    float dx = o.x + i * cell - world.x, dz = o.z + j * cell - world.z;
                    float w = 1f - Mathf.Sqrt(dx * dx + dz * dz) / radius;
                    if (w <= 0f) continue;
                    if (pass == 0) sum += w;
                    else h[j * nx + i] += volume * w / (sum * CellArea);
                }
                if (sum <= 0f)
                {
                    var (ci, cj) = Index(world);
                    h[cj * nx + ci] += volume / CellArea;
                }
                Volume += volume;
                MarkDirty(i0, j0, i1, j1);
            }
        }

        /// <summary>
        /// Отсыпать объём V валом (так грунт кладут на стройке): поверхность насыпи не выше огибающей
        /// e(d) = min(H, (R − d)·tg φ), где d — расстояние от узла до гребня (отрезок длиной 2L вдоль X с центром
        /// center), H = maxHeight, φ — угол откоса. Новый грунт заполняет зазор max(0, e − h) — сначала ямы от
        /// ковша, потом наращивает вал в длину и ширину. Радиус R ищется бисекцией (отсыпано(R) растёт с R),
        /// затем приращения масштабируются на V / отсыпано — объём сохраняется точно. Если вал упёрся в края
        /// поля, остаток насыпается конусом (Deposit). Без maxHeight — обычный конус.
        /// </summary>
        public void Pour(Vector3 center, float volume)
        {
            if (volume <= 0f || h == null) return;
            if (maxHeight <= 0f)
            {
                Deposit(center, volume, ConstructionMath.ConeRadius(volume, reposeDeg));
                return;
            }
            using (Marker.Auto())
            {
                Vector3 o = transform.position;
                float cx = center.x - o.x, cz = center.z - o.z;
                float tan = Mathf.Tan(reposeDeg * Mathf.Deg2Rad);
                // Расстояние до гребня у каждого узла (рамка из одного узла не трогается — край меша на земле).
                var dist = new float[nx * nz];
                for (int j = 0; j < nz; j++)
                for (int i = 0; i < nx; i++)
                {
                    float dx = Mathf.Max(0f, Mathf.Abs(i * cell - cx) - ridgeHalfLength), dz = j * cell - cz;
                    dist[j * nx + i] = Mathf.Sqrt(dx * dx + dz * dz);
                }
                float Added(float r)
                {
                    float sum = 0f;
                    for (int j = 1; j < nz - 1; j++)
                    for (int i = 1; i < nx - 1; i++)
                    {
                        int k = j * nx + i;
                        float e = Mathf.Min(maxHeight, (r - dist[k]) * tan);
                        if (e > h[k]) sum += e - h[k];
                    }
                    return sum * CellArea;
                }
                float lo = 0f, hi = Mathf.Sqrt(size.x * size.x + size.y * size.y);
                float full = Added(hi);
                float rest = 0f;
                if (full < volume) rest = volume - full;
                else
                    for (int it = 0; it < 32; it++)
                    {
                        float mid = 0.5f * (lo + hi);
                        if (Added(mid) < volume) lo = mid; else hi = mid;
                    }
                float added = Added(hi);
                float scale = added > 1e-6f ? Mathf.Min(1f, (volume - rest) / added) : 0f;
                for (int j = 1; j < nz - 1; j++)
                for (int i = 1; i < nx - 1; i++)
                {
                    int k = j * nx + i;
                    float e = Mathf.Min(maxHeight, (hi - dist[k]) * tan);
                    if (e > h[k]) h[k] += (e - h[k]) * scale;
                }
                Volume += added * scale;
                MarkDirty(1, 1, nx - 2, nz - 2);
                if (rest > 0f) Deposit(center, rest, ConstructionMath.ConeRadius(rest, reposeDeg));
            }
        }

        /// <summary>Зачерпнуть до maxVolume из круга: с каждого узла снимается одна и та же доля его толщины. Возвращает взятое.</summary>
        public float Scoop(Vector3 center, float radius, float maxVolume)
        {
            if (maxVolume <= 0f || h == null) return 0f;
            using (Marker.Auto())
            {
                float available = VolumeInCircle(center, radius);
                if (available <= 1e-4f) return 0f;
                float k = Mathf.Min(1f, maxVolume / available);
                Bounds(center, radius, out int i0, out int j0, out int i1, out int j1);
                for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                    if (InCircle(Node(i, j), center, radius)) h[j * nx + i] *= 1f - k;
                float taken = available * k;
                Volume -= taken;
                MarkDirty(i0, j0, i1, j1);
                return taken;
            }
        }

        /// <summary>
        /// Отвал бульдозера. Кромка — отрезок длины 2·halfWidth с центром edge, «вперёд» — forward (горизонтально).
        /// Всё, что в полосе перед кромкой выше уровня cutY, срезается и перекладывается дальше вперёд (полоса
        /// 0,55…1,2 м перед кромкой) — получается «призма волочения», которая едет перед отвалом. Объём не теряется.
        /// Возвращает срезанный за шаг объём, м³.
        /// </summary>
        public float Cut(Vector3 edge, Vector3 forward, float halfWidth, float cutY)
        {
            if (h == null) return 0f;
            using (Marker.Auto())
            {
                forward.y = 0f;
                forward.Normalize();
                var right = new Vector3(forward.z, 0f, -forward.x);
                Bounds(edge + forward * 0.6f, halfWidth + 1.5f, out int i0, out int j0, out int i1, out int j1);
                float baseY = transform.position.y, cut = 0f;
                int targets = 0;
                for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    int k = j * nx + i;
                    var rel = new Vector3(i * cell, 0f, j * cell) + transform.position - edge;
                    rel.y = 0f;
                    float along = Vector3.Dot(rel, forward), lat = Vector3.Dot(rel, right);
                    if (Mathf.Abs(lat) > halfWidth) continue;
                    if (along >= 0.55f && along <= 1.2f) { targets++; continue; }
                    if (along < -0.4f || along > 0.45f || h[k] <= 0f) continue;
                    float excess = baseY + ground[k] + h[k] - cutY;
                    if (excess <= 0f) continue;
                    float take = Mathf.Min(h[k], excess);
                    h[k] -= take;
                    cut += take;
                }
                if (cut <= 0f) return 0f;
                float cutVolume = cut * CellArea;
                if (targets == 0)
                {
                    Volume -= cutVolume;                         // Deposit вернёт этот объём (прижмёт внутрь кучи)
                    Deposit(edge + forward * 0.9f, cutVolume, halfWidth);
                    return cutVolume;
                }
                float add = cut / targets;
                for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    var rel = new Vector3(i * cell, 0f, j * cell) + transform.position - edge;
                    rel.y = 0f;
                    float along = Vector3.Dot(rel, forward), lat = Vector3.Dot(rel, right);
                    if (Mathf.Abs(lat) <= halfWidth && along >= 0.55f && along <= 1.2f) h[j * nx + i] += add;
                }
                MarkDirty(i0, j0, i1, j1);
                return cutVolume;
            }
        }

        // ---------- Осыпание ----------

        void MarkDirty(int i0, int j0, int i1, int j1)
        {
            if (di0 > di1) { di0 = i0; dj0 = j0; di1 = i1; dj1 = j1; }
            else
            {
                di0 = Mathf.Min(di0, i0); dj0 = Mathf.Min(dj0, j0);
                di1 = Mathf.Max(di1, i1); dj1 = Mathf.Max(dj1, j1);
            }
            meshDirty = colliderDirty = true;
        }

        void ClearDirty()
        {
            di0 = dj0 = 1;
            di1 = dj1 = 0;
        }

        /// <summary>
        /// Осыпание по углу откоса: для пары соседей с перепадом поверхности Δ &gt; Δmax = cell·tg φ сверху вниз
        /// переносится (Δ − Δmax)/4 (не больше, чем есть насыпи). Узлы рамки — «стенка»: в них грунт не уходит.
        /// passes проходов по прямоугольнику правок, который расширяется на узел за проход.
        /// </summary>
        public bool Relax(int passes = 3)
        {
            if (di0 > di1) return false;
            using (Marker.Auto())
            {
                bool any = false;
                float maxDiff = cell * Mathf.Tan(reposeDeg * Mathf.Deg2Rad);
                for (int pass = 0; pass < passes; pass++)
                {
                    di0 = Mathf.Max(1, di0 - 1); dj0 = Mathf.Max(1, dj0 - 1);
                    di1 = Mathf.Min(nx - 2, di1 + 1); dj1 = Mathf.Min(nz - 2, dj1 + 1);
                    bool moved = false;
                    for (int j = dj0; j <= dj1; j++)
                    for (int i = di0; i <= di1; i++)
                    {
                        if (i + 1 <= nx - 2) moved |= Pair(j * nx + i, j * nx + i + 1, maxDiff);
                        if (j + 1 <= nz - 2) moved |= Pair(j * nx + i, (j + 1) * nx + i, maxDiff);
                    }
                    any |= moved;
                    if (!moved) break;
                }
                if (any) meshDirty = colliderDirty = true;
                return any;
            }
        }

        bool Pair(int a, int b, float maxDiff)
        {
            float d = ground[a] + h[a] - ground[b] - h[b];
            if (d > maxDiff && h[a] > 0f)
            {
                float m = Mathf.Min(h[a], (d - maxDiff) * 0.25f);
                h[a] -= m; h[b] += m;
                return true;
            }
            if (-d > maxDiff && h[b] > 0f)
            {
                float m = Mathf.Min(h[b], (-d - maxDiff) * 0.25f);
                h[b] -= m; h[a] += m;
                return true;
            }
            return false;
        }

        // ---------- Меш ----------

        void BuildMesh()
        {
            mesh = new Mesh { name = "SoilHeap_" + displayName };
            mesh.MarkDynamic();
            vertices = new Vector3[nx * nz];
            var uv = new Vector2[nx * nz];
            var tris = new int[(nx - 1) * (nz - 1) * 6];
            int t = 0;
            for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                int k = j * nx + i;
                uv[k] = new Vector2(i * cell, j * cell);
                if (i == nx - 1 || j == nz - 1) continue;
                tris[t++] = k; tris[t++] = k + nx; tris[t++] = k + 1;
                tris[t++] = k + 1; tris[t++] = k + nx; tris[t++] = k + nx + 1;
            }
            FillVertices();
            mesh.vertices = vertices;
            mesh.uv = uv;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            var filter = GetComponent<MeshFilter>();
            if (filter == null) filter = gameObject.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            var renderer = GetComponent<MeshRenderer>();
            if (renderer == null) renderer = gameObject.AddComponent<MeshRenderer>();
            if (material != null) renderer.sharedMaterial = material;
            meshCollider = GetComponent<MeshCollider>();
            if (meshCollider == null) meshCollider = gameObject.AddComponent<MeshCollider>();
            meshCollider.sharedMesh = mesh;
        }

        void FillVertices()
        {
            for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                int k = j * nx + i;
                // Узлы без насыпи — чуть под землёй: террейн их закрывает, а склоны кучи «врастают» в грунт.
                float y = ground[k] + h[k] + (h[k] > 0.01f ? 0.02f : -0.06f);
                vertices[k] = new Vector3(i * cell, y, j * cell);
            }
        }

        /// <summary>Применяет накопленные правки к мешу (и коллайдеру, если force или прошло 0,5 с).</summary>
        public void FlushMesh(bool force)
        {
            if (mesh == null) return;
            if (meshDirty)
            {
                meshDirty = false;
                FillVertices();
                mesh.vertices = vertices;
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
            }
            if (colliderDirty && (force || colliderTimer <= 0f))
            {
                colliderDirty = false;
                colliderTimer = 0.5f;
                meshCollider.sharedMesh = null;
                meshCollider.sharedMesh = mesh;
            }
        }

        void Update()
        {
            using (Marker.Auto())
            {
                float dt = Time.deltaTime;
                colliderTimer -= dt;
                meshTimer -= dt;
                // Прямоугольник осыпания сбрасываем, когда склоны успокоились (Relax больше ничего не двигает).
                if (di0 <= di1 && !Relax(3)) ClearDirty();
                if (meshTimer > 0f) return;
                meshTimer = 0.1f;
                FlushMesh(false);
            }
        }

        // ---------- Сохранение ----------

        /// <summary>Толщины насыпи (мм, целые — компактно для JSON).</summary>
        public int[] CaptureHeights()
        {
            var r = new int[h.Length];
            for (int k = 0; k < h.Length; k++) r[k] = Mathf.RoundToInt(h[k] * 1000f);
            return r;
        }

        public void RestoreHeights(int[] mm)
        {
            if (mm == null || h == null || mm.Length != h.Length) return;
            float v = 0f;
            for (int k = 0; k < h.Length; k++) { h[k] = mm[k] * 0.001f; v += h[k]; }
            Volume = v * CellArea;
            meshDirty = colliderDirty = true;
            ClearDirty();
            FlushMesh(true);
        }
    }
}
