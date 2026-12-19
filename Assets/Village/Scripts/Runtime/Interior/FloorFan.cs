using Unity.Profiling;
using UnityEngine;

namespace Village.Interior
{
    /// <summary>
    /// Напольный вентилятор (практика 10–11): 3 скорости (G), поворот головы ±40° (Shift+G), E — вкл/выкл.
    /// Лопасти разгоняются и тормозят с инерцией: dω/dt = (ω_цель − ω)/τ, τ разгона 1,2 с, выбега 3,5 с
    /// (дискретно: ω += (ω_цель − ω)·(1 − e^(−dt/τ))). Голова качается по синусу: ψ = A·sin(2π·t/T).
    /// Ленточки на решётке поднимаются с ростом ω и трепещут. Силу ветра считает <see cref="FanAirflow"/>.
    /// </summary>
    public sealed class FloorFan : Interactable
    {
        static readonly ProfilerMarker Marker = new("Interior.Fan");
        public static readonly string[] SpeedNames = { "выключен", "1-я скорость", "2-я скорость", "3-я скорость" };

        [Tooltip("Поворотная голова (вращается вокруг вертикали).")]
        public Transform head;
        [Tooltip("Крыльчатка: вращается вокруг своей оси Z.")]
        public Transform rotor;
        [Tooltip("Ленточки: поворачиваются вокруг своей оси X (точка крепления — верх).")]
        public Transform[] ribbons;
        [Tooltip("Целевые угловые скорости по ступеням, рад/с.")]
        public float[] omegaBySpeed = { 0f, 15f, 27f, 40f };
        public float spinUpTime = 1.2f;
        public float spinDownTime = 3.5f;
        public float swingAmplitude = 40f;
        public float swingPeriod = 8f;
        [Range(0, 3)] public int speed;
        public bool swing;

        [System.NonSerialized] float omega, bladeAngle, swingClock, swingAngle;
        [System.NonSerialized] int lastSpeed = 2;
        [System.NonSerialized] Quaternion headRest;
        [System.NonSerialized] Quaternion[] ribbonRest;
        [System.NonSerialized] bool initialized;

        /// <summary>Текущая угловая скорость крыльчатки, рад/с.</summary>
        public float Omega => omega;
        public float MaxOmega => omegaBySpeed[omegaBySpeed.Length - 1];

        public override string ActionText => (speed == 0 ? "включить" : "выключить") + "; G — скорость, Shift+G — поворот";

        void Awake() => Init();

        void Init()
        {
            if (initialized) return;
            initialized = true;
            if (head != null) headRest = head.localRotation;
            ribbonRest = new Quaternion[ribbons != null ? ribbons.Length : 0];
            for (int i = 0; i < ribbonRest.Length; i++) ribbonRest[i] = ribbons[i].localRotation;
        }

        public override void Interact()
        {
            SetSpeed(speed == 0 ? lastSpeed : 0);
            PlayOneShot(InteriorSounds.Click, 0.5f);
        }

        public void CycleSpeed()
        {
            SetSpeed((speed + 1) % 4);
            PlayOneShot(InteriorSounds.Click, 0.5f);
        }

        public void ToggleSwing()
        {
            swing = !swing;
            PlayOneShot(InteriorSounds.Click, 0.4f);
        }

        public void SetSpeed(int value)
        {
            speed = Mathf.Clamp(value, 0, 3);
            if (speed > 0)
            {
                lastSpeed = speed;
                InteriorProgress.FanUsed();
            }
        }

        /// <summary>Для загрузки сохранения: сразу выставить скорость без разгона.</summary>
        public void Restore(int value, bool swinging)
        {
            SetSpeed(value);
            swing = swinging;
            omega = omegaBySpeed[speed];
        }

        void Update()
        {
            using (Marker.Auto())
            {
                Init();
                float dt = Time.deltaTime;
                float target = omegaBySpeed[speed];
                float tau = target > omega ? spinUpTime : spinDownTime;
                omega += (target - omega) * (1f - Mathf.Exp(-dt / tau));
                if (omega < 0.01f && target == 0f) omega = 0f;

                bladeAngle = (bladeAngle + omega * Mathf.Rad2Deg * dt) % 360f;
                if (rotor != null) rotor.localRotation = Quaternion.Euler(0f, 0f, bladeAngle);

                // Поворот головы: при выключенном качании голова плавно возвращается к центру.
                if (swing && omega > 1f) swingClock += dt;
                float wanted = swing ? swingAmplitude * Mathf.Sin(2f * Mathf.PI * swingClock / swingPeriod) : 0f;
                swingAngle = Mathf.MoveTowards(swingAngle, wanted, 30f * dt);
                if (head != null) head.localRotation = headRest * Quaternion.Euler(0f, swingAngle, 0f);

                // Ленточки: подъём ∝ ω/ω_max, трепет — синус с частотой, растущей с ω.
                float power = omega / MaxOmega;
                for (int i = 0; i < ribbonRest.Length; i++)
                {
                    if (ribbons[i] == null) continue;
                    float flutter = Mathf.Sin(Time.time * (9f + omega * 0.6f) + i * 1.7f) * 14f * power;
                    float lift = Mathf.Lerp(3f, 78f, Mathf.SmoothStep(0f, 1f, power)) + flutter;
                    ribbons[i].localRotation = ribbonRest[i] * Quaternion.Euler(-lift, 0f, 0f);
                }
            }
        }
    }
}
