using UnityEngine;

namespace Village.Interior
{
    /// <summary>
    /// Дверь на HingeJoint (практика 10–11): входная дверь, дверцы шкафа и буфета. Ограничения шарнира
    /// задаёт сборщик (0…openAngle), E переключает цель пружины шарнира: τ = k·(θ_цель − θ) − c·ω —
    /// дверь доезжает сама и её можно толкнуть рукой. Открытой считается при |θ| > 12°.
    /// </summary>
    [RequireComponent(typeof(HingeJoint))]
    public sealed class HingedDoor : Interactable
    {
        [Tooltip("Угол открытия, °; знак задаёт сторону.")]
        public float openAngle = 100f;
        public bool open;
        public float spring = 25f;
        public float damper = 3f;
        public bool creaks = true;

        [System.NonSerialized] HingeJoint hinge;
        [System.NonSerialized] Rigidbody body;

        public bool IsOpen => Hinge != null && Mathf.Abs(Hinge.angle) > 12f;
        HingeJoint Hinge => hinge != null ? hinge : hinge = GetComponent<HingeJoint>();

        public override string ActionText => open ? "закрыть" : "открыть";

        void Awake()
        {
            body = GetComponent<Rigidbody>();
            // Пружина шарнира не будит уснувшее тело: дверь, упёршаяся в жителя, засыпала полуоткрытой (31° из 95°)
            // и так и оставалась. Дверей пять — пусть не спят вовсе.
            if (body != null) body.sleepThreshold = 0f;
            Apply();
        }

        public override void Interact()
        {
            Set(!open);
            PlayOneShot(creaks ? InteriorSounds.Creak : InteriorSounds.Click, creaks ? 0.5f : 0.6f);
        }

        public void Set(bool value)
        {
            open = value;
            Apply();
        }

        void Apply()
        {
            var h = Hinge;
            if (h == null) return;
            var s = h.spring;
            s.spring = spring;
            s.damper = damper;
            s.targetPosition = open ? openAngle : 0f;
            h.spring = s;
            h.useSpring = true;
            if (body != null) body.WakeUp();
        }
    }
}
