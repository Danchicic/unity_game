using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;

namespace Village.Interior
{
    /// <summary>
    /// Зона ветра вентилятора: сфера-триггер радиуса R собирает тела, в FixedUpdate на каждое тело внутри
    /// конуса (угол θ между осью и направлением на тело ≤ halfAngle) действует сила
    ///   F = k · ω² · (1 − d/R) · cos θ · S · max(0, 1 − v∥/v_возд),
    /// где d — расстояние, S — парусность предмета (Grabbable.sail), v∥ — скорость тела вдоль потока,
    /// v_возд = c·ω — скорость воздуха (предмет не может лететь быстрее воздуха). Бумага слетает со стола
    /// и планирует (большое S и сопротивление), стаканчики скатываются, тяжёлая банка лишь подрагивает.
    /// </summary>
    [RequireComponent(typeof(SphereCollider))]
    public sealed class FanAirflow : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Interior.Airflow");

        public FloorFan fan;
        [Tooltip("Коэффициент k, Н·с²/м⁴ (условный).")]
        public float k = 0.022f;
        [Tooltip("Половина угла конуса, °.")]
        public float halfAngle = 28f;
        [Tooltip("Скорость воздуха на единицу ω, м/с на рад/с.")]
        public float airPerOmega = 0.12f;

        [System.NonSerialized] readonly Dictionary<Rigidbody, int> inside = new();
        [System.NonSerialized] readonly List<Rigidbody> scratch = new();
        [System.NonSerialized] SphereCollider sphere;

        void Awake()
        {
            sphere = GetComponent<SphereCollider>();
            sphere.isTrigger = true;
        }

        // Тело может войти несколькими коллайдерами — считаем их, чтобы выход одного не удалил тело.
        void OnTriggerEnter(Collider other)
        {
            var rb = other.attachedRigidbody;
            if (rb == null || rb.isKinematic || rb.GetComponent<Grabbable>() == null) return;
            inside.TryGetValue(rb, out int n);
            inside[rb] = n + 1;
        }

        void OnTriggerExit(Collider other)
        {
            var rb = other.attachedRigidbody;
            if (rb == null || !inside.TryGetValue(rb, out int n)) return;
            if (n <= 1) inside.Remove(rb);
            else inside[rb] = n - 1;
        }

        void OnDisable() => inside.Clear();

        void FixedUpdate()
        {
            if (fan == null || inside.Count == 0) return;
            float omega = fan.Omega;
            if (omega < 0.5f) return;
            using (Marker.Auto())
            {
                float radius = sphere.radius * Mathf.Max(transform.lossyScale.x, Mathf.Max(transform.lossyScale.y, transform.lossyScale.z));
                float cosLimit = Mathf.Cos(halfAngle * Mathf.Deg2Rad);
                float airSpeed = airPerOmega * omega;
                Vector3 origin = transform.position, axis = transform.forward;

                scratch.Clear();
                foreach (var pair in inside) scratch.Add(pair.Key);
                foreach (var rb in scratch)
                {
                    if (rb == null) { inside.Remove(rb); continue; }
                    Vector3 to = rb.worldCenterOfMass - origin;
                    float d = to.magnitude;
                    if (d < 0.05f || d > radius) continue;
                    Vector3 dir = to / d;
                    float cos = Vector3.Dot(dir, axis);
                    if (cos < cosLimit) continue;

                    float sail = rb.GetComponent<Grabbable>().sail;
                    float along = Vector3.Dot(rb.linearVelocity, dir);
                    float slip = Mathf.Max(0f, 1f - along / airSpeed);
                    float force = k * omega * omega * (1f - d / radius) * cos * sail * slip;
                    rb.AddForce(dir * force, ForceMode.Force);
                    // Трепет: лёгкий случайный момент, пропорциональный парусности (бумага кувыркается).
                    rb.AddTorque(Random.insideUnitSphere * (force * 0.02f), ForceMode.Force);
                }
            }
        }
    }
}
