using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Загон-триггер, считающий животных внутри (данные для «цифрового двойника» и HUD). Животные-GameObject'ы
    /// (коровы, телята, бык) учитываются по OnTriggerEnter/Exit их коллайдеров; стайные (куры, овцы, свиньи…)
    /// — раз в полсекунды проверкой попадания точки в прямоугольник триггера (они не GameObject'ы).
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(BoxCollider))]
    public sealed partial class PenCounter : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.Animals.PenCounter");
        public static readonly List<PenCounter> All = new();

        public string title = "Загон";
        [Tooltip("Сколько голов рассчитан загон (для подписи «12 / 30»).")]
        public int capacity;

        readonly HashSet<Cattle> inside = new();
        BoxCollider box;
        float timer;
        int flockCount;

        /// <summary>Сколько животных сейчас внутри.</summary>
        public int Count => inside.Count + flockCount;
        public string Label => capacity > 0 ? $"{title}: {Count} / {capacity}" : $"{title}: {Count}";

        void Awake()
        {
            box = GetComponent<BoxCollider>();
            box.isTrigger = true;
        }

        void OnEnable() => All.Add(this);
        void OnDisable() => All.Remove(this);

        void OnTriggerEnter(Collider other)
        {
            var c = other.GetComponentInParent<Cattle>();
            if (c != null) inside.Add(c);
        }

        void OnTriggerExit(Collider other)
        {
            var c = other.GetComponentInParent<Cattle>();
            if (c != null) inside.Remove(c);
        }

        void Update()
        {
            timer -= Time.unscaledDeltaTime;
            if (timer > 0f) return;
            timer = 0.5f;
            using (Marker.Auto())
            {
                inside.RemoveWhere(c => c == null || !c.isActiveAndEnabled);
                // Прямоугольник триггера в мире (загоны выровнены по осям, поворот не учитываем).
                Bounds b = box.bounds;
                var rect = Rect.MinMaxRect(b.min.x, b.min.z, b.max.x, b.max.z);
                int n = 0;
                foreach (var f in FlockSystem.All) n += f.CountInRect(rect);
                flockCount = n;
            }
        }
    }
}
