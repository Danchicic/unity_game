using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Construction
{
    /// <summary>
    /// «Уровень заполнения» ёмкости (кузов самосвала, ковш): осевшие гранулы сливаются в объём V, а он рисуется
    /// мешем-горкой. Форма горки h(u, v) = A·(k + (1 − k)(1 − u²)(1 − v²)), u, v ∈ [−1, 1] — нормированные координаты
    /// основания a × b. Среднее по основанию: h̄ = A·(k + (1 − k)·(2/3)²), поэтому объём V = a·b·h̄ и амплитуда
    /// A = V / (a·b·(k + (1 − k)·4/9)) — высота горки растёт пропорционально объёму.
    /// Локальная +Y объекта — «вверх» из ёмкости (для ковша — из зева наружу).
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class BulkReceiver : MonoBehaviour
    {
        static readonly List<BulkReceiver> all = new();
        public static IReadOnlyList<BulkReceiver> All => all;

        const float EdgeShare = 0.35f;
        static readonly float MeanShape = EdgeShare + (1f - EdgeShare) * 4f / 9f;

        [Tooltip("Основание (локальные X × Z), м.")]
        public Vector2 size = new(2.2f, 4.3f);
        [Tooltip("Вместимость, м³ (рыхлый грунт).")]
        public float capacity = 6f;
        public Material material;
        [Tooltip("Принимать осевшие гранулы (у кузова — да, у ковша — нет).")]
        public bool acceptsGranules = true;
        [Tooltip("BoxCollider по среднему уровню: новые гранулы ложатся на насыпанное.")]
        public bool levelCollider = true;
        public int resolutionX = 7, resolutionZ = 12;

        public float Volume { get; private set; }
        public float Fill01 => capacity > 0f ? Volume / capacity : 0f;
        /// <summary>Средняя высота насыпи над дном, м.</summary>
        public float MeanLevel => Volume / Mathf.Max(0.01f, size.x * size.y);
        public Rigidbody Owner { get; private set; }

        [System.NonSerialized] Mesh mesh;
        [System.NonSerialized] Vector3[] vertices;
        [System.NonSerialized] MeshRenderer fillRenderer;
        [System.NonSerialized] BoxCollider box;
        [System.NonSerialized] bool dirty = true;

        void Awake()
        {
            Owner = GetComponentInParent<Rigidbody>();
            BuildMesh();
            if (levelCollider)
            {
                // Коллайдер уровня всегда включён (пустой — плёнка 2 см у дна): выключение сбрасывает
                // Physics.IgnoreCollision, и ковш, снова «видя» насыпанный кузов, отбрасывал самосвал.
                box = gameObject.AddComponent<BoxCollider>();
                box.center = new Vector3(0f, 0.01f, 0f);
                box.size = new Vector3(size.x, 0.02f, size.y);
            }
        }

        void OnEnable() => all.Add(this);
        void OnDisable() => all.Remove(this);

        void OnDestroy()
        {
            if (mesh != null) { if (Application.isPlaying) Destroy(mesh); else DestroyImmediate(mesh); }
        }

        /// <summary>Добавляет объём; возвращает то, что не поместилось (перелив).</summary>
        public float Add(float volume)
        {
            if (volume <= 0f) return 0f;
            float accepted = Mathf.Min(volume, Mathf.Max(0f, capacity - Volume));
            Volume += accepted;
            dirty = true;
            return volume - accepted;
        }

        /// <summary>Забирает до volume; возвращает сколько взято.</summary>
        public float Take(float volume)
        {
            float taken = Mathf.Clamp(volume, 0f, Volume);
            Volume -= taken;
            if (Volume < 1e-4f) Volume = 0f;
            dirty = true;
            return taken;
        }

        public void SetVolume(float volume)
        {
            Volume = Mathf.Clamp(volume, 0f, capacity);
            dirty = true;
        }

        /// <summary>Точка над основанием ёмкости (с запасом above над насыпью).</summary>
        public bool Contains(Vector3 world, float above = 1.2f)
        {
            Vector3 p = transform.InverseTransformPoint(world);
            return Mathf.Abs(p.x) <= size.x * 0.5f + 0.05f && Mathf.Abs(p.z) <= size.y * 0.5f + 0.05f
                   && p.y >= -0.3f && p.y <= Amplitude + above;
        }

        public Vector3 PointVelocity(Vector3 world) =>
            Owner != null && !Owner.isKinematic ? Owner.GetPointVelocity(world) : Vector3.zero;

        float Amplitude => Volume / (Mathf.Max(0.01f, size.x * size.y) * MeanShape);

        void BuildMesh()
        {
            var go = new GameObject("Уровень заполнения");
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh = new Mesh { name = "BulkLevel" };
            fillRenderer = go.AddComponent<MeshRenderer>();
            fillRenderer.sharedMaterial = material;
            fillRenderer.enabled = false;
            int nx = Mathf.Max(2, resolutionX), nz = Mathf.Max(2, resolutionZ);
            vertices = new Vector3[nx * nz];
            var uv = new Vector2[vertices.Length];
            var tris = new int[(nx - 1) * (nz - 1) * 6];
            int t = 0;
            for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                int k = j * nx + i;
                uv[k] = new Vector2((i / (nx - 1f) - 0.5f) * size.x, (j / (nz - 1f) - 0.5f) * size.y);
                if (i == nx - 1 || j == nz - 1) continue;
                tris[t++] = k; tris[t++] = k + nx; tris[t++] = k + 1;
                tris[t++] = k + 1; tris[t++] = k + nx; tris[t++] = k + nx + 1;
            }
            UpdateVertices(nx, nz);
            mesh.vertices = vertices;
            mesh.uv = uv;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
        }

        void UpdateVertices(int nx, int nz)
        {
            float a = Amplitude;
            for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                float u = i / (nx - 1f) * 2f - 1f, v = j / (nz - 1f) * 2f - 1f;
                float h = a * (EdgeShare + (1f - EdgeShare) * (1f - u * u) * (1f - v * v));
                vertices[j * nx + i] = new Vector3(u * size.x * 0.5f, h, v * size.y * 0.5f);
            }
        }

        void LateUpdate()
        {
            if (!dirty || mesh == null) return;
            dirty = false;
            bool show = Volume > 0.005f;
            fillRenderer.enabled = show;
            if (box != null)
            {
                float level = MeanLevel;
                box.center = new Vector3(0f, level * 0.5f, 0f);
                box.size = new Vector3(size.x, Mathf.Max(0.02f, level), size.y);
            }
            if (!show) return;
            UpdateVertices(Mathf.Max(2, resolutionX), Mathf.Max(2, resolutionZ));
            mesh.vertices = vertices;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
        }
    }
}
