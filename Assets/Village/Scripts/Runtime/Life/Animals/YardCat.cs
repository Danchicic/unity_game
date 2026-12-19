using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Кошка двора: сидит на крыльце, спит на солнышке, сидит на поленнице; иногда переходит между местами.
    /// Высокие места — прыжок по параболе y = y0 + (y1 − y0)·t + 4h·t(1 − t). Завидев собаку ближе 7 м,
    /// убегает на самое высокое место. Потребности: отдых (сон), безопасность.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class YardCat : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.Animals.Cats");
        public static readonly List<YardCat> All = new();

        public string nickname = "Мурка";
        public int yard = -1;
        public QuadrupedRig rig;
        [Tooltip("Места кошки (мир, с высотой): крыльцо, солнечное пятно, верх поленницы.")]
        public Vector3[] spots = new Vector3[0];
        public float walkSpeed = 0.7f;
        public float runSpeed = 3f;

        public string StateText { get; private set; } = "Сидит";

        float heading, speed, wantSpeed, thinkTimer, idleTimer, jumpT = -1f;
        int at = 0, goingTo = -1, jumpTarget = -1;
        Vector3 jumpFrom, jumpTo;
        QuadrupedRig.Pose pose = QuadrupedRig.Pose.Sit;

        void Awake()
        {
            if (rig == null) rig = GetComponent<QuadrupedRig>();
            heading = transform.eulerAngles.y;
            thinkTimer = Random.Range(0f, 1f);
        }

        void OnEnable() => All.Add(this);
        void OnDisable() => All.Remove(this);

        void Start()
        {
            if (spots.Length == 0) return;
            at = Random.Range(0, spots.Length);
            transform.position = spots[at];
        }

        public string Describe() => $"Кошка {nickname} — {StateText}";

        bool Elevated(int i) => spots[i].y - AnimalWorld.GroundHeight(spots[i]) > 0.3f;

        void Update()
        {
            using (Marker.Auto())
            {
                if (spots.Length == 0) return;
                float dt = Mathf.Min(Time.deltaTime, 0.1f);
                float travelled = 0f;
                if (jumpT >= 0f)
                {
                    // Прыжок: за 0,45 с по параболе с подъёмом h = 0,35 м над прямой.
                    jumpT = Mathf.Min(1f, jumpT + dt / 0.45f);
                    Vector3 p = Vector3.Lerp(jumpFrom, jumpTo, jumpT);
                    p.y += 4f * 0.35f * jumpT * (1f - jumpT);
                    travelled = (p - transform.position).magnitude;
                    transform.position = p;
                    if (jumpT >= 1f)
                    {
                        jumpT = -1f;
                        if (jumpTarget >= 0) { at = jumpTarget; goingTo = -1; }      // запрыгнула на место
                    }
                }
                else
                {
                    thinkTimer -= dt;
                    idleTimer -= dt;
                    if (thinkTimer <= 0f) { thinkTimer = 0.35f; Think(); }
                    if (goingTo >= 0)
                    {
                        Vector3 pos = transform.position;
                        bool onHigh = at >= 0 && Elevated(at) && (pos - spots[at]).sqrMagnitude < 0.04f;
                        if (onHigh)
                        {
                            // Спрыгнуть с высокого места на землю перед ним.
                            Vector3 down = pos + (spots[goingTo] - pos).normalized * 0.8f;
                            down.y = AnimalWorld.GroundHeight(down);
                            StartJump(pos, down, -1);
                        }
                        else
                        {
                            Vector3 goal = spots[goingTo];
                            bool high = Elevated(goingTo);
                            Vector3 approach = goal;
                            if (high)
                            {
                                Vector3 from = goal - pos;
                                from.y = 0f;
                                approach = goal - from.normalized * 0.7f;
                            }
                            Vector3 next = AnimalSteer.Step(pos, ref heading, ref speed, approach, wantSpeed, 300f, 8f, dt, 0.06f, out travelled);
                            next.y = AnimalWorld.GroundHeight(next);
                            transform.SetPositionAndRotation(next, Quaternion.Euler(0f, heading, 0f));
                            Vector3 flat = approach - next;
                            flat.y = 0f;
                            if (flat.magnitude < 0.08f)
                            {
                                if (high) StartJump(next, goal, goingTo);
                                else { at = goingTo; goingTo = -1; }
                            }
                        }
                    }
                }

                if (rig != null)
                {
                    var cam = Camera.main;
                    bool visible = cam == null || (transform.position - cam.transform.position).sqrMagnitude < 90f * 90f;
                    rig.Step(travelled, Mathf.Max(speed, jumpT >= 0f ? 1f : 0f), goingTo >= 0 || jumpT >= 0f ? QuadrupedRig.Pose.Stand : pose, dt, visible);
                }
            }
        }

        void StartJump(Vector3 from, Vector3 to, int target)
        {
            jumpFrom = from;
            jumpTo = to;
            jumpT = 0f;
            jumpTarget = target;
            if (target < 0) at = -1;                // спрыгнула — дальше идёт к goingTo по земле
            Vector3 d = to - from;
            if (new Vector2(d.x, d.z).sqrMagnitude > 1e-4f) heading = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
            transform.rotation = Quaternion.Euler(0f, heading, 0f);
            speed = 0f;
        }

        void Think()
        {
            Vector3 pos = transform.position;
            // Собака рядом (не на цепи у своей будки далеко) — на самое высокое место.
            foreach (var dog in YardDog.All)
            {
                if ((dog.transform.position - pos).sqrMagnitude > 7f * 7f) continue;
                int high = Highest();
                if (high >= 0 && high != at && goingTo != high)
                {
                    goingTo = high;
                    wantSpeed = runSpeed;
                    StateText = "Удирает от собаки";
                }
                return;
            }
            if (goingTo >= 0 || idleTimer > 0f) return;
            float r = Random.value;
            if (r < 0.25f && spots.Length > 1)
            {
                int next = Random.Range(0, spots.Length);
                if (next != at)
                {
                    goingTo = next;
                    wantSpeed = walkSpeed;
                    StateText = "Идёт по своим делам";
                    idleTimer = 20f;
                    return;
                }
            }
            bool sleepy = GameClock.IsNight || GameClock.InWindow(12f, 15f);
            pose = sleepy || r > 0.7f ? QuadrupedRig.Pose.Lie : QuadrupedRig.Pose.Sit;
            StateText = pose == QuadrupedRig.Pose.Lie ? "Спит" : at >= 0 && Elevated(at) ? "Сидит на поленнице" : "Сидит, умывается";
            idleTimer = Random.Range(15f, 45f);
        }

        int Highest()
        {
            int best = -1;
            float h = 0.3f;
            for (int i = 0; i < spots.Length; i++)
            {
                float e = spots[i].y - AnimalWorld.GroundHeight(spots[i]);
                if (e > h) { h = e; best = i; }
            }
            return best;
        }
    }
}
