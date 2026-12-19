using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Transforms
{
    /// <summary>
    /// Объект, который можно выбрать кликом или Tab. Выбранный объект подсвечивается, и только на него
    /// действуют клавиши скриптов с флагом «только для выбранного» (в лаборатории и в режиме «Строительство»).
    /// </summary>
    [DisallowMultipleComponent, AutoStaticsCleanup]
    public sealed partial class SelectableObject : MonoBehaviour
    {
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly List<SelectableObject> all = new();

        [Tooltip("Имя, которое видно в интерфейсе.")]
        public string displayName = "Объект";
        public Color highlight = new(1f, 0.85f, 0.2f);

        public static SelectableObject Current { get; private set; }
        public static IReadOnlyList<SelectableObject> All => all;

        Renderer[] renderers;
        Color[] baseColors;
        MaterialPropertyBlock block;

        void Awake()
        {
            renderers = GetComponentsInChildren<Renderer>();
            baseColors = new Color[renderers.Length];
            for (int i = 0; i < renderers.Length; i++)
            {
                var mat = renderers[i].sharedMaterial;
                baseColors[i] = mat != null && mat.HasProperty(BaseColorId) ? mat.GetColor(BaseColorId) : Color.white;
            }
            block = new MaterialPropertyBlock();
        }

        void OnEnable() => all.Add(this);

        void OnDisable()
        {
            all.Remove(this);
            if (Current == this) Select(null);
        }

        public bool IsSelected => Current == this;

        public static void Select(SelectableObject target)
        {
            if (Current == target) return;
            var previous = Current;
            Current = target;
            if (previous != null) previous.ApplyHighlight(false);
            if (target != null) target.ApplyHighlight(true);
        }

        public static void SelectNext(int step = 1)
        {
            if (all.Count == 0) return;
            int index = Current == null ? -1 : all.IndexOf(Current);
            index = ((index + step) % all.Count + all.Count) % all.Count;
            Select(all[index]);
        }

        /// <summary>Выбирает объект под точкой экрана. Клик в пустоту снимает выбор.</summary>
        public static SelectableObject Pick(Camera camera, Vector2 screenPoint)
        {
            var ray = camera.ScreenPointToRay(screenPoint);
            SelectableObject hitObject = null;
            if (Physics.Raycast(ray, out var hit, camera.farClipPlane))
                hitObject = hit.collider.GetComponentInParent<SelectableObject>();
            Select(hitObject);
            return hitObject;
        }

        void ApplyHighlight(bool on)
        {
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] == null) continue;
                if (on)
                {
                    block.SetColor(BaseColorId, Color.Lerp(baseColors[i], highlight, 0.45f));
                    renderers[i].SetPropertyBlock(block);
                }
                else
                {
                    renderers[i].SetPropertyBlock(null);
                }
            }
        }
    }
}
