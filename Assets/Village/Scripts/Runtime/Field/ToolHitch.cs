using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Life;

namespace Village.Field
{
    /// <summary>
    /// Сцепное устройство трактора: задняя трёхточечная навеска (Hitch3P) и серьга-фаркоп (Drawbar).
    /// Сцепка возможна, когда точка сцепки орудия ближе attachDistance (0,5 м) и курсы расходятся меньше
    /// attachAngle (20°) — PRD. Тогда орудие за 0,35 с «дотягивается» до точки (Kinematic), становится Dynamic
    /// и крепится ConfigurableJoint к Rigidbody трактора:
    /// • навеска — все 6 степеней свободы заблокированы; гидравлика двигает точку крепления connectedAnchor
    ///   по вертикали на liftHeight·(1 − опущено) — орудие плавно поднимается/опускается (smoothstep);
    /// • дышло — линейные блокированы, рыскание свободно, тангаж ±20°, крен ±12° (прицеп на WheelCollider).
    /// Трактор — Kinematic (кинематика этапа 3), поэтому для решателя он бесконечно тяжёл; массы орудий заданы
    /// реальными (соотношение в сцепке ≤ 1:5, solverIterations = 12 по PRD). Страховка: если орудие оторвалось
    /// от точки сцепки дальше 1 м или опрокинулось (up·y &lt; 0,5), оно возвращается на место (счётчик в телеметрии).
    /// Для прицепа параллельно интегрируется кинематическая модель θ̇₂ = v/L₂·sin(θ₁ − θ₂) − c·θ̇₁/L₂·cos(θ₁ − θ₂)
    /// (FieldMath) — расхождение с физикой видно в телеметрии (ModelErrorDeg).
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(Vehicle))]
    public sealed partial class ToolHitch : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Field.Hitch");

        public Transform mount3P, drawbar;
        public float attachDistance = 0.5f;
        public float attachAngle = 20f;
        [Tooltip("Время «дотягивания» орудия до точки сцепки, с.")]
        public float snapTime = 0.35f;

        public Vehicle Vehicle { get; private set; }
        public Rigidbody Body { get; private set; }
        public FieldImplement Attached { get; private set; }
        /// <summary>Идёт сцепка (орудие дотягивается) — ехать нельзя.</summary>
        public bool Snapping { get; private set; }
        /// <summary>Команда гидравлике: опустить (true) / поднять (false).</summary>
        public bool WantLowered { get; set; }
        public float Lowered01 => Attached != null ? Attached.Lowered01 : 0f;
        /// <summary>Угол складывания прицепа θ₁ − θ₂, град (физика) и по кинематической модели.</summary>
        public float HitchAngleDeg { get; private set; }
        public float ModelHitchAngleDeg { get; private set; }
        public float ModelErrorDeg => Mathf.Abs(Mathf.DeltaAngle(HitchAngleDeg, ModelHitchAngleDeg));

        ConfigurableJoint joint;
        float snapT, modelTheta2, lastTheta1;
        Vector3 snapFromPos;
        Quaternion snapFromRot;
        bool modelValid;

        void Awake()
        {
            Vehicle = GetComponent<Vehicle>();
            Body = GetComponent<Rigidbody>();
            Body.solverIterations = 12;
        }

        Transform Mount(FieldImplement imp) => imp.hitch == HitchKind.Mounted ? mount3P : drawbar;

        /// <summary>Можно ли сцепиться: расстояние между точками сцепки (м) и разница курсов (град).</summary>
        public bool CanAttach(FieldImplement imp, out float distance, out float angle)
        {
            distance = float.MaxValue;
            angle = 180f;
            var m = imp != null ? Mount(imp) : null;
            if (m == null || imp.hitchPoint == null) return false;
            Vector3 d = imp.hitchPoint.position - m.position;
            d.y = 0f;
            distance = d.magnitude;
            angle = Mathf.Abs(Mathf.DeltaAngle(transform.eulerAngles.y, imp.transform.eulerAngles.y));
            return distance <= attachDistance && angle <= attachAngle && Attached == null;
        }

        /// <summary>Прицепить (force — без проверки допуска: загрузка сохранения/страховка ИИ).</summary>
        public bool Attach(FieldImplement imp, bool force = false)
        {
            if (imp == null || Attached != null || imp.Hitch != null) return false;
            if (!force && !CanAttach(imp, out _, out _)) return false;
            Attached = imp;
            imp.OnAttached(this);
            imp.Lowered01 = 1f;      // на стоянке орудие стоит опущенным
            WantLowered = false;     // сразу после сцепки — в транспортное положение
            imp.Body.isKinematic = true;
            snapFromPos = imp.transform.position;
            snapFromRot = imp.transform.rotation;
            snapT = 0f;
            Snapping = true;
            modelValid = false;
            return true;
        }

        /// <summary>Отцепить: орудие встаёт на опоры там, где стоит.</summary>
        public void Detach()
        {
            if (Attached == null) return;
            if (joint != null) Destroy(joint);
            joint = null;
            var imp = Attached;
            Attached = null;
            Snapping = false;
            WantLowered = false;
            imp.OnDetached();
        }

        /// <summary>Поза орудия, сцепленного с подъёмом lift (м): точки сцепки совпадают.</summary>
        void HitchedPose(FieldImplement imp, float lift, out Vector3 pos, out Quaternion rot)
        {
            var m = Mount(imp);
            // Навесное — жёстко, как трактор; прицеп — свой курс (без крена), трактор его не поворачивает.
            rot = imp.hitch == HitchKind.Mounted
                ? transform.rotation
                : Quaternion.LookRotation(Vector3.ProjectOnPlane(imp.transform.forward, transform.up), transform.up);
            pos = m.position + transform.up * lift - rot * imp.HitchLocal;
        }

        float Lift(FieldImplement imp) =>
            imp.hitch == HitchKind.Mounted ? imp.liftHeight * (1f - Mathf.SmoothStep(0f, 1f, imp.Lowered01)) : 0f;

        void FixedUpdate()
        {
            var imp = Attached;
            if (imp == null) return;
            using (Marker.Auto())
            {
                float dt = Time.fixedDeltaTime;
                if (Snapping)
                {
                    snapT += dt / Mathf.Max(0.05f, snapTime);
                    HitchedPose(imp, Lift(imp), out var pos, out var rot);
                    float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(snapT));
                    imp.Body.MovePosition(Vector3.Lerp(snapFromPos, pos, k));
                    imp.Body.MoveRotation(Quaternion.Slerp(snapFromRot, rot, k));
                    if (snapT >= 1f)
                    {
                        imp.transform.SetPositionAndRotation(pos, rot);
                        imp.Body.position = pos;
                        imp.Body.rotation = rot;
                        CreateJoint(imp);
                        Snapping = false;
                    }
                    return;
                }

                // Гидравлика навески: опущено ↔ поднято за liftTime, точка крепления — по smoothstep.
                float target = WantLowered ? 1f : 0f;
                imp.Lowered01 = Mathf.MoveTowards(imp.Lowered01, target, dt / Mathf.Max(0.1f, imp.liftTime));
                if (joint != null && imp.hitch == HitchKind.Mounted)
                    joint.connectedAnchor = transform.InverseTransformPoint(mount3P.position) + Vector3.up * Lift(imp);

                Guard(imp);
                if (imp.hitch == HitchKind.Trailed) TrackModel(imp, dt);
            }
        }

        void CreateJoint(FieldImplement imp)
        {
            imp.Body.isKinematic = false;
            imp.Body.linearVelocity = Body.isKinematic ? Vector3.zero : Body.linearVelocity;
            imp.Body.angularVelocity = Vector3.zero;
            joint = imp.gameObject.AddComponent<ConfigurableJoint>();
            joint.connectedBody = Body;
            joint.autoConfigureConnectedAnchor = false;
            joint.anchor = imp.HitchLocal;
            var m = Mount(imp);
            joint.connectedAnchor = transform.InverseTransformPoint(m.position) + Vector3.up * Lift(imp);
            joint.enableCollision = false;
            joint.xMotion = joint.yMotion = joint.zMotion = ConfigurableJointMotion.Locked;
            if (imp.hitch == HitchKind.Mounted)
            {
                joint.angularXMotion = joint.angularYMotion = joint.angularZMotion = ConfigurableJointMotion.Locked;
            }
            else
            {
                // Оси сустава: X — тангаж, Y — рыскание (свободно), Z — крен.
                joint.axis = Vector3.right;
                joint.secondaryAxis = Vector3.up;
                joint.angularXMotion = ConfigurableJointMotion.Limited;
                joint.angularYMotion = ConfigurableJointMotion.Free;
                joint.angularZMotion = ConfigurableJointMotion.Limited;
                joint.lowAngularXLimit = new SoftJointLimit { limit = -20f };
                joint.highAngularXLimit = new SoftJointLimit { limit = 20f };
                joint.angularZLimit = new SoftJointLimit { limit = 12f };
            }
            joint.breakForce = float.PositiveInfinity;
            joint.breakTorque = float.PositiveInfinity;
        }

        /// <summary>Страховка «никто не застревает»: орудие далеко от точки сцепки или опрокинулось — вернуть.</summary>
        void Guard(FieldImplement imp)
        {
            if (imp.Body.isKinematic || imp.hitchPoint == null) return;
            var m = Mount(imp);
            Vector3 want = m.position + transform.up * Lift(imp);
            bool torn = (imp.hitchPoint.position - want).sqrMagnitude > 1f;
            bool flipped = imp.transform.up.y < 0.5f;
            if (!torn && !flipped) return;
            HitchedPose(imp, Lift(imp), out var pos, out var rot);
            if (flipped) rot = Quaternion.LookRotation(FieldMath.Flat(transform.forward).normalized, Vector3.up);
            imp.Body.position = pos;
            imp.Body.rotation = rot;
            imp.transform.SetPositionAndRotation(pos, rot);
            imp.Body.linearVelocity = Vector3.zero;
            imp.Body.angularVelocity = Vector3.zero;
            FieldTelemetry.HitchResnaps++;
        }

        /// <summary>Кинематическая модель прицепа рядом с физикой (для сравнения и учебного оверлея).</summary>
        void TrackModel(FieldImplement imp, float dt)
        {
            float theta1 = FieldMath.Heading(transform), theta2 = FieldMath.Heading(imp.transform);
            if (!modelValid)
            {
                modelTheta2 = theta2;
                lastTheta1 = theta1;
                modelValid = true;
            }
            float rate1 = Mathf.DeltaAngle(lastTheta1 * Mathf.Rad2Deg, theta1 * Mathf.Rad2Deg) * Mathf.Deg2Rad / dt;
            lastTheta1 = theta1;
            var m = Mount(imp);
            float c = Mathf.Max(0f, Vector3.Dot(Vehicle.RearAxle - FieldMath.Flat(m.position), FieldMath.Flat(transform.forward)));
            // У прицепа WorkPoint — середина тандемной оси: L₂ = |серьга − ось|.
            float l2 = imp.workPoint != null
                ? Mathf.Max(0.5f, Vector3.Distance(FieldMath.Flat(imp.hitchPoint.position), FieldMath.Flat(imp.workPoint.position)))
                : 3f;
            modelTheta2 += FieldMath.TrailerHeadingRate(Vehicle.SignedSpeed, theta1, rate1, modelTheta2, c, l2) * dt;
            HitchAngleDeg = Mathf.DeltaAngle(theta2 * Mathf.Rad2Deg, theta1 * Mathf.Rad2Deg);
            ModelHitchAngleDeg = Mathf.DeltaAngle(modelTheta2 * Mathf.Rad2Deg, theta1 * Mathf.Rad2Deg);
        }
    }
}
