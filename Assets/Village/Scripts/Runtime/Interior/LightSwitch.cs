using Unity.Profiling;
using UnityEngine;

namespace Village.Interior
{
    /// <summary>
    /// Выключатель у двери (практика 8–9). E перебирает режимы: выкл → люстра тёплая (≈2700 K) →
    /// люстра холодная (≈5500 K) → люстра + настольная лампа. Клавиша-«качелька» плавно поворачивается
    /// (θ = ±12°, экспоненциальное сглаживание θ += (θ_цель − θ)·(1 − e^(−15·dt))), щёлкает; меняются
    /// Point-источники и эмиссия плафонов (экземпляры материалов — общий ассет не трогаем).
    /// </summary>
    public sealed class LightSwitch : Interactable
    {
        static readonly ProfilerMarker Marker = new("Interior.Switch");
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");

        public static readonly string[] ModeNames = { "свет выключен", "тёплый свет", "холодный свет", "свет + настольная лампа" };

        public Light[] ceilingLights;
        public Renderer[] ceilingBulbs;
        public Light lampLight;
        public Renderer lampBulb;
        public Transform rocker;
        public float ceilingIntensity = 3.5f;
        public float lampIntensity = 1.5f;
        public Color warm = new(1f, 0.74f, 0.46f);
        public Color cold = new(0.8f, 0.9f, 1f);
        [Range(0, 3)] public int mode;

        [System.NonSerialized] Material[] bulbMaterials;
        [System.NonSerialized] Material lampMaterial;
        [System.NonSerialized] float rockerAngle;

        public int Mode
        {
            get => mode;
            set { mode = ((value % 4) + 4) % 4; Apply(); }
        }

        static readonly string[] Actions = { "выключить свет", "включить тёплый свет", "сделать свет холодным", "включить настольную лампу" };

        public override string ActionText => Actions[(mode + 1) % 4];

        void Awake()
        {
            // renderer.material создаёт копию материала: эмиссию меняем у копии, ассет не меняется.
            bulbMaterials = new Material[ceilingBulbs != null ? ceilingBulbs.Length : 0];
            for (int i = 0; i < bulbMaterials.Length; i++)
                if (ceilingBulbs[i] != null) bulbMaterials[i] = ceilingBulbs[i].material;
            if (lampBulb != null) lampMaterial = lampBulb.material;
            rockerAngle = mode == 0 ? -12f : 12f;
            Apply();
        }

        void OnDestroy()
        {
            if (bulbMaterials != null) foreach (var m in bulbMaterials) if (m != null) Destroy(m);
            if (lampMaterial != null) Destroy(lampMaterial);
        }

        public override void Interact()
        {
            Mode = mode + 1;
            PlayOneShot(InteriorSounds.Click);
            InteriorProgress.Mark(InteriorProgress.Step.Switch);
        }

        void Apply()
        {
            bool on = mode != 0;
            Color c = mode == 2 ? cold : warm;
            if (ceilingLights != null)
                foreach (var l in ceilingLights)
                {
                    if (l == null) continue;
                    l.enabled = on;
                    l.color = c;
                    l.intensity = ceilingIntensity;
                }
            if (bulbMaterials != null)
                foreach (var m in bulbMaterials) SetEmission(m, on ? c * 2.2f : Color.black);
            bool lamp = mode == 3;
            if (lampLight != null)
            {
                lampLight.enabled = lamp;
                lampLight.intensity = lampIntensity;
                lampLight.color = warm;
            }
            SetEmission(lampMaterial, lamp ? warm * 2f : Color.black);
        }

        static void SetEmission(Material m, Color e)
        {
            if (m == null) return;
            m.EnableKeyword("_EMISSION");
            m.SetColor(EmissionId, e);
        }

        void Update()
        {
            if (rocker == null) return;
            using (Marker.Auto())
            {
                float target = mode == 0 ? -12f : 12f;
                rockerAngle += (target - rockerAngle) * (1f - Mathf.Exp(-15f * Time.deltaTime));
                rocker.localRotation = Quaternion.Euler(rockerAngle, 0f, 0f);
            }
        }
    }
}
