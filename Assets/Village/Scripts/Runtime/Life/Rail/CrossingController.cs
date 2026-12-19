using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.AI;

namespace Village.Life
{
    /// <summary>
    /// Охраняемый переезд: по Close() начинают попеременно мигать красные огни, через lowerDelay опускаются
    /// шлагбаумы (Kinematic Rigidbody, поворот через MoveRotation в FixedUpdate), включаются NavMeshObstacle
    /// поперёк дороги — жители не выходят на путь; машины читают RailCrossing.Closed. По Open() шлагбаумы
    /// поднимаются, огни гаснут, когда стрелы встали вертикально. В открытом состоянии медленно мигает
    /// бело-лунный огонь. Огни переключаются заменой материала (emission вкл/выкл), без MaterialPropertyBlock.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class CrossingController : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.Crossing");

        [Header("Шлагбаумы")]
        public Rigidbody[] barriers;
        [Tooltip("Мировые повороты стрел в закрытом (горизонтальном) положении.")]
        public Quaternion[] closedRotations;
        public Vector3 localAxis = Vector3.forward;
        public float openAngle = 80f;
        [Tooltip("Время подъёма/опускания, с.")]
        public float moveSeconds = 5f;
        [Tooltip("Сколько мигают огни до начала опускания, с.")]
        public float lowerDelay = 4f;

        [Header("Огни")]
        public Renderer[] redLeft, redRight, moonLamps;
        public Material redOn, redOff, moonOn, moonOff;
        public float blinkPeriod = 1f;

        [Header("Ожидание")]
        public NavMeshObstacle[] obstacles;

        bool closing;
        float angle, closedTime, blinkTime;
        int lastPhase = -1;

        public bool IsClosed => RailCrossing.Closed;

        void Awake()
        {
            angle = openAngle;
            RailCrossing.Position = transform.position;
            RailCrossing.Closed = false;
            if (barriers != null)
                foreach (var b in barriers)
                {
                    if (b == null) continue;
                    b.isKinematic = true;
                    b.interpolation = RigidbodyInterpolation.Interpolate;
                }
            SetObstacles(false);
        }

        /// <summary>Поезд на подходе: огни, затем шлагбаумы вниз.</summary>
        public void Close()
        {
            if (closing) return;
            closing = true;
            closedTime = 0f;
            RailCrossing.Closed = true;
            SetObstacles(true);
        }

        /// <summary>Поезд прошёл: шлагбаумы вверх; переезд откроется, когда стрелы поднимутся.</summary>
        public void Open() => closing = false;

        void FixedUpdate()
        {
            using (Marker.Auto())
            {
                float dt = Time.fixedDeltaTime;
                if (closing) closedTime += dt;
                float target = closing && closedTime >= lowerDelay ? 0f : openAngle;
                float rate = openAngle / Mathf.Max(0.1f, moveSeconds);
                angle = Mathf.MoveTowards(angle, target, rate * dt);
                // Плавный старт и остановка стрелы: угол через smoothstep от доли хода.
                float k = angle / Mathf.Max(1f, openAngle);
                float shown = openAngle * k * k * (3f - 2f * k);
                if (barriers != null)
                    for (int i = 0; i < barriers.Length; i++)
                        if (barriers[i] != null && closedRotations != null && i < closedRotations.Length)
                            barriers[i].MoveRotation(closedRotations[i] * Quaternion.AngleAxis(shown, localAxis));

                if (!closing && RailCrossing.Closed && angle >= openAngle - 0.01f)
                {
                    RailCrossing.Closed = false;
                    SetObstacles(false);
                }
            }
        }

        void Update()
        {
            using (Marker.Auto())
            {
                blinkTime += Time.deltaTime;
                // Фаза: 0/1 — красные попеременно (закрыт), 2/3 — лунный огонь вкл/выкл (открыт), раз в полпериода.
                int half = (int)(blinkTime / (blinkPeriod * 0.5f)) & 1;
                int phase = RailCrossing.Closed ? half : 2 + half;
                if (phase == lastPhase) return;
                lastPhase = phase;
                Set(redLeft, phase == 0 ? redOn : redOff);
                Set(redRight, phase == 1 ? redOn : redOff);
                Set(moonLamps, phase == 2 ? moonOn : moonOff);
            }
        }

        static void Set(Renderer[] renderers, Material m)
        {
            if (renderers == null || m == null) return;
            foreach (var r in renderers)
                if (r != null && r.sharedMaterial != m) r.sharedMaterial = m;
        }

        void SetObstacles(bool on)
        {
            if (obstacles == null) return;
            foreach (var o in obstacles)
                if (o != null) o.enabled = on;
        }

        void OnDestroy()
        {
            RailCrossing.Closed = false;
        }
    }
}
