using UnityEngine;

namespace Village.World
{
    /// <summary>
    /// Kinematic Rigidbody, который двигается кодом через MovePosition/MoveRotation (практика 4–5):
    /// толкает динамические тела, но сам с траектории не сбивается. Режимы: вращение (флюгер, ветряк)
    /// и качание между двумя углами (шлагбаум переезда).
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public sealed class KinematicMotion : MonoBehaviour
    {
        public enum Mode { Spin, Swing }

        public Mode mode = Mode.Spin;
        public Vector3 localAxis = Vector3.up;
        [Tooltip("Spin: градусы в секунду.")]
        public float degreesPerSecond = 30f;
        [Tooltip("Swing: угол в открытом положении и длительности фаз (закрыто, подъём, открыто, опускание), с.")]
        public float openAngle = -85f;
        public Vector4 phaseSeconds = new(8f, 3f, 20f, 3f);

        Rigidbody body;
        Quaternion baseRotation;
        float time;

        void Awake()
        {
            body = GetComponent<Rigidbody>();
            body.isKinematic = true;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            baseRotation = transform.localRotation;
        }

        void FixedUpdate()
        {
            time += Time.fixedDeltaTime;
            float angle = mode == Mode.Spin ? time * degreesPerSecond : SwingAngle();
            Quaternion local = baseRotation * Quaternion.AngleAxis(angle, localAxis);
            Quaternion world = transform.parent != null ? transform.parent.rotation * local : local;
            body.MoveRotation(world);
        }

        float SwingAngle()
        {
            float cycle = phaseSeconds.x + phaseSeconds.y + phaseSeconds.z + phaseSeconds.w;
            float t = time % cycle;
            if (t < phaseSeconds.x) return 0f;
            t -= phaseSeconds.x;
            if (t < phaseSeconds.y) return Mathf.SmoothStep(0f, openAngle, t / phaseSeconds.y);
            t -= phaseSeconds.y;
            if (t < phaseSeconds.z) return openAngle;
            t -= phaseSeconds.z;
            return Mathf.SmoothStep(openAngle, 0f, t / phaseSeconds.w);
        }
    }
}
