using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Life;

namespace Village.Field
{
    /// <summary>
    /// Самосвальный прицеп 2ПТС-4 на WheelCollider: зерно от комбайна (AddGrain), масса тела = тара + груз
    /// (m = m₀ + 1000·т, центр масс ниже и впереди тандемной оси — на дышло всегда идёт вертикальная нагрузка),
    /// опрокидывание кузова на току (Tip): кузов поднимается гидроцилиндром до tipAngle, зерно ссыпается со
    /// скоростью ∝ (угол − 25°), частицы — пул ParticleSystem. Пока прицеп стоит отцепленным (Kinematic), колёса
    /// WheelCollider не считаются; в движении их позы (GetWorldPose) копируются на визуальные колёса.
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(FieldImplement))]
    public sealed partial class GrainCart : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Field.GrainCart");

        public float capacityTons = 4f;
        public float emptyMass = 1700f;
        public Transform bed, grainLoad;
        public ParticleSystem grainFx;
        [Tooltip("Угол подъёма кузова, град (знак — как у модели: поворот Bed вокруг локальной X).")]
        public float tipAngle = -48f;
        public float tipSpeed = 12f;
        [Tooltip("Скорость выгрузки при полном подъёме, т/с (игровые секунды масштабированного времени).")]
        public float dumpRate = 0.12f;
        public WheelCollider[] wheels;
        public Transform[] wheelVisuals;

        public float Tons { get; private set; }
        public float Fill01 => Tons / Mathf.Max(0.01f, capacityTons);
        public bool Tipping { get; private set; }
        /// <summary>Кузов поднят хотя бы частично.</summary>
        public float Tilt01 { get; private set; }
        public FieldImplement Implement { get; private set; }

        [System.NonSerialized] Quaternion bedRest = Quaternion.identity;
        [System.NonSerialized] Vector3 loadScale = Vector3.one;
        [System.NonSerialized] float massTimer;

        void Awake()
        {
            Implement = GetComponent<FieldImplement>();
            if (bed != null) bedRest = bed.localRotation;
            if (grainLoad != null) loadScale = grainLoad.localScale;
            ApplyLoad();
        }

        /// <summary>Принять зерно; возвращает сколько поместилось, т.</summary>
        public float AddGrain(float tons)
        {
            float put = Mathf.Clamp(tons, 0f, capacityTons - Tons);
            Tons += put;
            ApplyLoad();
            return put;
        }

        /// <summary>Поднять (true) / опустить кузов.</summary>
        public void Tip(bool on) => Tipping = on;

        /// <summary>Загрузка сохранения.</summary>
        public void SetTons(float tons)
        {
            Tons = Mathf.Clamp(tons, 0f, capacityTons);
            ApplyLoad();
        }

        void ApplyLoad()
        {
            if (grainLoad != null)
            {
                grainLoad.gameObject.SetActive(Tons > 0.01f);
                grainLoad.localScale = new Vector3(loadScale.x, loadScale.y * Mathf.Max(0.05f, Fill01), loadScale.z);
            }
        }

        /// <summary>Сколько высыпалось за кадр (т): вызывает водитель на току, чтобы пополнить склад.</summary>
        public float Discharge(float dt)
        {
            if (Tilt01 < 0.5f || Tons <= 0f) return 0f;
            float k = Mathf.InverseLerp(0.5f, 1f, Tilt01);
            float out_ = Mathf.Min(Tons, dumpRate * k * dt);
            Tons -= out_;
            ApplyLoad();
            return out_;
        }

        void FixedUpdate()
        {
            var body = Implement.Body;
            if (body == null || body.isKinematic || wheels == null) return;
            massTimer -= Time.fixedDeltaTime;
            if (massTimer <= 0f)
            {
                massTimer = 0.5f;
                body.mass = emptyMass + Tons * 1000f;
            }
            // Ничтожный момент держит колёса «проснувшимися»: без него WheelCollider, которого тянет сустав,
            // иногда считается заторможенным и тело ползёт юзом.
            foreach (var w in wheels)
            {
                if (w == null) continue;
                w.motorTorque = 1e-4f;
                w.brakeTorque = 0f;
            }
        }

        void Update()
        {
            using (Marker.Auto())
            {
                float dt = Time.deltaTime;
                float t = Mathf.MoveTowards(Tilt01, Tipping ? 1f : 0f, dt * tipSpeed / Mathf.Max(1f, Mathf.Abs(tipAngle)));
                if (!Mathf.Approximately(t, Tilt01))
                {
                    Tilt01 = t;
                    if (bed != null) bed.localRotation = bedRest * Quaternion.Euler(tipAngle * Mathf.SmoothStep(0f, 1f, t), 0f, 0f);
                }
                if (grainFx != null)
                {
                    var e = grainFx.emission;
                    e.rateOverTime = Tilt01 > 0.5f && Tons > 0.01f ? 120f * Mathf.InverseLerp(0.5f, 1f, Tilt01) : 0f;
                }
                if (wheels != null && wheelVisuals != null && !Implement.Body.isKinematic)
                {
                    for (int i = 0; i < wheels.Length && i < wheelVisuals.Length; i++)
                    {
                        if (wheels[i] == null || wheelVisuals[i] == null) continue;
                        wheels[i].GetWorldPose(out var p, out var q);
                        wheelVisuals[i].SetPositionAndRotation(p, q);
                    }
                }
            }
        }
    }
}
