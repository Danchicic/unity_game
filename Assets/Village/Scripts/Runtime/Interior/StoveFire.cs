using Unity.Profiling;
using UnityEngine;

namespace Village.Interior
{
    /// <summary>
    /// Русская печь: E — затопить/погасить. Огонь — эмиссия «пламени» и тёплый Point-свет, мерцающий по
    /// шуму Перлина: I = I₀·(0,75 + 0,35·P(6t)).
    /// </summary>
    public sealed class StoveFire : Interactable
    {
        static readonly ProfilerMarker Marker = new("Interior.Stove");
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");

        public Light fireLight;
        public Renderer flame;
        public float intensity = 2.2f;
        public Color flameColor = new(1f, 0.45f, 0.12f);
        public bool lit;

        [System.NonSerialized] Material flameMaterial;

        public bool Lit
        {
            get => lit;
            set { lit = value; Apply(1f); }
        }

        public override string ActionText => lit ? "погасить" : "затопить";

        void Awake()
        {
            if (flame != null) flameMaterial = flame.material;
            Apply(1f);
        }

        void OnDestroy()
        {
            if (flameMaterial != null) Destroy(flameMaterial);
        }

        public override void Interact() => Lit = !lit;

        void Update()
        {
            if (!lit) return;
            using (Marker.Auto())
                Apply(0.75f + 0.35f * Mathf.PerlinNoise(Time.time * 6f, 0.37f));
        }

        void Apply(float flicker)
        {
            if (fireLight != null)
            {
                fireLight.enabled = lit;
                fireLight.intensity = intensity * flicker;
            }
            if (flame != null) flame.enabled = lit;
            if (flameMaterial != null)
            {
                flameMaterial.EnableKeyword("_EMISSION");
                flameMaterial.SetColor(EmissionId, lit ? flameColor * (3f * flicker) : Color.black);
            }
        }
    }
}
