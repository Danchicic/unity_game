using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Core;

namespace Village.Life
{
    /// <summary>
    /// Грузовой поезд к элеватору (большой объект практики 6–7). Каждый день в 10:00 из-за восточного края карты
    /// приходит тепловоз с 8 хопперами (Instantiate — поезд большой и редкий; уходя за край, он уничтожается).
    /// Цикл: гудок за 400 м до переезда и закрытие переезда → торможение ровно с s = v²/(2a) так, чтобы люк
    /// первого хоппера встал под трубу элеватора → погрузка (зерно со склада фермы) → перестановка на длину вагона
    /// тем же законом → … → отправление на восток с разгоном 0,15 м/с² до 40 км/ч (тепловоз толкает состав).
    /// Физика только в FixedUpdate: TrainDynamics считает номинал и упругие сцепки, затем каждая тележка ставится
    /// на сплайн по своему s, а кузов — между тележками (MovePosition/MoveRotation Kinematic Rigidbody с интерполяцией).
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class TrainService : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.Train");

        public static TrainService Instance { get; private set; }

        [Header("Состав")]
        public RailVehicle locomotivePrefab;
        public RailVehicle hopperPrefab;
        public int hopperCount = 8;
        public AudioSource couplerSoundPrefab;

        [Header("Путь (мировые координаты)")]
        public RailPath path = new();
        public CrossingController crossing;
        public Vector3 crossingPoint;
        public GrainLoader loader;
        [Tooltip("Устье загрузочной трубы («хобота») элеватора.")]
        public Vector3 spoutPoint;
        [Tooltip("s передней сцепки тепловоза при появлении (за восточным краем карты).")]
        public float spawnFrontS;
        [Tooltip("При уходе поезд исчезает, когда s передней сцепки тепловоза меньше этого (весь состав за краем карты).")]
        public float exitFrontS;

        [Header("Расписание и режимы")]
        public float arrivalHour = 10f;
        public float arrivalSpeedKmh = 40f;
        public float departSpeedKmh = 40f;
        public float shuntSpeedKmh = 5f;
        public float brakeDecel = 0.3f;
        public float tractionAccel = 0.15f;
        [Tooltip("Гудок и закрытие переезда за столько метров до него.")]
        public float hornDistance = 400f;
        public float crossingClearance = 15f;
        [Tooltip("Длительность загрузки одного хоппера, игровых минут.")]
        public float loadGameMinutes = 6f;

        enum State { None, Arriving, Settling, Loading, Shifting, Waiting, Departing }

        State state;
        GameObject root;
        RailVehicle[] units;
        TrainDynamics dyn;
        float crossingS, spoutS, totalLength, stateTime, loadedTotal, maxError, waitSeconds;
        int hopper, lastArrivalDay;
        bool arrivalHorn, crossingHeld, departAfterWait, brakeLogged;
        Threats.Source threat;
        AudioClip hornClip, clunkClip;
        Pool<AudioSource> clunkPool;
        readonly List<(AudioSource source, float until)> clunks = new();
        readonly System.Random random = new(3);

        public bool Active => root != null;
        public Transform Locomotive => units != null && units.Length > 0 ? units[0].body.transform : null;
        public float SpeedKmh => dyn != null ? Mathf.Abs(dyn.V) * 3.6f : 0f;
        public string Status => !Active ? "нет поезда" : $"{StateName()}, {SpeedKmh:0} км/ч, хоппер {hopper}/{hopperCount}, погружено {loadedTotal:0} т";

        void Awake()
        {
            Instance = this;
            path.Build();
            crossingS = path.Project(crossingPoint);
            spoutS = path.Project(spoutPoint);
            hornClip = RailSounds.Horn();
            clunkClip = RailSounds.Clunk();
            if (couplerSoundPrefab != null) clunkPool = new Pool<AudioSource>(couplerSoundPrefab, transform, 6);
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (threat != null) Threats.Unregister(threat);
        }

        // ---------- Расписание ----------

        void Update()
        {
            using (Marker.Auto())
            {
                if (!Active && GameClock.Instance != null && GameClock.Day != lastArrivalDay
                    && GameClock.Hour >= arrivalHour && GameClock.Hour < arrivalHour + 6f)
                    ArriveNow();

                for (int i = clunks.Count - 1; i >= 0; i--)
                {
                    if (Time.time < clunks[i].until) continue;
                    clunkPool.Release(clunks[i].source);
                    clunks.RemoveAt(i);
                }
            }
        }

        /// <summary>Вызвать поезд немедленно (для теста, HUD, «облака»). Если поезд уже в пути — ничего не делает.</summary>
        [ContextMenu("Поезд: прибыть сейчас")]
        public void ArriveNow()
        {
            if (Active || locomotivePrefab == null || hopperPrefab == null) return;
            lastArrivalDay = GameClock.Day;

            root = new GameObject("Грузовой поезд (в пути)");
            root.transform.SetParent(transform, false);
            units = new RailVehicle[hopperCount + 1];
            units[0] = Instantiate(locomotivePrefab, root.transform);
            units[0].name = "Тепловоз";
            for (int i = 1; i <= hopperCount; i++)
            {
                units[i] = Instantiate(hopperPrefab, root.transform);
                units[i].name = $"Хоппер {i}";
            }

            // Номинальные места центров вдоль состава: от передней сцепки тепловоза назад.
            var offsets = new float[units.Length];
            var masses = new float[units.Length];
            float cursor = 0f;
            for (int i = 0; i < units.Length; i++)
            {
                offsets[i] = cursor + units[i].length * 0.5f;
                cursor += units[i].length;
                masses[i] = units[i].Mass;
            }
            totalLength = cursor;
            dyn = new TrainDynamics(offsets, masses) { brakeDecel = brakeDecel, tractionAccel = tractionAccel };
            dyn.S = spawnFrontS;
            dyn.V = arrivalSpeedKmh / 3.6f;
            hopper = 1;
            dyn.GoTo(hopper, spoutS, arrivalSpeedKmh / 3.6f);

            loadedTotal = 0f;
            maxError = 0f;
            arrivalHorn = brakeLogged = false;
            SetState(State.Arriving);
            PlaceUnits(true);
            if (units[0].horn != null) units[0].horn.clip = hornClip;
            threat = Threats.Register(units[0].body.transform, 0f);
            EventLog.Add($"Поезд прибывает: тепловоз и {hopperCount} хопперов под зерно", crossingPoint, units[0].body.transform);
        }

        // ---------- Физика ----------

        void FixedUpdate()
        {
            if (!Active) return;
            using (Marker.Auto())
            {
                float dt = Time.fixedDeltaTime;
                for (int i = 0; i < units.Length; i++) dyn.mass[i] = units[i].Mass;
                dyn.Step(dt);
                PlaceUnits(false);
                PlayImpacts();
                UpdateSmokeAndThreat();
                UpdateCrossing();
                stateTime += dt;
                Think(dt);
            }
        }

        /// <summary>Тележки — на путь по своим s, кузов — между ними.</summary>
        void PlaceUnits(bool teleport)
        {
            for (int i = 0; i < units.Length; i++)
            {
                var unit = units[i];
                float center = dyn.CenterS(i), half = unit.bogieBase * 0.5f;
                float sf = center + half, sr = center - half;
                path.Evaluate(sf, out var pf, out var tf);
                path.Evaluate(sr, out var pr, out var tr);
                var bodyPos = (pf + pr) * 0.5f;
                var bodyRot = Quaternion.LookRotation(pf - pr, Vector3.up);
                var fRot = Quaternion.LookRotation(tf, Vector3.up);
                var rRot = Quaternion.LookRotation(tr, Vector3.up);
                if (teleport)
                {
                    unit.Teleport(bodyPos, bodyRot, pf, fRot, pr, rRot);
                    unit.prevFrontS = unit.curFrontS = sf;
                    unit.prevRearS = unit.curRearS = sr;
                }
                else
                {
                    unit.Move(bodyPos, bodyRot, pf, fRot, pr, rRot);
                    unit.prevFrontS = unit.curFrontS;
                    unit.prevRearS = unit.curRearS;
                    unit.curFrontS = sf;
                    unit.curRearS = sr;
                }
            }
        }

        void LateUpdate()
        {
            if (!Active) return;
            using (Marker.Auto())
            {
                // Та же доля между двумя физическими шагами, что использует интерполяция Rigidbody.
                float alpha = Mathf.Clamp01((Time.time - Time.fixedTime) / Time.fixedDeltaTime);
                foreach (var unit in units) unit.Animate(alpha, Time.deltaTime);
            }
        }

        void PlayImpacts()
        {
            if (clunkPool == null) return;
            foreach (var impact in dyn.Impacts)
            {
                if (clunks.Count >= 8) break;
                int j = impact.coupler;
                // Сцепка j — между единицами j−1 и j: передний край единицы j.
                var pos = path.Position(dyn.CenterS(j) + units[j].length * 0.5f) + Vector3.up * 1.1f;
                var source = clunkPool.Get(pos, Quaternion.identity);
                source.clip = clunkClip;
                source.volume = Mathf.Lerp(0.25f, 1f, Mathf.Clamp01(impact.speed / 0.2f));
                source.pitch = 0.85f + 0.3f * (float)random.NextDouble();
                source.Play();
                clunks.Add((source, Time.time + clunkClip.length / source.pitch + 0.05f));
            }
        }

        void UpdateSmokeAndThreat()
        {
            float speed = Mathf.Abs(dyn.V);
            if (threat != null) threat.radius = 4.5f * speed;          // чем быстрее, тем дальше разбегаются животные

            var smoke = units[0].smoke;
            if (smoke == null) return;
            float total = 0f;
            for (int i = 0; i < units.Length; i++) total += dyn.mass[i];
            // Тяга F = m·a при разгоне плюс сопротивление движению (~1,5 Н на кН веса); дым ∝ F / F_max.
            bool traction = dyn.A != 0f && (dyn.V == 0f || Mathf.Sign(dyn.A) == Mathf.Sign(dyn.V));
            float force = (traction ? total * Mathf.Abs(dyn.A) : 0f) + (speed > 0.05f ? 0.0015f * total * 9.81f : 0f);
            float fMax = total * tractionAccel;
            var emission = smoke.emission;
            emission.rateOverTime = 3f + 70f * Mathf.Clamp01(force / fMax);
            var velocity = smoke.velocityOverLifetime;
            Vector3 w = Wind.Velocity * 0.6f;
            velocity.x = new ParticleSystem.MinMaxCurve(w.x);
            velocity.y = new ParticleSystem.MinMaxCurve(0.3f);
            velocity.z = new ParticleSystem.MinMaxCurve(w.z);
        }

        void UpdateCrossing()
        {
            if (crossing == null) return;
            float west = (float)dyn.S, east = west - totalLength;            // s растёт к западу
            if (state == State.Arriving && !arrivalHorn && west < crossingS && crossingS - west <= hornDistance)
            {
                arrivalHorn = true;
                Horn();
                crossing.Close();
                crossingHeld = true;
            }
            if (!crossingHeld) return;
            bool clear = state == State.Departing ? west < crossingS - crossingClearance : east > crossingS + crossingClearance;
            if (clear)
            {
                crossing.Open();
                crossingHeld = false;
            }
        }

        // ---------- Логика рейса ----------

        void Think(float dt)
        {
            switch (state)
            {
                case State.Arriving:
                    if (!brakeLogged && dyn.Braking)
                    {
                        brakeLogged = true;
                        EventLog.Add($"Поезд тормозит: s = v²/2a = {dyn.BrakeStartDistance:0} м при {dyn.BrakeStartSpeed * 3.6f:0} км/ч",
                            spoutPoint, units[0].body.transform);
                    }
                    if (dyn.JustStopped) SetState(State.Settling);
                    break;
                case State.Shifting:
                    if (dyn.JustStopped) SetState(State.Settling);
                    break;
                case State.Settling:
                    // Ждём, пока успокоятся колебания вагонов в люфтах сцепок, и меряем фактическую ошибку.
                    if ((stateTime > 1.5f && dyn.MaxRelativeSpeed() < 0.003f) || stateTime > 10f) OnStoppedUnderSpout();
                    break;
                case State.Loading:
                    Load(dt);
                    break;
                case State.Waiting:
                    if (stateTime < waitSeconds) break;
                    if (departAfterWait) StartDeparture();
                    else
                    {
                        hopper++;
                        dyn.GoTo(hopper, spoutS, shuntSpeedKmh / 3.6f);
                        SetState(State.Shifting);
                    }
                    break;
                case State.Departing:
                    if (dyn.S < exitFrontS) Leave();
                    break;
            }
        }

        void OnStoppedUnderSpout()
        {
            var unit = units[hopper];
            var hatch = unit.body.position + unit.body.rotation * unit.hatchLocal;
            path.Evaluate(spoutS, out _, out var tangent);
            Vector3 delta = hatch - spoutPoint;
            delta.y = 0f;
            float error = Vector3.Dot(delta, tangent);                 // > 0 — люк проехал трубу (к западу)
            maxError = Mathf.Max(maxError, Mathf.Abs(error));
            LifeStats.TrainStopError = maxError;
            string cm = $"{Mathf.Abs(error) * 100f:0.#} см";
            EventLog.Add(hopper == 1 ? $"Поезд встал под погрузку, ошибка {cm}" : $"Хоппер {hopper} под трубой, ошибка {cm}",
                spoutPoint, unit.body.transform);

            if (FarmStock.GrainTons < 0.5f)
            {
                EventLog.Add(loadedTotal > 0f ? "Зерно на складе кончилось — поезд отправляется" : "Зерна нет — поезд уходит порожним",
                    spoutPoint, units[0].body.transform);
                Wait(hopper == 1 ? 20f : 3f, true);
                return;
            }
            EventLog.Add($"Погрузка хоппера {hopper}", spoutPoint, unit.body.transform);
            unit.lidOpen = true;
            SetState(State.Loading);
        }

        void Load(float dt)
        {
            var unit = units[hopper];
            if (stateTime < 1.4f) return;                               // ждём, пока откроется крышка люка
            float minutesPerSecond = GameClock.Instance != null ? GameClock.Instance.HoursPerSecond * 60f : 1f;
            float rate = unit.capacityTons / Mathf.Max(0.1f, loadGameMinutes);        // т за игровую минуту
            float tons = Mathf.Min(rate * dt * minutesPerSecond, FarmStock.GrainTons, unit.capacityTons - unit.loadTons);
            tons = Mathf.Max(0f, tons);
            FarmStock.GrainTons -= tons;                                // сколько ушло в хоппер — столько списано со склада
            unit.loadTons += tons;
            loadedTotal += tons;

            float fill = unit.capacityTons > 0f ? unit.loadTons / unit.capacityTons : 1f;
            if (loader != null)
            {
                Vector3 hatch = unit.body.position + unit.body.rotation * unit.hatchLocal;
                loader.Pour(hatch.y - 0.05f + 0.22f * fill);                // верх растущей горки
            }

            if (fill >= 0.999f || FarmStock.GrainTons < 0.001f)
            {
                if (loader != null) loader.Stop();
                unit.lidOpen = false;
                bool more = hopper < hopperCount && FarmStock.GrainTons >= 0.5f;
                Wait(2.5f, !more);                                      // крышка закрывается, зерно в воздухе долетает
            }
        }

        void Wait(float seconds, bool thenDepart)
        {
            waitSeconds = seconds;
            departAfterWait = thenDepart;
            SetState(State.Waiting);
        }

        void StartDeparture()
        {
            Horn();
            if (crossing != null)
            {
                crossing.Close();
                crossingHeld = true;
            }
            dyn.Run(-1, departSpeedKmh / 3.6f);
            SetState(State.Departing);
            EventLog.Add($"Поезд отправляется: {loadedTotal:0} т зерна", spoutPoint, units[0].body.transform);
        }

        void Leave()
        {
            EventLog.Add($"Поезд ушёл, увёз {loadedTotal:0} т зерна", crossingPoint);
            if (crossingHeld && crossing != null) crossing.Open();
            crossingHeld = false;
            if (threat != null) Threats.Unregister(threat);
            threat = null;
            if (loader != null) loader.Stop();
            Destroy(root);
            root = null;
            units = null;
            dyn = null;
            state = State.None;
        }

        void Horn()
        {
            var horn = units[0].horn;
            if (horn == null) return;
            horn.clip = hornClip;
            horn.Play();
        }

        void SetState(State s)
        {
            state = s;
            stateTime = 0f;
        }

        string StateName() => state switch
        {
            State.Arriving => "прибывает",
            State.Settling => "встал",
            State.Loading => "погрузка",
            State.Waiting => "ждёт",
            State.Shifting => "перестановка",
            State.Departing => "уходит",
            _ => "—",
        };
    }
}
