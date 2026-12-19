using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Village.Field
{
    /// <summary>
    /// Растения на участке: пучок-меш 1×1 м на каждые 2×2 клетки маски, где засеяно (не убрано), рисуется
    /// Graphics.RenderMeshInstanced без GameObject'ов. Матрица пучка — TRS(центр + сдвиг, поворот, масштаб):
    /// высота = высота стадии × (0,85…1,15), поворот и сдвиг — из хеша индекса (стабильны между перестройками).
    /// Участок порезан на куски 16×16 м: кусок рисуется, если его AABB в пирамиде камеры и ближе drawDistance
    /// (дальше видна «зелень» подложки). Перестройка матриц — при смене стадии целиком, при изменении маски —
    /// только задетые куски (у каждого куска фиксированное место в буфере).
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class FieldCrop : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Field.Crop");
        static readonly Plane[] planes = new Plane[6];

        public Mesh tuft;
        [Tooltip("Материалы по стадиям: всходы/рост, начало созревания, спелость (URP Lit, instancing, Cull Off).")]
        public Material young, ripening, ripe;
        public float drawDistance = 140f;
        public float chunkMeters = 16f;
        [Tooltip("Высота пучка по стадиям роста: всходы, рост1, рост2, рост3, созрело (м).")]
        public float[] heights = { 0.12f, 0.35f, 0.6f, 0.85f, 0.9f };
        public bool castShadows;

        [System.NonSerialized] Matrix4x4[] matrices;
        [System.NonSerialized] int[] chunkStart, chunkCount;
        [System.NonSerialized] Bounds[] chunkBounds;
        [System.NonSerialized] int builtVersion = -1, chunksX, chunksZ, count, px, pz, tpc, cap;
        [System.NonSerialized] float step;
        [System.NonSerialized] float[] baseY;
        [System.NonSerialized] FieldStage builtStage = (FieldStage)(-1);
        [System.NonSerialized] FieldCycle field;
        [System.NonSerialized] Terrain terrain;

        public int InstanceCount => count;

        /// <summary>
        /// Вызывает FieldCycle (раз в 0,25 с). Смена стадии (другая высота) или force — перестройка всех кусков;
        /// изменение маски (сеялка, комбайн) — только кусков 16×16 м, задетых прямоугольником изменённых клеток:
        /// на поле 3,7 га это ~37 тыс. пучков, полная перестройка каждые 0,25 с давала бы рывки в несколько мс.
        /// </summary>
        public void Refresh(FieldCycle f, bool force)
        {
            field = f;
            if (force || f.Stage != builtStage || matrices == null)
            {
                Rebuild();
                return;
            }
            if (f.Mask.Version == builtVersion) return;
            using (Marker.Auto())
            {
                builtVersion = f.Mask.Version;
                if (!f.Mask.TakeDirty(out int i0, out int j0, out int i1, out int j1)) return;
                float h = Height(f.Stage);
                if (h <= 0f || tuft == null) return;
                // Клетки → пучки (2×2 клетки) → куски (tpc×tpc пучков).
                int cx0 = Mathf.Max(0, i0 / 2 / tpc), cx1 = Mathf.Min(chunksX - 1, i1 / 2 / tpc);
                int cz0 = Mathf.Max(0, j0 / 2 / tpc), cz1 = Mathf.Min(chunksZ - 1, j1 / 2 / tpc);
                for (int cz = cz0; cz <= cz1; cz++)
                for (int cx = cx0; cx <= cx1; cx++)
                    BuildChunk(cz * chunksX + cx, h);
            }
        }

        float Height(FieldStage s)
        {
            int k = (int)s - (int)FieldStage.Sprouts;
            if (k < 0) return 0f;
            return heights[Mathf.Min(k, heights.Length - 1)];
        }

        static uint Hash(uint x)
        {
            x ^= x >> 16; x *= 0x7feb352dU; x ^= x >> 15; x *= 0x846ca68bU; x ^= x >> 16;
            return x;
        }

        /// <summary>
        /// Полная перестройка. Раскладка буфера фиксированная: кусок c занимает [c·cap, c·cap + cap), cap = tpc²,
        /// поэтому кусок можно перестроить отдельно, не сдвигая остальные.
        /// </summary>
        void Rebuild()
        {
            using (Marker.Auto())
            {
                var mask = field.Mask;
                builtVersion = mask.Version;
                builtStage = field.Stage;
                mask.TakeDirty(out _, out _, out _, out _);
                if (terrain == null) terrain = Terrain.activeTerrain;
                px = mask.nx / 2;
                pz = mask.nz / 2;   // пучки 2×2 клетки
                step = mask.cell * 2f;
                tpc = Mathf.Max(1, Mathf.RoundToInt(chunkMeters / step));
                cap = tpc * tpc;
                chunksX = Mathf.Max(1, Mathf.CeilToInt(px / (float)tpc));
                chunksZ = Mathf.Max(1, Mathf.CeilToInt(pz / (float)tpc));
                int chunks = chunksX * chunksZ;
                if (chunkStart == null || chunkStart.Length != chunks)
                {
                    chunkStart = new int[chunks];
                    chunkCount = new int[chunks];
                    chunkBounds = new Bounds[chunks];
                    count = 0;
                }
                if (matrices == null || matrices.Length < chunks * cap) matrices = new Matrix4x4[Mathf.Max(1, chunks * cap)];
                if (baseY == null || baseY.Length != px * pz)
                {
                    baseY = new float[px * pz];
                    System.Array.Fill(baseY, float.NaN);
                }
                float h = Height(field.Stage);
                if (h <= 0f || tuft == null)
                {
                    System.Array.Clear(chunkCount, 0, chunkCount.Length);
                    count = 0;
                    return;
                }
                for (int c = 0; c < chunks; c++) BuildChunk(c, h);
            }
        }

        /// <summary>Матрицы одного куска: пучок там, где засеяно ≥ 2 клеток из 2×2.</summary>
        void BuildChunk(int c, float h)
        {
            var mask = field.Mask;
            int cx = c % chunksX, cz = c / chunksX;
            int start = c * cap, n = 0;
            chunkStart[c] = start;
            float ty = terrain != null ? terrain.GetPosition().y : 0f;
            var b = new Bounds();
            int i0 = cx * tpc, i1 = Mathf.Min(px, i0 + tpc);
            int j0 = cz * tpc, j1 = Mathf.Min(pz, j0 + tpc);
            for (int j = j0; j < j1; j++)
            for (int i = i0; i < i1; i++)
            {
                int sown = 0;
                for (int dj = 0; dj < 2; dj++)
                for (int di = 0; di < 2; di++)
                    if (FieldMask.State(mask.Get(i * 2 + di, j * 2 + dj)) == FieldMask.Sown) sown++;
                if (sown < 2) continue;
                uint r = Hash((uint)(j * 7919 + i * 104729 + 17));
                float jx = ((r & 255) / 255f - 0.5f) * 0.3f, jz = (((r >> 8) & 255) / 255f - 0.5f) * 0.3f;
                float yaw = ((r >> 16) & 255) / 255f * 360f;
                float s = 0.85f + ((r >> 24) & 255) / 255f * 0.3f;
                var p = new Vector3(mask.rect.xMin + (i + 0.5f) * step + jx, 0f, mask.rect.yMin + (j + 0.5f) * step + jz);
                int k = j * px + i;
                // Высота террейна под пучком не меняется — SampleHeight один раз на пучок.
                if (float.IsNaN(baseY[k])) baseY[k] = terrain != null ? terrain.SampleHeight(p) + ty : transform.position.y;
                p.y = baseY[k];
                matrices[start + n++] = Matrix4x4.TRS(p, Quaternion.Euler(0f, yaw, 0f), new Vector3(1.05f, h * s, 1.05f));
                if (n == 1) b = new Bounds(p, Vector3.one);
                else b.Encapsulate(p);
            }
            b.Expand(new Vector3(1.5f, h * 2.4f + 0.5f, 1.5f));
            b.center += Vector3.up * h * 0.5f;
            chunkBounds[c] = b;
            count += n - chunkCount[c];
            chunkCount[c] = n;
        }

        Material Current => field.Stage switch
        {
            FieldStage.Ripe => ripe != null ? ripe : young,
            FieldStage.Growth3 => ripening != null ? ripening : young,
            _ => young,
        };

        void LateUpdate()
        {
            if (field == null || count == 0 || tuft == null) return;
            var cam = Camera.main;
            if (cam == null) return;
            using (Marker.Auto())
            {
                var mat = Current;
                if (mat == null) return;
                GeometryUtility.CalculateFrustumPlanes(cam, planes);
                Vector3 eye = cam.transform.position;
                float d2 = drawDistance * drawDistance;
                var rp = new RenderParams(mat)
                {
                    layer = gameObject.layer,
                    shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                    receiveShadows = true,
                };
                for (int c = 0; c < chunkCount.Length; c++)
                {
                    int n = chunkCount[c];
                    if (n == 0) continue;
                    var b = chunkBounds[c];
                    if (b.SqrDistance(eye) > d2 || !GeometryUtility.TestPlanesAABB(planes, b)) continue;
                    rp.worldBounds = b;
                    Graphics.RenderMeshInstanced(rp, tuft, 0, matrices, n, chunkStart[c]);
                }
            }
        }
    }
}
