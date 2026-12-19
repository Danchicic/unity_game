using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Дворовая собака на цепи у будки: днём лежит, сидит или бродит в радиусе цепи, на чужого у забора лает и
    /// бросается к нему (до длины цепи); лай подхватывают соседские собаки — «цепочка лая по улице» (каждая лает не
    /// чаще раза в 20 с, поэтому волна затухает). Бегущая собака — угроза для кур (Threats). Ночью спит у будки.
    /// Потребности: отдых (ночь), бдительность (лай), страх не нужен.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class YardDog : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.Animals.Dogs");
        public static readonly List<YardDog> All = new();
        static float chainTime = -100f;
        static Vector3 chainPoint;

        public string nickname = "Шарик";
        public int yard = -1;
        public QuadrupedRig rig;
        [Tooltip("Точка крепления цепи (у входа в будку), мир.")]
        public Vector3 anchor;
        public float chain = 3f;
        [Tooltip("Куда смотрит лежащая собака (обычно на улицу).")]
        public float restYaw;
        public float walkSpeed = 1.1f;
        public float runSpeed = 3.2f;
        public float noticeDistance = 13f;

        public bool Barking => barkTimer > 0f;
        public string StateText { get; private set; } = "Лежит у будки";

        Threats.Source threat;
        float heading, speed, wantSpeed, thinkTimer, barkTimer, idleTimer, lastBark = -100f;
        Vector3 target;
        QuadrupedRig.Pose pose = QuadrupedRig.Pose.Lie;
        Transform barkAt;

        void Awake()
        {
            if (rig == null) rig = GetComponent<QuadrupedRig>();
            heading = restYaw;
            target = transform.position;
            thinkTimer = Random.Range(0f, 0.5f);
        }

        void OnEnable()
        {
            All.Add(this);
            threat = Threats.Register(transform, 0f);
        }

        void OnDisable()
        {
            All.Remove(this);
            Threats.Unregister(threat);
        }

        public string Describe() => $"Собака {nickname} — {StateText}";

        void Update()
        {
            using (Marker.Auto())
            {
                float dt = Mathf.Min(Time.deltaTime, 0.1f);
                thinkTimer -= dt;
                barkTimer -= dt;
                idleTimer -= dt;
                if (thinkTimer <= 0f)
                {
                    thinkTimer = 0.3f;
                    Think();
                }

                Vector3 pos = transform.position;
                Vector3 next = AnimalSteer.Step(pos, ref heading, ref speed, target, wantSpeed, 260f, 6f, dt, 0.12f, out float travelled);
                // Цепь: дальше chain от кола не уйти — проекция на окружность.
                Vector3 off = next - anchor;
                off.y = 0f;
                if (off.magnitude > chain) next = anchor + off.normalized * chain;
                next.y = AnimalWorld.GroundHeight(next);
                if (barkAt != null && speed < 0.2f)
                {
                    // Стоит и лает — поворачивается к тому, на кого лает.
                    Vector3 to = barkAt.position - next;
                    if (to.sqrMagnitude > 0.01f)
                    {
                        float yaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
                        float step = Mathf.Clamp(Mathf.DeltaAngle(heading, yaw), -200f * dt, 200f * dt);
                        heading += step;
                        travelled += Mathf.Abs(step) * Mathf.Deg2Rad * 0.12f;
                    }
                }
                transform.SetPositionAndRotation(next, Quaternion.Euler(0f, heading, 0f));
                threat.radius = speed > 1.5f ? 4f : Barking ? 2.5f : 0f;

                if (rig != null)
                {
                    rig.HeadExtra = Barking ? -18f * Mathf.Abs(Mathf.Sin(Time.time * 11f)) : 0f;
                    var cam = Camera.main;
                    bool visible = cam == null || (next - cam.transform.position).sqrMagnitude < 120f * 120f;
                    rig.Step(travelled, speed, speed > 0.05f ? QuadrupedRig.Pose.Stand : pose, dt, visible);
                }
            }
        }

        void Think()
        {
            Vector3 pos = transform.position;
            // Чужой у забора: ближайший житель не из этого двора.
            Transform stranger = null;
            float best = noticeDistance * noticeDistance * (GameClock.IsNight ? 0.25f : 1f);
            foreach (var v in Villager.All)
            {
                if (v == null || v.Hidden || v.homeYard == yard) continue;
                float d = (v.transform.position - pos).sqrMagnitude;
                if (d < best) { best = d; stranger = v.transform; }
            }

            if (stranger != null)
            {
                Bark(stranger);
                Vector3 dir = stranger.position - anchor;
                dir.y = 0f;
                target = anchor + Vector3.ClampMagnitude(dir, chain * 0.95f);
                wantSpeed = runSpeed;
                StateText = "Лает на чужого";
                return;
            }

            // Подхватить лай соседей: услышали недавний лай в 70 м — тоже лаем (не чаще раза в 20 с).
            if (Time.time - chainTime < 2.5f && Time.time - lastBark > 20f)
            {
                float d = (chainPoint - pos).sqrMagnitude;
                if (d > 4f && d < 70f * 70f && Random.value < 0.5f)
                {
                    Bark(null);
                    StateText = "Подлаивает соседям";
                    wantSpeed = 0f;
                    return;
                }
            }
            if (Barking) return;
            barkAt = null;

            if (GameClock.IsNight)
            {
                Rest(QuadrupedRig.Pose.Lie, "Спит у будки");
                return;
            }
            if (idleTimer > 0f) return;
            float r = Random.value;
            if (r < 0.45f) Rest(QuadrupedRig.Pose.Lie, "Лежит у будки");
            else if (r < 0.7f) Rest(QuadrupedRig.Pose.Sit, "Сидит, сторожит");
            else
            {
                Vector2 c = Random.insideUnitCircle * chain;
                target = anchor + new Vector3(c.x, 0f, c.y);
                wantSpeed = walkSpeed;
                StateText = "Бродит на цепи";
                pose = QuadrupedRig.Pose.Stand;
            }
            idleTimer = Random.Range(6f, 20f);
        }

        void Rest(QuadrupedRig.Pose p, string text)
        {
            pose = p;
            StateText = text;
            if (p == QuadrupedRig.Pose.Lie)
            {
                Vector3 rad = new(Mathf.Sin(restYaw * Mathf.Deg2Rad), 0f, Mathf.Cos(restYaw * Mathf.Deg2Rad));
                target = anchor + rad * 0.4f;
                wantSpeed = walkSpeed;
            }
            else wantSpeed = 0f;
        }

        void Bark(Transform at)
        {
            barkAt = at;
            barkTimer = Random.Range(2.5f, 4.5f);
            lastBark = Time.time;
            chainTime = Time.time;
            chainPoint = transform.position;
            pose = QuadrupedRig.Pose.Stand;
        }
    }
}
