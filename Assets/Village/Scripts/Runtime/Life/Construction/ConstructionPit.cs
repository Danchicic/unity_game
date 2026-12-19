using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Construction;

namespace Village.Life
{
    /// <summary>
    /// Котлован под новый коровник (Terrain.SetHeights, практика 6–7). Каждый DigStep() — смена землекопов —
    /// углубляет котлован на шаг до проектной глубины плавной «чашей»: глубина в узле
    /// h(u) = D · s(u), s = smoothstep(0, откос, u), где u — расстояние от узла до края прямоугольника внутрь,
    /// поэтому края идут откосом, а дно ровное. Вынутый грунт V = Σ Δh · ΔxΔz (×1,25 — разрыхление) уходит
    /// в отвал-конус рядом: объём конуса V = π r² h / 3, h = r · tg 35° (угол естественного откоса), отсюда
    /// r = ∛(3V / (π tg 35°)) — масштаб отвала растёт как кубический корень объёма.
    /// Исходные высоты возвращаются при выходе из Play Mode / OnDestroy / OnApplicationQuit (TerrainPatch).
    /// NavMesh не перестраивается: котлован мелкий, жители копают у края.
    /// Этап 5: экскаватор вынимает грунт той же чашей (Excavate — объём делится на «эффективную площадь»
    /// A = Σ s·ΔxΔz, Δглубины = V / A), а ручной грунт землекопов идёт в поле-кучу spoilField (если задано) вместо конуса.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class ConstructionPit : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.ConstructionPit");
        public static ConstructionPit Instance { get; private set; }

        [Header("Котлован (мировые координаты XZ)")]
        public Terrain terrain;
        public Vector2 min;
        public Vector2 max;
        [Tooltip("Проектная глубина, м.")]
        public float targetDepth = 2f;
        [Tooltip("Углубление за один DigStep, м.")]
        public float stepDepth = 0.2f;
        [Tooltip("Ширина откоса по краю, м.")]
        public float slopeWidth = 4f;

        [Header("Отвал")]
        [Tooltip("Конус отвала с радиусом основания 1 м (масштабируется).")]
        public Transform spoilHeap;
        [Tooltip("Коэффициент разрыхления грунта.")]
        public float bulking = 1.25f;
        public float minHeapScale = 0.6f;
        [Tooltip("Куча-поле высот для ручного грунта (этап 5); если задана, конус spoilHeap не используется.")]
        public SoilHeap spoilField;
        [Tooltip("Куда высыпают ручной грунт (мировая точка внутри spoilField).")]
        public Vector3 spoilPoint;

        public float Depth { get; private set; }
        public float RemovedCubicMeters { get; private set; }
        public bool Finished => Depth >= targetDepth - 1e-3f;
        /// <summary>Доля выполненной работы 0..1 (для подсказок HUD).</summary>
        public float Progress => Mathf.Clamp01(Depth / Mathf.Max(0.01f, targetDepth));

        /// <summary>Вынуто вручную (землекопами), м³ в плотном теле — растит отвал.</summary>
        public float HandDugCubicMeters { get; private set; }

        TerrainPatch patch;
        float[,] profile;   // s(u) для каждого узла участка, 0..1
        float effectiveArea; // A = Σ s·ΔxΔz — объём на метр глубины

        void Awake()
        {
            Instance = this;
            if (terrain == null) terrain = Terrain.activeTerrain;
            UpdateHeap();
        }

        void OnDestroy()
        {
            patch?.Restore();
            patch = null;
            if (Instance == this) Instance = null;
        }

        void OnApplicationQuit() => patch?.Restore();

        void EnsurePatch()
        {
            if (patch != null || terrain == null) return;
            patch = TerrainPatch.Capture(terrain, new Vector3(min.x, 0, min.y), new Vector3(max.x, 0, max.y));
            profile = new float[patch.depth, patch.width];
            for (int j = 0; j < patch.depth; j++)
            for (int i = 0; i < patch.width; i++)
            {
                Vector3 p = patch.NodeWorld(i, j);
                // u — расстояние от узла до ближайшего края прямоугольника (внутрь; снаружи — отрицательное).
                float u = Mathf.Min(Mathf.Min(p.x - min.x, max.x - p.x), Mathf.Min(p.z - min.y, max.y - p.z));
                profile[j, i] = Smooth(Mathf.Clamp01(u / slopeWidth));
                effectiveArea += profile[j, i] * patch.CellX * patch.CellZ;
            }
        }

        static float Smooth(float t) => t * t * (3f - 2f * t);

        /// <summary>Одна смена землекопов: котлован глубже на stepDepth (пока не достигнута проектная глубина).</summary>
        public void DigStep()
        {
            if (Finished) return;
            using (Marker.Auto())
            {
                float removed = ApplyDepth(Mathf.Min(targetDepth, Depth + stepDepth));
                HandDugCubicMeters += removed;
                // Валом с ограничением высоты (SoilHeap.Pour), а не одним конусом: ~500 м³ конусом — гора 6–9 м.
                if (spoilField != null) spoilField.Pour(spoilPoint, removed * bulking);
                UpdateHeap();
            }
        }

        /// <summary>
        /// Ковш экскаватора: вынуть до bankVolume м³ (в плотном теле) — котлован углубляется на V / A.
        /// Возвращает фактически вынутый объём (меньше, если достигнута проектная глубина).
        /// </summary>
        public float Excavate(float bankVolume)
        {
            if (Finished || bankVolume <= 0f) return 0f;
            using (Marker.Auto())
            {
                EnsurePatch();
                if (patch == null || effectiveArea <= 0f) return 0f;
                return ApplyDepth(Mathf.Min(targetDepth, Depth + bankVolume / effectiveArea));
            }
        }

        /// <summary>Восстановить глубину из сохранения.</summary>
        public void RestoreState(float depth, float removed, float handDug)
        {
            if (depth > Depth) ApplyDepth(Mathf.Min(targetDepth, depth));
            RemovedCubicMeters = removed;
            HandDugCubicMeters = handDug;
            UpdateHeap();
        }

        /// <summary>Опустить чашу до newDepth: узел (i, j) → исходная высота − newDepth·s(u). Возвращает вынутый объём.</summary>
        float ApplyDepth(float newDepth)
        {
            EnsurePatch();
            if (patch == null || newDepth <= Depth) return 0f;
            float scale = patch.HeightScale;
            for (int j = 0; j < patch.depth; j++)
            for (int i = 0; i < patch.width; i++)
            {
                float s = profile[j, i];
                if (s <= 0f) continue;
                patch.current[j, i] = patch.original[j, i] - newDepth * s / scale;
            }
            // Δh — на сколько опустился узел за шаг; ΣΔh·ΔxΔz = (новая − старая глубина)·A.
            float removed = (newDepth - Depth) * effectiveArea;
            Depth = newDepth;
            RemovedCubicMeters += removed;
            patch.Push(0, 0, patch.width - 1, patch.depth - 1, false);
            if (Finished)
                EventLog.Add($"Котлован под коровник выкопан: {RemovedCubicMeters:0} м³", Center, transform);
            return removed;
        }

        public Vector3 Center
        {
            get
            {
                var c = new Vector3((min.x + max.x) * 0.5f, 0f, (min.y + max.y) * 0.5f);
                c.y = terrain != null ? terrain.SampleHeight(c) + terrain.GetPosition().y : 0f;
                return c;
            }
        }

        void UpdateHeap()
        {
            if (spoilHeap == null) return;
            // r = ∛(3V / (π · tg 35°)) — радиус конуса отвала объёмом V.
            float v = HandDugCubicMeters * bulking;
            float r = Mathf.Pow(3f * v / (Mathf.PI * Mathf.Tan(35f * Mathf.Deg2Rad)), 1f / 3f);
            float k = Mathf.Max(minHeapScale, r);
            spoilHeap.localScale = new Vector3(k, k, k);
            spoilHeap.gameObject.SetActive(v > 0.01f || minHeapScale > 0f);
        }

#if UNITY_EDITOR
        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.8f, 0.5f, 0.2f);
            float y = terrain != null ? terrain.GetPosition().y + 20f : 20f;
            var c = new Vector3((min.x + max.x) * 0.5f, y, (min.y + max.y) * 0.5f);
            Gizmos.DrawWireCube(c, new Vector3(max.x - min.x, 0.5f, max.y - min.y));
        }
#endif
    }
}
