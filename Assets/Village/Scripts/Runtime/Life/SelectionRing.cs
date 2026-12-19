using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Светлое кольцо под ногами выбранного жителя (как в Sims). Плоский меш-кольцо с отдельным материалом
    /// (без MaterialPropertyBlock — не ломаем GPU Resident Drawer), следует за <see cref="Villager.Selected"/>.
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    [AutoStaticsCleanup]
    public sealed partial class SelectionRing : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.SelectionRing");

        public float lift = 0.05f;
        public float spinDegreesPerSecond = 40f;

        MeshRenderer meshRenderer;
        float angle;

        void Awake()
        {
            meshRenderer = GetComponent<MeshRenderer>();
            var filter = GetComponent<MeshFilter>();
            if (filter.sharedMesh == null) filter.sharedMesh = BuildMesh(0.42f, 0.55f, 40);
            meshRenderer.enabled = false;
        }

        void LateUpdate()
        {
            using var _ = Marker.Auto();
            var v = Villager.Selected;
            bool show = v != null && !v.Hidden;
            if (meshRenderer.enabled != show) meshRenderer.enabled = show;
            if (!show) return;
            angle = (angle + spinDegreesPerSecond * Time.unscaledDeltaTime) % 360f;
            var t = v.transform;
            transform.SetPositionAndRotation(t.position + Vector3.up * lift, Quaternion.Euler(0f, angle, 0f));
            float s = t.localScale.y;
            transform.localScale = new Vector3(s, 1f, s);
        }

        /// <summary>
        /// Плоское кольцо в плоскости XZ: на каждом шаге угла φ_i = 2π·i/n две вершины —
        /// (r·cos φ, 0, r·sin φ) на внутреннем и внешнем радиусе; соседние пары дают по два треугольника.
        /// </summary>
        public static Mesh BuildMesh(float inner, float outer, int segments)
        {
            var vertices = new Vector3[(segments + 1) * 2];
            var uv = new Vector2[vertices.Length];
            var triangles = new int[segments * 6];
            for (int i = 0; i <= segments; i++)
            {
                float phi = i * Mathf.PI * 2f / segments;
                float c = Mathf.Cos(phi), s = Mathf.Sin(phi);
                vertices[i * 2] = new Vector3(c * inner, 0f, s * inner);
                vertices[i * 2 + 1] = new Vector3(c * outer, 0f, s * outer);
                uv[i * 2] = new Vector2((float)i / segments, 0f);
                uv[i * 2 + 1] = new Vector2((float)i / segments, 1f);
                if (i == segments) break;
                int t = i * 6, a = i * 2;
                // Обход по часовой стрелке, если смотреть сверху (+Y), — грань видна камере над землёй.
                triangles[t] = a; triangles[t + 1] = a + 2; triangles[t + 2] = a + 1;
                triangles[t + 3] = a + 1; triangles[t + 4] = a + 2; triangles[t + 5] = a + 3;
            }
            var mesh = new Mesh { name = "SelectionRing", vertices = vertices, uv = uv, triangles = triangles };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
