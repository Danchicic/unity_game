using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.AI;
using Village.Characters;
using Village.Transforms;

namespace Village.Life
{
    /// <summary>
    /// Житель с потребностями (голод, энергия, гигиена, общение, досуг, долг) по модели «потребности + умные
    /// объекты»: свободный житель оценивает все доступные действия (прибавка к потребностям × срочность, роль,
    /// окно расписания, расстояние) и выполняет лучшее — подойти к слоту → действие → изменение мира и потребностей.
    /// Игрок вмешивается очередью команд (до 6) через круговое меню или прямым управлением (V).
    /// Рядом с камерой житель ходит NavMeshAgent'ом, вдали — по заранее посчитанному пути без агента.
    /// Кадровый тик (<see cref="Tick"/>) и решения (<see cref="Think"/>) раздаёт <see cref="Population"/>.
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(NavMeshAgent))]
    public sealed partial class Villager : MonoBehaviour
    {
        static readonly ProfilerMarker ThinkMarker = new("Life.Villager.Think");
        static readonly ProfilerMarker MoveMarker = new("Life.Villager.Move");
        static readonly int SpeedId = Animator.StringToHash("Speed");
        static readonly int MotionSpeedId = Animator.StringToHash("MotionSpeed");
        static readonly int GroundedId = Animator.StringToHash("Grounded");
        static readonly int FreeFallId = Animator.StringToHash("FreeFall");

        /// <summary>Скорость, под которую снят клип ходьбы Starter Assets (порог 2 в бленд-дереве), м/с.</summary>
        const float AnimWalkSpeed = 2f;
        /// <summary>Скорость под прямым управлением, с которой житель «бежит» и пугает скот, м/с.</summary>
        const float ThreatRunSpeed = 3.5f;

        public static readonly List<Villager> All = new();

        /// <summary>Выбранный игроком житель (кольцо под ногами, панель HUD, круговое меню).</summary>
        public static Villager Selected { get; private set; }

        public static void Select(Villager v)
        {
            if (Selected == v) return;
            Selected = v;
            SelectableObject.Select(v != null ? v.GetComponent<SelectableObject>() : null);
        }

        public enum State { Idle, Walking, Acting, Inside, Controlled }

        public sealed class Command
        {
            public ActionDef action;
            public SmartObject target;
            public Vector3 point;
            public Villager partner;
            public string Label => action == ActionCatalog.GoTo ? "Идти" : action.name;
        }

        [Header("Кто это")]
        public string displayName = "Житель";
        public Role role = Role.Adult;
        public int homeYard = -1;
        public bool family;
        public float walkSpeed = 1.6f;
        [Tooltip("Цвет одежды — для портрета в HUD (материал одежды задаёт сборщик).")]
        public Color outfitColor = new(0.4f, 0.47f, 0.6f);

        public readonly float[] needs = { 70f, 80f, 70f, 60f, 60f, 60f };
        public readonly List<Command> queue = new();

        public State CurrentState { get; private set; }
        public string Bubble { get; private set; } = "";
        public ActionDef CurrentAction => action;
        public SmartObject CurrentObject => target;
        public Villager CurrentPartner => partner;
        /// <summary>Текущее действие поставил игрок (его можно отменить ПКМ по чипу).</summary>
        public bool CurrentIsOrder => action != null && ordered;
        public bool UsingAgent => agent != null && agent.enabled;
        public bool Hidden => hidden;
        public float Mood
        {
            get
            {
                float sum = 0f;
                foreach (var n in needs) sum += n;
                return sum / needs.Length;
            }
        }
        /// <summary>Уровень анимации: 0 — полная, 1 — 15 Гц, 2 — выключена (выставляет Population).</summary>
        [System.NonSerialized] public int animLod;
        [System.NonSerialized] public float nextThink;
        /// <summary>Накопленное время для редких тиков дальних жителей (раздаёт Population).</summary>
        [System.NonSerialized] public float pendingDt;

        NavMeshAgent agent;
        Animator animator;
        VillagerController control;
        CharacterController characterController;
        CapsuleCollider capsule;
        Renderer[] renderers;
        Threats.Source threat;
        readonly PathFollower path = new();

        ActionDef action;
        SmartObject target;
        Villager partner;
        int slot = -1;
        Vector3 goal;
        float actionLeft;
        bool wantAgent, hidden, ordered;
        Vector3 lastPosition, stuckRef;
        float smoothedSpeed, animBlend, stuckClock, partnerClock, animClock;
        int repaths;

        void Awake()
        {
            agent = GetComponent<NavMeshAgent>();
            animator = GetComponent<Animator>();
            control = GetComponent<VillagerController>();
            characterController = GetComponent<CharacterController>();
            capsule = GetComponent<CapsuleCollider>();
            renderers = GetComponentsInChildren<Renderer>();
            agent.enabled = false;
            agent.updateUpAxis = true;
            agent.speed = walkSpeed;
            if (control != null)
            {
                control.ControlChanged += OnControlChanged;
                if (!control.IsControlled)
                {
                    control.enabled = false;
                    if (characterController != null) characterController.enabled = false;
                }
            }
            lastPosition = transform.position;
        }

        void OnEnable() => All.Add(this);

        void OnDisable()
        {
            All.Remove(this);
            target?.Release(this);
            if (Selected == this) Select(null);
            SetThreat(false);
        }

        void OnDestroy()
        {
            if (control != null) control.ControlChanged -= OnControlChanged;
        }

        // ---------- Команды игрока ----------

        public bool Enqueue(ActionDef a, SmartObject obj = null, Vector3 point = default, Villager with = null)
        {
            if (queue.Count >= 6 || CurrentState == State.Controlled) return false;
            queue.Add(new Command { action = a, target = obj, point = point, partner = with });
            // Как в Sims: команда игрока прерывает то, что житель выбрал сам.
            if (CurrentState == State.Idle || (action != null && !ordered)) Interrupt();
            return true;
        }

        /// <summary>Команда «срочно»: прерывает текущее действие (ЛКМ по земле — идти сюда).</summary>
        public void OrderNow(ActionDef a, SmartObject obj = null, Vector3 point = default, Villager with = null)
        {
            if (CurrentState == State.Controlled) return;
            queue.Insert(0, new Command { action = a, target = obj, point = point, partner = with });
            if (queue.Count > 6) queue.RemoveAt(queue.Count - 1);
            Interrupt();
        }

        public void CancelQueued(int index)
        {
            if (index >= 0 && index < queue.Count) queue.RemoveAt(index);
        }

        public void CancelCurrent()
        {
            if (CurrentState == State.Controlled) return;
            Interrupt();
        }

        void Interrupt()
        {
            Finish(false);
            nextThink = 0f;
        }

        /// <summary>
        /// Почему житель не может выполнить действие на объекте (null — может). Текст идёт серой подписью
        /// в круговое меню.
        /// </summary>
        public string WhyNot(ActionDef a, SmartObject obj)
        {
            if (CurrentState == State.Controlled) return "под управлением";
            if (!a.AllowedFor(role)) return a.roles != null && a.roles.Length > 0 && a.roles[0] == Role.Child
                ? "только дети"
                : "не по роли: " + ActionCatalog.RoleName(role).ToLower();
            if (obj != null && a.ownerOnly && obj.ownerYard >= 0 && obj.ownerYard != homeYard) return "чужой двор";
            if (!a.InWindow()) return a.from2 >= 0f
                ? $"с {Clock(a.from)} до {Clock(a.to)} и с {Clock(a.from2)} до {Clock(a.to2)}"
                : $"только с {Clock(a.from)} до {Clock(a.to)}";
            if (obj != null && !obj.HasFreeSlot() && obj != target) return "занято";
            if (queue.Count >= 6) return "очередь полна";
            return null;
        }

        static string Clock(float hour) => $"{(int)hour}:{(int)(hour % 1f * 60f + 0.5f):00}";

        // ---------- Решения ----------

        public void Think()
        {
            if (CurrentState != State.Idle) return;
            using (ThinkMarker.Auto())
            {
                nextThink = Time.time + Random.Range(2f, 4f);
                while (queue.Count > 0)
                {
                    var c = queue[0];
                    queue.RemoveAt(0);
                    if (Begin(c.action, c.target, c.point, c.partner, true)) return;
                }

                Vector3 pos = transform.position;
                float best = 0f;
                ActionDef bestAction = null;
                SmartObject bestObject = null;
                Villager bestPartner = null;
                foreach (var o in SmartObject.All)
                {
                    if (o.kind == SmartKind.Cow || !o.isActiveAndEnabled) continue;
                    if (o.ownerYard >= 0 && o.ownerYard != homeYard) continue;      // чужие дворы не рассматриваем вовсе
                    float dist = Vector3.Distance(pos, o.transform.position);
                    if (dist > 480f || !o.HasFreeSlot()) continue;
                    foreach (var a in o.Actions)
                    {
                        if (!a.AllowedFor(role) || (a.ownerOnly && o.ownerYard != homeYard) || !a.InWindow()) continue;
                        float s = Score(a, dist) * Random.Range(0.85f, 1.15f);
                        if (s > best) { best = s; bestAction = a; bestObject = o; }
                    }
                }

                // Поболтать с соседом поблизости.
                if (needs[(int)Need.Social] < 55f)
                {
                    foreach (var other in All)
                    {
                        if (other == this || !other.CanChat) continue;
                        float d = Vector3.Distance(pos, other.transform.position);
                        if (d > 30f) continue;
                        var chat = role == Role.Pensioner && other.role == Role.Pensioner ? ActionCatalog.Gossip : ActionCatalog.Chat;
                        float s = Score(chat, d) * Random.Range(0.9f, 1.2f);
                        if (s > best) { best = s; bestAction = chat; bestObject = null; bestPartner = other; }
                    }
                }

                if (bestAction != null && best > 2.5f && Begin(bestAction, bestObject, default, bestPartner, false)) return;

                // Делать нечего — пройтись у дома.
                Vector3 anchor = Population.HomeDoor(homeYard, pos);
                var offset = Random.insideUnitCircle * 10f;
                Begin(ActionCatalog.Stroll, null, anchor + new Vector3(offset.x, 0f, offset.y), null, false);
            }
        }

        bool CanChat => CurrentState == State.Idle ||
                        (CurrentState == State.Acting && action != null && !action.job && action.effect != ActionEffect.Chat && !hidden);

        /// <summary>
        /// Полезность действия: Σ прибавка_i · (3·дефицит_i² + 0,08), дефицит = (100 − потребность)/100 —
        /// квадрат делает срочную потребность много важнее слегка просевшей. Делим на (1 + d/110): объект
        /// в 110 м вдвое «дешевле» соседнего.
        /// </summary>
        float Score(ActionDef a, float distance)
        {
            float s = 0f;
            for (int i = 0; i < 6; i++)
            {
                float g = a.gains[i];
                if (g > 0f)
                {
                    float lack = (100f - needs[i]) / 100f;
                    s += g * (lack * lack * 3f + 0.08f);
                }
                else s += g * 0.05f;
            }
            float h = GameClock.Hour;
            bool night = h >= 21.5f || h < 5.5f;
            if (a.sleep) s *= night ? 5f : needs[(int)Need.Energy] < 12f ? 1f : 0.04f;
            else if (night && !a.indoors) s *= 0.12f;
            if (a.job && a.roles != null && System.Array.IndexOf(a.roles, Role.Adult) < 0 && a.AllowedFor(role)) s *= 1.6f;
            return s / (1f + distance / 110f);
        }

        bool Begin(ActionDef a, SmartObject obj, Vector3 point, Villager with, bool order)
        {
            ReleaseTarget();
            action = a;
            target = obj;
            partner = with;
            ordered = order;
            Vector3 raw;
            if (obj != null)
            {
                slot = obj.Reserve(this);
                if (slot < 0) { action = null; target = null; return false; }
                raw = obj.SlotPosition(slot);
            }
            else if (with != null)
            {
                Vector3 toMe = transform.position - with.transform.position;
                toMe.y = 0f;
                raw = with.transform.position + (toMe.sqrMagnitude > 0.01f ? toMe.normalized : Vector3.forward) * 1.1f;
            }
            else raw = point;

            if (!NavAreas.Snap(raw, out goal, 5f)) { ReleaseTarget(); action = null; return false; }

            if (Flat(goal - transform.position) < 0.5f) { StartActing(); return true; }

            CurrentState = State.Walking;
            Bubble = a == ActionCatalog.GoTo || a == ActionCatalog.Stroll ? a.bubble : "→ " + a.name;
            stuckClock = partnerClock = 0f;
            stuckRef = transform.position;
            repaths = 0;
            if (wantAgent) EnableAgent();
            else if (!path.Plan(transform.position, goal)) { Finish(false); return false; }
            return true;
        }

        // ---------- Движение и действия ----------

        /// <summary>Игровых часов за dt секунд масштабированного времени (сутки = 24 мин → 1/60 ч в секунду).</summary>
        static float GameHours(float dt) => dt * (GameClock.Instance != null ? GameClock.Instance.HoursPerSecond : 1f / 60f);

        /// <summary>Шаг жителя: потребности, ходьба, действие, аниматор. dt — время с прошлого тика (у дальних — накопленное).</summary>
        public void Tick(float dt)
        {
            if (dt <= 0f) return;
            if (CurrentState == State.Controlled) { TickControlled(dt); return; }

            using (MoveMarker.Auto())
            {
                bool wasWalking = CurrentState == State.Walking;   // кадр прихода к цели — ещё ходьба, не «скольжение»
                Decay(GameHours(dt));
                switch (CurrentState)
                {
                    case State.Walking: Walk(dt); break;
                    case State.Acting:
                    case State.Inside: Act(dt); break;
                }

                Vector3 delta = transform.position - lastPosition;
                delta.y = 0f;
                float speed = delta.magnitude / dt;
                // «Скольжение» для приёмки: житель не идёт, а его позиция меняется быстрее 0,8 м/с.
                if (!wasWalking && CurrentState != State.Walking && speed > 0.8f && !hidden) LifeStats.SlideEvents++;
                // Экспоненциальное сглаживание: k = 1 − e^(−10·dt) не зависит от частоты кадров.
                smoothedSpeed = Mathf.Lerp(smoothedSpeed, CurrentState == State.Walking ? speed : 0f, 1f - Mathf.Exp(-10f * dt));
                lastPosition = transform.position;
                Animate(dt);
            }
        }

        void TickControlled(float dt)
        {
            Vector3 delta = transform.position - lastPosition;
            delta.y = 0f;
            float speed = delta.magnitude / dt;
            lastPosition = transform.position;
            Decay(GameHours(dt));
            // Бегущий человек пугает скот (Threats читают животные).
            if (threat != null) threat.radius = speed > ThreatRunSpeed ? 12f : 0f;
        }

        /// <summary>
        /// Против скольжения ног: клип ходьбы снят под 2 м/с (с учётом масштаба — 2·scale), поэтому параметр
        /// бленда Speed держим не ниже порога ходьбы, а скорость проигрывания MotionSpeed = v / Speed.
        /// Шаг клипа × темп = реальная скорость, ноги не едут по земле.
        /// </summary>
        void Animate(float dt)
        {
            if (animator == null) return;
            float scale = Mathf.Max(0.3f, transform.localScale.y);
            float v = smoothedSpeed / scale;                       // скорость в «масштабе клипа»
            float wanted = v > 0.08f ? Mathf.Max(v, AnimWalkSpeed) : 0f;
            animBlend = Mathf.MoveTowards(animBlend, wanted, 12f * dt);
            float playback = animBlend > 0.05f ? Mathf.Clamp(v / animBlend, 0.25f, 1.5f) : 1f;
            animator.SetFloat(SpeedId, animBlend);
            animator.SetFloat(MotionSpeedId, playback);
            animator.SetBool(GroundedId, true);
            animator.SetBool(FreeFallId, false);
            bool full = animLod == 0 && !hidden;
            if (animator.enabled != full) animator.enabled = full;
            if (animLod == 1 && !hidden)
            {
                animClock += dt;
                if (animClock >= 1f / 15f) { animator.Update(animClock); animClock = 0f; }
            }
        }

        void Decay(float hours)
        {
            if (hours <= 0f) return;
            bool worker = role != Role.Adult && role != Role.Pensioner && role != Role.Child;
            Drain(Need.Hunger, 5f * hours);
            if (!(action != null && action.sleep && CurrentState == State.Inside)) Drain(Need.Energy, 3.6f * hours);
            Drain(Need.Hygiene, 2.2f * hours);
            Drain(Need.Social, 3.5f * hours);
            Drain(Need.Fun, 3.5f * hours);
            Drain(Need.Duty, (worker ? 6f : role == Role.Child ? 2f : 3.5f) * hours);
        }

        void Drain(Need n, float amount) => needs[(int)n] = Mathf.Clamp(needs[(int)n] - amount, 0f, 100f);

        void Walk(float dt)
        {
            bool arrived;
            if (agent.enabled)
            {
                if (!agent.pathPending && agent.pathStatus == NavMeshPathStatus.PathInvalid) { Repath(); return; }
                arrived = !agent.pathPending && agent.remainingDistance <= agent.stoppingDistance + 0.3f;
            }
            else
            {
                Vector3 p = path.Advance(transform.position, walkSpeed * dt, out var dir);
                // На террейне ставим ноги точно на землю; на мосту и пандусах остаётся высота NavMesh.
                var terrain = Terrain.activeTerrain;
                if (terrain != null)
                {
                    float ground = terrain.SampleHeight(p) + terrain.transform.position.y;
                    if (Mathf.Abs(ground - p.y) < 0.6f) p.y = ground;
                }
                transform.position = p;
                if (dir.sqrMagnitude > 0.01f)
                    transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(dir), 1f - Mathf.Exp(-10f * dt));
                arrived = !path.HasPath;
            }

            // Идём к соседу — догоняем его, если он отошёл.
            if (partner != null)
            {
                partnerClock += dt;
                if (partnerClock > 1.5f)
                {
                    partnerClock = 0f;
                    if (!partner.isActiveAndEnabled || partner.hidden || partner.CurrentState == State.Controlled) { Finish(false); return; }
                    if (Flat(partner.transform.position - goal) > 2f && NavAreas.Snap(partner.transform.position, out var g, 3f))
                    {
                        goal = g;
                        Repath();
                    }
                }
                if (Flat(partner.transform.position - transform.position) < 1.4f) arrived = true;
            }

            if (arrived) { StartActing(); return; }

            // Путь агента ещё считается (A* NavMesh идёт порциями по кадрам; при ×10 четыре игровые секунды —
            // всего ~25 кадров) — житель не застрял, а ждёт маршрут: таймер застревания не копим.
            if (agent.enabled && agent.pathPending)
            {
                stuckRef = transform.position;
                stuckClock = 0f;
                return;
            }
            stuckClock += dt;
            if (stuckClock > 4f)
            {
                if (Flat(transform.position - stuckRef) < 0.35f)
                {
                    LifeStats.StuckEvents++;
                    Vector3 at = transform.position;
                    LifeStats.LastStuck = $"{displayName} ({(agent.enabled ? "агент" : "путь")}) у x {at.x:0.0}, z {at.z:0.0} → {(action != null ? action.name : "")}";
                    if (++repaths > 2) { LifeStats.GaveUp++; Finish(false); return; }
                    Repath();
                }
                stuckRef = transform.position;
                stuckClock = 0f;
            }
        }

        void Repath()
        {
            if (agent.enabled)
            {
                agent.ResetPath();
                if (!agent.SetDestination(goal)) Finish(false);
            }
            else if (!path.Plan(transform.position, goal)) Finish(false);
        }

        void StartActing()
        {
            if (agent.enabled) agent.enabled = false;
            path.Clear();
            if (action == null || action.minutes <= 0f) { Finish(true); return; }
            actionLeft = action.minutes;
            Bubble = action.bubble;
            if (action.indoors)
            {
                SetHidden(true);
                CurrentState = State.Inside;
            }
            else CurrentState = State.Acting;
            if (partner != null) partner.JoinChat(this, action);
        }

        void JoinChat(Villager other, ActionDef chat)
        {
            if (!CanChat) return;
            ReleaseTarget();
            if (agent.enabled) agent.enabled = false;
            path.Clear();
            action = chat;
            partner = other;
            ordered = false;
            actionLeft = chat.minutes;
            Bubble = chat.bubble;
            CurrentState = State.Acting;
        }

        void Act(float dt)
        {
            float minutes = GameHours(dt) * 60f;
            actionLeft -= minutes;
            // Прибавка распределена по длительности: за minutes минут — gains · minutes / длительность.
            float k = minutes / Mathf.Max(1f, action.minutes);
            float socialBonus = target != null && target.Occupants > 1 ? 1.5f : 1f;
            for (int i = 0; i < 6; i++)
            {
                float g = action.gains[i] * k;
                if (i == (int)Need.Social) g *= socialBonus;
                needs[i] = Mathf.Clamp(needs[i] + g, 0f, 100f);
            }

            if (CurrentState == State.Acting)
            {
                Vector3 look = partner != null ? partner.transform.position : target != null ? target.LookPoint : transform.position + transform.forward;
                Vector3 dir = look - transform.position;
                dir.y = 0f;
                if (dir.sqrMagnitude > 0.01f)
                    transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(dir), 1f - Mathf.Exp(-6f * dt));
            }

            bool partnerGone = action.effect == ActionEffect.Chat && partner != null &&
                               (partner.partner != this || partner.CurrentState != State.Acting);
            bool wokeUp = action.sleep && needs[(int)Need.Energy] >= 99f && GameClock.InWindow(5f, 21f);
            bool closed = action.job && !action.InWindow();
            if (actionLeft <= 0f || wokeUp || closed || (partnerGone && actionLeft < action.minutes - 2f)) Finish(true);
        }

        void Finish(bool success)
        {
            if (success && action != null)
            {
                ApplyEffect();
                LifeStats.ActionsDone++;
            }
            if (hidden) SetHidden(false);
            ReleaseTarget();
            if (agent.enabled) agent.enabled = false;
            path.Clear();
            action = null;
            partner = null;
            ordered = false;
            if (CurrentState != State.Controlled) CurrentState = State.Idle;
            Bubble = "";
            nextThink = Time.time + Random.Range(0.3f, 1.2f);
        }

        void ReleaseTarget()
        {
            if (target != null) target.Release(this);
            target = null;
            slot = -1;
        }

        void ApplyEffect()
        {
            Vector3 pos = transform.position;
            switch (action.effect)
            {
                case ActionEffect.FeedChickens:
                    ChickenYards.Instance?.ThrowGrain(homeYard, pos + transform.forward * 1.5f);
                    break;
                case ActionEffect.CollectEggs:
                    if (target != null && target.kind == SmartKind.PoultryHouse) FarmStock.Eggs += 60;
                    else if (ChickenYards.Instance != null) FarmStock.Eggs += ChickenYards.Instance.CollectEggs(homeYard);
                    break;
                case ActionEffect.Milk:
                    FarmStock.MilkLiters += target != null && target.kind == SmartKind.Cow ? 6f : 45f;
                    break;
                case ActionEffect.Excavate:
                    ConstructionPit.Instance?.DigStep();
                    break;
                case ActionEffect.Fish:
                    if (Random.value < 0.25f) EventLog.Add($"{displayName} поймал(а) щуку", pos, transform);
                    break;
                case ActionEffect.Mail:
                    for (int i = 0; i < 4; i++)
                    {
                        int yard = Random.Range(0, 35);
                        Enqueue(ActionCatalog.DeliverMail, null, Population.HomeDoor(yard, pos));
                    }
                    break;
            }
        }

        // ---------- Режимы ----------

        /// <summary>Population решает, кому достаётся активный агент (не больше 40 вблизи камеры).</summary>
        public void SetAgentMode(bool on)
        {
            wantAgent = on;
            bool should = on && CurrentState == State.Walking && !hidden;
            if (should == agent.enabled) return;
            if (should) EnableAgent();
            else
            {
                Vector3[] corners = agent.hasPath ? agent.path.corners : null;
                agent.enabled = false;
                if (CurrentState == State.Walking)
                {
                    if (corners != null && corners.Length > 1) path.Adopt(corners, goal);
                    else if (!path.Plan(transform.position, goal)) Finish(false);
                }
            }
        }

        void EnableAgent()
        {
            // Агент создаётся только вплотную к NavMesh, иначе Unity пишет «Failed to create agent…» (житель
            // вышел из дома или со смарт-объекта в стороне от сетки). Поэтому сначала ставим жителя на ближайшую
            // точку сетки в радиусе 3 м (раньше то же делал Warp, но уже после неудачного создания агента).
            if (!NavAreas.Snap(transform.position, out var p, 3f))
            {
                if (!path.Plan(transform.position, goal)) Finish(false);
                return;
            }
            if ((p - transform.position).sqrMagnitude > 0.01f) transform.position = p;
            agent.enabled = true;
            if (!agent.isOnNavMesh)
            {
                agent.enabled = false;
                if (!path.Plan(transform.position, goal)) Finish(false);
                return;
            }
            agent.speed = walkSpeed;
            agent.SetDestination(goal);
            path.Clear();
        }

        void SetHidden(bool value)
        {
            hidden = value;
            foreach (var r in renderers) if (r != null) r.enabled = !value;
            if (capsule != null) capsule.enabled = !value;
        }

        void SetThreat(bool on)
        {
            if (on && threat == null) threat = Threats.Register(transform, 0f);
            else if (!on && threat != null)
            {
                Threats.Unregister(threat);
                threat = null;
            }
        }

        /// <summary>
        /// V на выбранном жителе: ИИ и агент отключаются, включаются VillagerController и CharacterController
        /// (капсула агента выключается, чтобы не мешать CharacterController). Отпустили — житель снова живёт сам.
        /// </summary>
        void OnControlChanged(bool controlled)
        {
            if (controlled)
            {
                queue.Clear();
                Finish(false);
                if (agent.enabled) agent.enabled = false;
                CurrentState = State.Controlled;
                if (capsule != null) capsule.enabled = false;
                if (characterController != null) characterController.enabled = true;
                if (control != null) control.enabled = true;
                if (animator != null) animator.enabled = true;
                Bubble = "Под управлением";
                lastPosition = transform.position;
                SetThreat(true);
            }
            else
            {
                if (characterController != null) characterController.enabled = false;
                if (control != null) control.enabled = false;
                if (capsule != null) capsule.enabled = true;
                SetThreat(false);
                CurrentState = State.Idle;
                Bubble = "";
                smoothedSpeed = animBlend = 0f;
                nextThink = Time.time + 1f;
                lastPosition = transform.position;
            }
        }

        static float Flat(Vector3 v) => Mathf.Sqrt(v.x * v.x + v.z * v.z);
    }
}
