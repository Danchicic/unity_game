using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Единица подвижного состава (тепловоз или хоппер). Кузов и две тележки — отдельные Kinematic Rigidbody:
    /// TrainService ставит каждую тележку на путь по её собственному s (s_центра ± база/2), а кузов кладёт
    /// между ними (середина, ось — от задней тележки к передней). Колёсные пары крутятся по пройденному пути:
    /// угол = s / r (рад). Ось +Z кузова — к передней сцепке.
    /// </summary>
    public sealed class RailVehicle : MonoBehaviour
    {
        [Header("Геометрия")]
        [Tooltip("Длина по осям автосцепок, м.")]
        public float length = 14.72f;
        [Tooltip("База — расстояние между центрами тележек, м.")]
        public float bogieBase = 8.65f;
        public float wheelRadius = 0.475f;
        [Tooltip("Масса без груза, кг.")]
        public float massEmpty = 22000f;
        [Tooltip("Грузоподъёмность, т (для хоппера).")]
        public float capacityTons = 65f;

        [Header("Части (Kinematic Rigidbody)")]
        public Rigidbody body;
        public Rigidbody frontBogie, rearBogie;
        public Transform[] frontWheels, rearWheels;

        [Header("Хоппер")]
        [Tooltip("Центр загрузочного люка в осях кузова (на уровне крыши).")]
        public Vector3 hatchLocal = new(0f, 4.12f, 0f);
        public Transform hatchLid;
        public float lidOpenAngle = 115f;
        public Transform pile;

        [Header("Тепловоз")]
        public ParticleSystem smoke;
        public AudioSource horn;

        // Состояние, которое ведёт TrainService.
        [System.NonSerialized] public float loadTons;
        [System.NonSerialized] public bool lidOpen;
        [System.NonSerialized] public float prevFrontS, curFrontS, prevRearS, curRearS;
        float lidAngle;
        Quaternion lidBase = Quaternion.identity;
        Vector3 pileScale = Vector3.one;

        public bool IsHopper => hatchLid != null || pile != null;
        public float Mass => massEmpty + loadTons * 1000f;
        public Vector3 HatchWorld => body.transform.TransformPoint(hatchLocal);

        void Awake()
        {
            foreach (var rb in new[] { body, frontBogie, rearBogie })
            {
                if (rb == null) continue;
                rb.isKinematic = true;
                rb.interpolation = RigidbodyInterpolation.Interpolate;
            }
            if (hatchLid != null) lidBase = hatchLid.localRotation;
            if (pile != null)
            {
                pileScale = pile.localScale;
                pile.gameObject.SetActive(false);
            }
        }

        /// <summary>Мгновенно поставить части в позу (без интерполяции от старого места) — при появлении поезда.</summary>
        public void Teleport(Vector3 bodyPos, Quaternion bodyRot, Vector3 fPos, Quaternion fRot, Vector3 rPos, Quaternion rRot)
        {
            Place(body, bodyPos, bodyRot);
            Place(frontBogie, fPos, fRot);
            Place(rearBogie, rPos, rRot);
        }

        static void Place(Rigidbody rb, Vector3 p, Quaternion r)
        {
            if (rb == null) return;
            rb.transform.SetPositionAndRotation(p, r);
            rb.position = p;
            rb.rotation = r;
        }

        /// <summary>Только из FixedUpdate: Kinematic-тела двигаются через MovePosition/MoveRotation.</summary>
        public void Move(Vector3 bodyPos, Quaternion bodyRot, Vector3 fPos, Quaternion fRot, Vector3 rPos, Quaternion rRot)
        {
            body.MovePosition(bodyPos);
            body.MoveRotation(bodyRot);
            if (frontBogie != null) { frontBogie.MovePosition(fPos); frontBogie.MoveRotation(fRot); }
            if (rearBogie != null) { rearBogie.MovePosition(rPos); rearBogie.MoveRotation(rRot); }
        }

        /// <summary>
        /// Визуал между физическими шагами: колёса по интерполированному s (так же, как Rigidbody интерполирует позу),
        /// крышка люка и горка зерна.
        /// </summary>
        public void Animate(float alpha, float dt)
        {
            Spin(frontWheels, Mathf.LerpUnclamped(prevFrontS, curFrontS, alpha));
            Spin(rearWheels, Mathf.LerpUnclamped(prevRearS, curRearS, alpha));

            if (hatchLid != null)
            {
                float target = lidOpen ? lidOpenAngle : 0f;
                if (!Mathf.Approximately(lidAngle, target))
                {
                    lidAngle = Mathf.MoveTowards(lidAngle, target, 90f * dt);
                    hatchLid.localRotation = lidBase * Quaternion.AngleAxis(lidAngle, Vector3.forward);
                }
            }
            if (pile != null && capacityTons > 0f)
            {
                // Горка растёт с загрузкой: высота быстрее ширины (конус «насыпается» из-под люка).
                float k = Mathf.Clamp01(loadTons / capacityTons);
                bool show = k > 0.001f;
                if (pile.gameObject.activeSelf != show) pile.gameObject.SetActive(show);
                if (show) pile.localScale = Vector3.Scale(pileScale, new Vector3(Mathf.Lerp(0.45f, 1f, k), Mathf.Lerp(0.2f, 1f, k), Mathf.Lerp(0.45f, 1f, k)));
            }
        }

        void Spin(Transform[] wheels, float s)
        {
            if (wheels == null || wheelRadius <= 0f) return;
            // Качение без проскальзывания: дуга обода r·φ равна пройденному пути s → φ = s / r.
            float deg = Mathf.Repeat(s / wheelRadius * Mathf.Rad2Deg, 360f);
            var q = Quaternion.AngleAxis(deg, Vector3.right);
            foreach (var w in wheels)
                if (w != null) w.localRotation = q;
        }
    }
}
