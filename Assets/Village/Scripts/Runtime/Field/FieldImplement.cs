using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Life;

namespace Village.Field
{
    /// <summary>
    /// Орудие или прицеп: своё Dynamic-тело (Rigidbody), сцепка с трактором — ConfigurableJoint (ToolHitch).
    /// На стоянке тело Kinematic («стоит на опорах», не тратит физику). Работает только опущенным: когда
    /// Lowered01 ≈ 1 и трактор едет вперёд, рабочая точка «рисует» по маске поля полосу шириной захвата
    /// (FieldCycle.Paint) и включает частицы (комья, пыль, туман). У опрыскивателя штанги раскладываются
    /// перед работой и складываются для транспорта.
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(Rigidbody))]
    public sealed partial class FieldImplement : MonoBehaviour, IVehiclePart
    {
        static readonly ProfilerMarker Marker = new("Field.Implement");
        static readonly List<FieldImplement> all = new();
        public static IReadOnlyList<FieldImplement> All => all;

        public string implementId = "plough-mtz";
        public string displayName = "Плуг ПЛН-4-35";
        public FieldOp op = FieldOp.Plough;
        public HitchKind hitch = HitchKind.Mounted;
        [Tooltip("Ширина захвата, м.")]
        public float workWidth = 1.4f;
        [Tooltip("Рабочая скорость, м/с.")]
        public float workSpeed = 2.2f;
        [Tooltip("Нагрузка на мотор 0..1 в работе (расход, дым, звук).")]
        public float load = 0.7f;
        [Tooltip("Ход гидравлики навески: на сколько поднимается точка навески, м.")]
        public float liftHeight = 0.35f;
        [Tooltip("Время полного подъёма/опускания, с.")]
        public float liftTime = 1.6f;
        public Transform hitchPoint, workPoint;
        public ParticleSystem[] workFx;
        public float fxRate = 25f;

        /// <summary>
        /// Походная поза крыльев штанги (localEuler): крыло вдоль −X (левое) / +X (правое) поднимается на 12°
        /// поворотом вокруг Z, затем поворотом на 84° вокруг Y ложится вперёд вдоль трактора с развалом 6°
        /// (Unity применяет углы Эйлера в порядке Z, X, Y). Направление левого крыла:
        /// (−cos12°·cos84°, sin12°, cos12°·sin84°) ≈ (−0,10; 0,21; 0,97).
        /// </summary>
        public static readonly Vector3 BoomLeftTransport = new(0f, 84f, -12f);
        public static readonly Vector3 BoomRightTransport = new(0f, -84f, 12f);

        [Header("Складные штанги (опрыскиватель)")]
        public Transform boomLeft, boomRight;
        public Vector3 boomLeftFolded, boomRightFolded;
        public float foldTime = 3f;

        [Header("Стоянка на машинном дворе (мир)")]
        [Tooltip("Чей это агрегат (id трактора).")]
        public string tractorId = "mtz-1";
        [Tooltip("Основное орудие для своей операции; запасное берут, только если поле ждёт дольше 2 ч.")]
        public bool preferred = true;
        public Vector3 homePosition;
        public float homeYaw;
        [Tooltip("Подъезд передним ходом к точке E (начало заднего хода).")]
        public Vector3[] approachPath;
        [Tooltip("Задний ход E → P (P — задняя ось трактора в момент сцепки).")]
        public Vector3[] reversePath;
        [Tooltip("Отъезд со стоянки передним ходом до выезда со двора.")]
        public Vector3[] departPath;

        public Rigidbody Body { get; private set; }
        public ToolHitch Hitch { get; private set; }
        public Vehicle Owner => Hitch != null ? Hitch.Vehicle : null;
        /// <summary>0 — поднято (транспорт), 1 — опущено (работа). Пишет гидравлика ToolHitch.</summary>
        public float Lowered01 { get; internal set; }
        /// <summary>Штанги разложены (0..1).</summary>
        public float Unfolded01 { get; private set; }
        /// <summary>Работает: опущено и трактор едет вперёд.</summary>
        public bool Working => Owner != null && Lowered01 > 0.95f && Owner.SignedSpeed > 0.3f;
        /// <summary>Точка сцепки в локальных координатах орудия.</summary>
        public Vector3 HitchLocal { get; private set; }
        /// <summary>Поле, по которому орудие работало последним.</summary>
        public FieldCycle LastField { get; private set; }

        [System.NonSerialized] Vector3 lastWork;
        [System.NonSerialized] bool hasLast;
        [System.NonSerialized] float paintTimer, fxTimer;
        [System.NonSerialized] Quaternion boomLeftOpen = Quaternion.identity, boomRightOpen = Quaternion.identity;

        void Awake()
        {
            Body = GetComponent<Rigidbody>();
            Body.isKinematic = true;
            Body.interpolation = RigidbodyInterpolation.Interpolate;
            Body.solverIterations = 12;          // PRD: сцепка устойчива при 12 итерациях
            Body.solverVelocityIterations = 4;
            HitchLocal = hitchPoint != null ? transform.InverseTransformPoint(hitchPoint.position) : Vector3.zero;
            if (boomLeft != null) boomLeftOpen = boomLeft.localRotation;
            if (boomRight != null) boomRightOpen = boomRight.localRotation;
            Unfolded01 = 0f;
            ApplyBooms();
        }

        void OnEnable() => all.Add(this);
        void OnDisable() => all.Remove(this);

        internal void OnAttached(ToolHitch h)
        {
            Hitch = h;
            hasLast = false;
        }

        internal void OnDetached()
        {
            Hitch = null;
            Lowered01 = 1f;
            hasLast = false;
            SetFx(0f);
            Rest();
        }

        /// <summary>Поставить на опоры там, где стоит: Kinematic, без крена, корень — на земле.</summary>
        public void Rest()
        {
            Body.isKinematic = true;
            var t = Terrain.activeTerrain;
            Vector3 p = transform.position;
            if (t != null) p.y = t.SampleHeight(p) + t.GetPosition().y;
            var rot = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
            transform.SetPositionAndRotation(p, rot);
            Body.position = p;
            Body.rotation = rot;
        }

        /// <summary>Вернуть на свою стоянку (загрузка сохранения, сброс).</summary>
        public void ParkAtHome()
        {
            if (Hitch != null) Hitch.Detach();
            transform.SetPositionAndRotation(homePosition, Quaternion.Euler(0f, homeYaw, 0f));
            Rest();
            Unfolded01 = 0f;
            ApplyBooms();
        }

        public bool IsHome => (FieldMath.Flat(transform.position) - FieldMath.Flat(homePosition)).sqrMagnitude < 4f && Hitch == null;

        void Update()
        {
            using (Marker.Auto())
            {
                float dt = Time.deltaTime;
                if (boomLeft != null || boomRight != null)
                {
                    // Штанги раскладываются, пока орудие на поле (опускается), и складываются на подъёме.
                    bool open = Hitch != null && Hitch.WantLowered;
                    float u = Mathf.MoveTowards(Unfolded01, open ? 1f : 0f, dt / Mathf.Max(0.1f, foldTime));
                    if (!Mathf.Approximately(u, Unfolded01))
                    {
                        Unfolded01 = u;
                        ApplyBooms();
                    }
                }
                paintTimer -= dt;
                if (paintTimer <= 0f)
                {
                    paintTimer = 0.1f;
                    Paint();
                }
                fxTimer -= dt;
                if (fxTimer <= 0f)
                {
                    fxTimer = 0.25f;
                    SetFx(Working ? fxRate * Mathf.Clamp01(Owner.Speed / Mathf.Max(0.5f, workSpeed)) : 0f);
                }
            }
        }

        void ApplyBooms()
        {
            float k = Mathf.SmoothStep(0f, 1f, Unfolded01);
            if (boomLeft != null) boomLeft.localRotation = Quaternion.Slerp(Quaternion.Euler(boomLeftFolded), boomLeftOpen, k);
            if (boomRight != null) boomRight.localRotation = Quaternion.Slerp(Quaternion.Euler(boomRightFolded), boomRightOpen, k);
        }

        /// <summary>Полоса от прошлой рабочей точки до текущей — в маску поля, если орудие в работе.</summary>
        void Paint()
        {
            if (workPoint == null || op == FieldOp.Haul) return;
            Vector3 p = workPoint.position;
            bool working = Working && (op != FieldOp.Spray || Unfolded01 > 0.95f);
            if (working && hasLast)
            {
                var field = FieldCycle.At(p, workWidth) ?? FieldCycle.At(lastWork, workWidth);
                if (field != null)
                {
                    LastField = field;
                    field.Paint(op, lastWork, p, workWidth);
                }
            }
            lastWork = p;
            hasLast = working;
        }

        void SetFx(float rate)
        {
            if (workFx == null) return;
            foreach (var fx in workFx)
            {
                if (fx == null) continue;
                var e = fx.emission;
                e.rateOverTime = rate;
            }
        }
    }
}
