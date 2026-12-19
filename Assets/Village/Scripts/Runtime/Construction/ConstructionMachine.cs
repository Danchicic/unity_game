using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using Village.Life;

namespace Village.Construction
{
    /// <summary>Сохраняемое состояние одной машины (поза + несколько чисел, которые машина понимает сама).</summary>
    [Serializable]
    public sealed class MachineSave
    {
        public string id;
        public Vector3 position;
        public float yaw;
        public float[] values;
    }

    /// <summary>
    /// Общее у строительных машин: реестр для телеметрии цифрового двойника (<see cref="All"/>: id, позиция, скорость,
    /// состояние, загрузка), режим вождения игроком (<see cref="Driven"/>, F — выйти, C — камера), звук мотора,
    /// «угроза» для животных и кинематическое движение по террейну для гусеничных машин.
    /// </summary>
    [AutoStaticsCleanup]
    public abstract partial class ConstructionMachine : MonoBehaviour
    {
        static readonly List<ConstructionMachine> all = new();
        /// <summary>Все машины стройки (телеметрия двойника читает отсюда).</summary>
        public static IReadOnlyList<ConstructionMachine> All => all;
        /// <summary>Машина, которой сейчас управляет игрок (null — никто).</summary>
        public static ConstructionMachine Driven { get; private set; }
        /// <summary>Вид из кабины (C) вместо камеры погони.</summary>
        public static bool CabView { get; private set; }
        static int exitFrame = -1;
        /// <summary>Игрок вышел из машины в этом кадре (та же F не должна тут же посадить его обратно).</summary>
        public static bool ExitedThisFrame => exitFrame == Time.frameCount;
        /// <summary>Space при вождении — тормоз (а не пауза времени, её VillageControls в это время не трогает).</summary>
        [NonSerialized] protected bool brakeHeld;

        public static event Action<ConstructionMachine> DrivenChanged;

        [Header("Машина")]
        [Tooltip("Стабильный id для двойника: excavator-1, dump-1, dozer-1, crane-1.")]
        public string machineId = "machine-1";
        public string displayName = "Машина";
        public Transform cameraTarget;
        public float cameraDistance = 13f;
        public float cameraHeight = 3f;
        public EngineSound engine;
        public Terrain terrain;

        /// <summary>Тип для телеметрии: excavator, dump_truck, bulldozer, crane.</summary>
        public abstract string Kind { get; }
        /// <summary>Подсказка по клавишам в режиме вождения.</summary>
        public abstract string DriverHelp { get; }
        /// <summary>Что делает машина сейчас (по-русски, для HUD и двойника).</summary>
        public string State { get; protected set; } = "стоит";
        /// <summary>Груз, м³ (ковш, кузов) или 0.</summary>
        public virtual float LoadM3 => 0f;
        /// <summary>Загрузка 0..1 (кузов, ковш, крюк).</summary>
        public virtual float LoadFraction => 0f;
        public float SpeedMps { get; protected set; }
        public Vector3 Position => transform.position;
        public float HeadingDeg => transform.eulerAngles.y;
        public bool IsDriven => Driven == this;
        /// <summary>Машина выполняет задание (рабочий цикл, демо, маршрут двойника).</summary>
        public abstract bool IsWorking { get; }

        protected Rigidbody body;
        [NonSerialized] protected float rpm;
        [NonSerialized] Threats.Source threat;
        [NonSerialized] float yawDeg;
        [NonSerialized] protected bool poseInitialized;

        protected virtual void Awake()
        {
            body = GetComponent<Rigidbody>();
            if (terrain == null) terrain = Terrain.activeTerrain;
            yawDeg = transform.eulerAngles.y;
        }

        protected virtual void OnEnable()
        {
            all.Add(this);
            threat = Threats.Register(transform, 0f);
            if (engine != null) engine.Running = true;
        }

        protected virtual void OnDisable()
        {
            all.Remove(this);
            Threats.Unregister(threat);
            if (Driven == this) ExitDriving();
        }

        protected virtual void Update()
        {
            if (engine != null) engine.Rpm01 = Mathf.Clamp01(rpm);
            if (threat != null) threat.radius = SpeedMps > 0.3f || rpm > 0.4f ? 18f : 0f;
            if (Driven != this) return;
            var kb = Keyboard.current;
            if (kb == null || Village.Menu.PauseMenu.IsOpen) return;
            // Выход: F или Esc (Esc помечается обработанным — пауза не откроется в том же кадре).
            if (kb.fKey.wasPressedThisFrame || kb.escapeKey.wasPressedThisFrame && !Village.Core.SceneNav.EscapeConsumed)
            {
                if (kb.escapeKey.wasPressedThisFrame) Village.Core.SceneNav.ConsumeEscape();
                ExitDriving();
                return;
            }
            if (kb.cKey.wasPressedThisFrame) CabView = !CabView;
            brakeHeld = kb.spaceKey.isPressed;
            ReadDriverInput(kb);
        }

        /// <summary>Чтение клавиш вождения (Update); применение — в FixedUpdate машины.</summary>
        protected abstract void ReadDriverInput(Keyboard kb);
        /// <summary>Игрок сел: прервать автоматический цикл.</summary>
        protected abstract void OnEnterDriving();
        protected virtual void OnExitDriving() { }

        public void EnterDriving()
        {
            if (Driven == this) return;
            if (Driven != null) Driven.ExitDriving();
            Driven = this;
            CabView = false;
            OnEnterDriving();
            DrivenChanged?.Invoke(this);
            EventLog.Add($"Игрок сел в машину: {displayName}", transform.position, transform);
        }

        public void ExitDriving()
        {
            if (Driven != this) return;
            Driven = null;
            exitFrame = Time.frameCount;
            brakeHeld = false;
            OnExitDriving();
            DrivenChanged?.Invoke(null);
        }

        // ---------- Сохранение ----------

        public MachineSave Capture() => new()
        {
            id = machineId, position = transform.position, yaw = transform.eulerAngles.y, values = CaptureValues(),
        };

        public void Restore(MachineSave s)
        {
            if (s == null) return;
            yawDeg = s.yaw;
            var rot = Quaternion.Euler(0f, s.yaw, 0f);
            transform.SetPositionAndRotation(s.position, rot);
            if (body != null)
            {
                body.position = s.position;
                body.rotation = rot;
                if (!body.isKinematic) { body.linearVelocity = Vector3.zero; body.angularVelocity = Vector3.zero; }
            }
            RestoreValues(s.values);
        }

        protected virtual float[] CaptureValues() => Array.Empty<float>();
        protected virtual void RestoreValues(float[] values) { }

        // ---------- Движение по террейну (кинематические машины) ----------

        protected float GroundY(Vector3 p) =>
            terrain != null ? terrain.SampleHeight(p) + terrain.GetPosition().y : p.y;

        /// <summary>
        /// Поза машины на рельефе: высоты под четырьмя углами опорного контура (±halfWidth, ±halfLength) дают
        /// тангаж atan((h_пер − h_зад) / 2a) и крен atan((h_лев − h_прав) / 2b); высота центра — среднее.
        /// </summary>
        protected Pose GroundPose(Vector3 position, float yaw, float halfLength, float halfWidth)
        {
            var yawRot = Quaternion.Euler(0f, yaw, 0f);
            Vector3 f = yawRot * Vector3.forward, r = yawRot * Vector3.right;
            float fl = GroundY(position + f * halfLength - r * halfWidth), fr = GroundY(position + f * halfLength + r * halfWidth);
            float rl = GroundY(position - f * halfLength - r * halfWidth), rr = GroundY(position - f * halfLength + r * halfWidth);
            float pitch = Mathf.Atan2((fl + fr) - (rl + rr), 4f * halfLength) * Mathf.Rad2Deg;
            float roll = Mathf.Atan2((fl + rl) - (fr + rr), 4f * halfWidth) * Mathf.Rad2Deg;
            position.y = (fl + fr + rl + rr) * 0.25f;
            return new Pose(position, yawRot * Quaternion.Euler(-pitch, 0f, -roll));   // Euler(+x) — нос вниз, Euler(+z) — правый борт вверх
        }

        /// <summary>
        /// Есть ли препятствие на пути delta: SweepTest всего составного коллайдера машины. Террейн, кучи грунта,
        /// гранулы (их отвал толкает) и лёгкие тела не останавливают машину.
        /// </summary>
        protected bool Blocked(Vector3 delta)
        {
            if (body == null || delta.sqrMagnitude < 1e-8f) return false;
            float dist = delta.magnitude + 0.15f;
            foreach (var hit in body.SweepTestAll(delta / delta.magnitude, dist, QueryTriggerInteraction.Ignore))
            {
                var c = hit.collider;
                if (c is TerrainCollider || c.GetComponent<SoilHeap>() != null) continue;
                var rb = hit.rigidbody;
                if (rb != null && !rb.isKinematic && rb.mass < 300f) continue;
                if (rb != null && rb.transform.IsChildOf(transform)) continue;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Шаг гусеничной машины (кинематика): из скоростей гусениц v_L, v_R — скорость v = (v_L + v_R)/2 и рыскание
        /// ω = (v_L − v_R)/B (ConstructionMath.TankForward), новая поза по рельефу, ленты сдвигаются на v_L·Δt и v_R·Δt.
        /// Возвращает false, если путь вперёд/назад перекрыт (тогда машина только разворачивается на месте).
        /// </summary>
        protected bool TrackedStep(float vL, float vR, float gauge, TrackBelt left, TrackBelt right, float halfLength, float halfWidth, float dt)
        {
            if (!poseInitialized) { yawDeg = transform.eulerAngles.y; poseInitialized = true; }
            ConstructionMath.TankForward(vL, vR, gauge, out float v, out float omega);
            var pos = body != null ? body.position : transform.position;
            Vector3 fwd = Quaternion.Euler(0f, yawDeg, 0f) * Vector3.forward;
            Vector3 delta = fwd * (v * dt);
            bool free = !Blocked(delta);
            if (!free)
            {
                delta = Vector3.zero;
                float turn = 0.5f * (vL - vR);                  // разворот на месте разрешён
                vL = turn; vR = -turn;
                v = 0f;
            }
            yawDeg += omega * Mathf.Rad2Deg * dt;
            var pose = GroundPose(pos + delta, yawDeg, halfLength, halfWidth);
            if (body != null && body.isKinematic)
            {
                body.MovePosition(pose.position);
                body.MoveRotation(pose.rotation);
            }
            else transform.SetPositionAndRotation(pose.position, pose.rotation);
            SpeedMps = Mathf.Abs(v);
            bool place = NearCamera(90f);
            left?.Advance(vL * dt, place);
            right?.Advance(vR * dt, place);
            return free;
        }

        /// <summary>Поставить машину на рельеф без движения (после загрузки/в начале).</summary>
        protected void SnapToGround(float halfLength, float halfWidth)
        {
            yawDeg = transform.eulerAngles.y;
            poseInitialized = true;
            var pose = GroundPose(transform.position, yawDeg, halfLength, halfWidth);
            transform.SetPositionAndRotation(pose.position, pose.rotation);
            if (body != null) { body.position = pose.position; body.rotation = pose.rotation; }
        }

        protected float Yaw => yawDeg;

        protected bool NearCamera(float distance)
        {
            var cam = Camera.main;
            return cam == null || (cam.transform.position - transform.position).sqrMagnitude < distance * distance;
        }

        /// <summary>
        /// Навигация гусеничной машины к точке: разворот на месте, если цель сбоку (|ошибка курса| > 35°), иначе
        /// движение с подруливанием ω = k·ошибка. reverse — ехать задом (курс сравнивается с −forward).
        /// Возвращает требуемые v, ω; arrived — точка достигнута (ближе tolerance).
        /// </summary>
        protected void SteerTo(Vector3 target, bool reverse, float vMax, float tolerance, out float v, out float omega, out bool arrived)
        {
            Vector3 pos = body != null ? body.position : transform.position;
            Vector3 to = target - pos;
            to.y = 0f;
            float dist = to.magnitude;
            arrived = dist < tolerance;
            v = 0f; omega = 0f;
            if (arrived) return;
            Vector3 heading = Quaternion.Euler(0f, yawDeg, 0f) * (reverse ? Vector3.back : Vector3.forward);
            float err = Vector3.SignedAngle(heading, to, Vector3.up);      // >0 — цель справа
            omega = Mathf.Clamp(err * 0.05f, -0.6f, 0.6f);                 // рад/с
            if (Mathf.Abs(err) > 35f) return;                              // сначала развернуться на месте
            float speed = Mathf.Min(vMax, 0.6f + dist * 0.5f) * Mathf.Cos(err * Mathf.Deg2Rad);
            v = reverse ? -speed : speed;
        }

        /// <summary>Развернуться на месте к курсу yawTarget; true — готово.</summary>
        protected bool TurnTo(float yawTarget, out float omega)
        {
            float err = Mathf.DeltaAngle(yawDeg, yawTarget);
            omega = Mathf.Clamp(err * 0.05f, -0.5f, 0.5f);
            return Mathf.Abs(err) < 1.5f;
        }
    }
}
