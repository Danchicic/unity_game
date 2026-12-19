using System;
using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using Village.CameraRig;
using Village.Core;
using Village.Life;
using Village.Twin;

namespace Village.Construction
{
    /// <summary>
    /// Стройка нового коровника (практика 12–16): дирижёр четырёх машин и сыпучих грузов.
    /// В рабочие часы (8–17) машины работают сами: экскаватор грузит самосвал грунтом (сначала ручной отвал
    /// землекопов, потом котлован), самосвал задним ходом едет к отвалу и высыпает, бульдозер планирует отвал проходами,
    /// кран переносит поддоны кирпича со склада на фундамент. Зона отвала — общий ресурс: самосвал не сдаёт назад,
    /// пока там бульдозер, и наоборот.
    /// Демонстрация приёмки (в любое время): <see cref="DemoExcavatorLoad"/>, <see cref="DemoBulldozerPush"/>,
    /// <see cref="DemoCraneLift"/>, <see cref="RunAllDemo"/> — те же кнопки в панели стройки.
    /// Прогресс P = 0,45·котлован + 0,35·поддоны + 0,2·вывезенный грунт/план.
    /// </summary>
    [AutoStaticsCleanup]
    [DefaultExecutionOrder(1000)]                           // LateUpdate камеры вождения — после SimsCamera
    public sealed partial class ConstructionSite : MonoBehaviour, ISaveable
    {
        static readonly ProfilerMarker Marker = new("Construction.Site");
        public static ConstructionSite Instance { get; private set; }

        [Header("Машины")]
        public Excavator excavator;
        public DumpTruck truck;
        public Bulldozer dozer;
        public TruckCrane crane;

        [Header("Грунт")]
        public ConstructionPit pit;
        [Tooltip("Ручной отвал землекопов у котлована (экскаватор грузит отсюда в первую очередь).")]
        public SoilHeap spoil;
        [Tooltip("Отвал, куда самосвал высыпает и который планирует бульдозер.")]
        public SoilHeap dump;
        public BulkGranules granules;
        [Tooltip("План вывоза грунта для прогресса, м³.")]
        public float haulPlanM3 = 30f;

        [Header("Бульдозер: полосы (мировые)")]
        [Tooltip("Начало центральной полосы (позиция корня бульдозера).")]
        public Vector3 laneOrigin;
        public Vector3 laneDirection = Vector3.forward;
        public float laneLength = 14f;
        public float laneSpacing = 3f;
        public int laneCount = 7;

        [Header("Поддоны и фундамент")]
        public BrickPallet[] pallets;
        [Tooltip("Места на фундаменте (мировые точки низа поддона).")]
        public Vector3[] slots;
        public Vector3 foundationCenter;
        public Vector2 foundationSize = new(12f, 10f);

        [Header("Время работы")]
        public float workFrom = 8f, workTo = 17f;
        [Tooltip("Панель стройки видна, если камера ближе, м.")]
        public float panelDistance = 170f;

        [NonSerialized] bool demoLoad, demoPush, demoLift, dumpLock, parkedForNight, soilExhausted;
        [NonSerialized] int settleTicks;
        [NonSerialized] float tick;
        [NonSerialized] Vector3[] storage;            // исходные места поддонов (склад)
        [NonSerialized] GUIStyle panel, button, small, heading;
        [NonSerialized] float orbitYaw, orbitPitch = 16f;
        [NonSerialized] Transform followed;

        public string SaveKey => "construction";

        public float PitProgress => pit != null ? pit.Progress : 0f;
        public int PalletsTotal => pallets?.Length ?? 0;
        public int PalletsDelivered { get; private set; }
        public float HauledM3 => truck != null ? truck.HauledM3 : 0f;
        public float SpoilM3 => spoil != null ? spoil.Volume : 0f;
        public float DumpHeapM3 => dump != null ? dump.Volume : 0f;
        public int GranulesActive => granules != null ? granules.ActiveCount : 0;
        public bool WorkingHours => GameClock.InWindow(workFrom, workTo);
        /// <summary>Готовность стройки 0..1.</summary>
        public float Progress =>
            0.45f * PitProgress + 0.35f * (PalletsTotal > 0 ? (float)PalletsDelivered / PalletsTotal : 0f)
            + 0.2f * Mathf.Clamp01(HauledM3 / Mathf.Max(1f, haulPlanM3));

        void Awake()
        {
            Instance = this;
            if (pit == null) pit = ConstructionPit.Instance;
            if (pallets != null)
            {
                storage = new Vector3[pallets.Length];
                for (int i = 0; i < pallets.Length; i++) storage[i] = pallets[i].transform.position;
            }
        }

        void Start() => IgnoreArmContacts();

        /// <summary>
        /// Ковш и стрела экскаватора — кинематические: задев кузов, они толкали бы самосвал с «бесконечной» силой.
        /// Настоящий машинист кузов не трогает, поэтому столкновения «рабочее оборудование ↔ самосвал» выключены.
        /// Колёса тоже: ковш в покое лежит у места погрузки, и луч WheelCollider подъезжающего самосвала вставал
        /// на его верх (+1,3 м) — самосвал опрокидывался на бок.
        /// </summary>
        public void IgnoreArmContacts()
        {
            if (excavator == null || truck == null) return;
            var arm = excavator.GetComponentsInChildren<Collider>(true);
            var car = truck.GetComponentsInChildren<Collider>(true);
            foreach (var a in arm)
            foreach (var c in car)
                if (a != null && c != null) Physics.IgnoreCollision(a, c, true);
            // Кузов и рама ↔ кучи грунта: высыпанный грунт растёт под задним свесом, и рама «садилась» на кучу —
            // задний мост в воздухе, средний буксует (самосвал вставал у отвала). Колёса (WheelCollider — луч)
            // по куче по-прежнему едут, рама рыхлый грунт проходит.
            foreach (var heap in new[] { spoil, dump })
            {
                var hc = heap != null ? heap.GetComponent<Collider>() : null;
                if (hc == null) continue;
                foreach (var c in car)
                    if (c != null && c is not WheelCollider) Physics.IgnoreCollision(hc, c, true);
            }
        }

        void OnEnable()
        {
            SaveRegistry.Register(this);
            TwinBridge.Subscribe(OnTwinRoute);
            if (truck != null && !TwinBridge.Vehicles.Contains(truck.machineId)) TwinBridge.Vehicles.Add(truck.machineId);
            foreach (var m in Machines()) TwinTelemetry.RegisterVehicle(m.machineId, m.transform);
            TwinTelemetry.Register("construction", Telemetry);
            ConstructionMachine.DrivenChanged += OnDrivenChanged;
            if (excavator != null) excavator.LoadFinished += OnLoadFinished;
            if (truck != null) truck.Dumped += OnDumped;
            if (crane != null) crane.PalletPlaced += OnPalletPlaced;
            if (dozer != null) dozer.PassFinished += OnPassFinished;
        }

        void OnDisable()
        {
            SaveRegistry.Unregister(this);
            TwinBridge.Unsubscribe(OnTwinRoute);
            if (truck != null) TwinBridge.Vehicles.Remove(truck.machineId);
            foreach (var m in Machines()) TwinTelemetry.UnregisterVehicle(m.machineId);
            TwinTelemetry.Unregister("construction");
            ConstructionMachine.DrivenChanged -= OnDrivenChanged;
            if (excavator != null) excavator.LoadFinished -= OnLoadFinished;
            if (truck != null) truck.Dumped -= OnDumped;
            if (crane != null) crane.PalletPlaced -= OnPalletPlaced;
            if (dozer != null) dozer.PassFinished -= OnPassFinished;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        IEnumerable<ConstructionMachine> Machines()
        {
            if (excavator != null) yield return excavator;
            if (truck != null) yield return truck;
            if (dozer != null) yield return dozer;
            if (crane != null) yield return crane;
        }

        // ---------- Демонстрация приёмки ----------

        /// <summary>Экскаватор насыпает грунт в самосвал до полного кузова, затем самосвал везёт его к отвалу и высыпает.</summary>
        public void DemoExcavatorLoad()
        {
            if (truck == null || excavator == null) return;
            if (truck.IsDriven || excavator.IsDriven) { PhotoMode.Toast("Сначала выйдите из машины (F)"); return; }
            demoLoad = true;
            if (truck.CurrentMode == DumpTruck.Mode.Idle) truck.GoLoad();
            EventLog.Add("Стройка: экскаватор грузит самосвал (демо)", excavator.transform.position, excavator.transform);
        }

        /// <summary>Бульдозер делает проход по самой «грунтовой» полосе отвала — двигает кучу.</summary>
        public void DemoBulldozerPush()
        {
            if (dozer == null) return;
            if (dozer.IsDriven) { PhotoMode.Toast("Сначала выйдите из машины (F)"); return; }
            demoPush = true;
            EventLog.Add("Стройка: бульдозер двигает кучу (демо)", dozer.transform.position, dozer.transform);
        }

        /// <summary>Кран переносит поддон кирпича на фундамент (если все уже там — обратно на склад).</summary>
        public void DemoCraneLift()
        {
            if (crane == null) return;
            if (crane.IsDriven) { PhotoMode.Toast("Сначала выйдите из машины (F)"); return; }
            demoLift = true;
            EventLog.Add("Стройка: кран переносит поддон (демо)", crane.transform.position, crane.transform);
        }

        public void RunAllDemo()
        {
            DemoExcavatorLoad();
            DemoBulldozerPush();
            DemoCraneLift();
        }

        // ---------- Дирижёр ----------

        void Update()
        {
            using (Marker.Auto())
            {
                EnterSelected();
                tick -= Time.deltaTime;
                if (tick > 0f) return;
                tick = 0.25f;
                CountPallets();
                bool work = WorkingHours;
                TruckAndExcavator(work);
                Dozer(work);
                Crane(work);
                if (!work && !demoLoad && !demoPush && !demoLift && !parkedForNight) ParkForNight();
                if (work) parkedForNight = false;
            }
        }

        /// <summary>F при выбранной (ЛКМ) машине стройки — сесть в неё.</summary>
        static void EnterSelected()
        {
            var kb = Keyboard.current;
            if (kb == null || !kb.fKey.wasPressedThisFrame || ConstructionMachine.Driven != null) return;
            if (ConstructionMachine.ExitedThisFrame || Village.Menu.PauseMenu.IsOpen) return;
            if (Village.Characters.VillagerController.Controlled != null) return;
            var selected = Village.Transforms.SelectableObject.Current;
            var machine = selected != null ? selected.GetComponentInParent<ConstructionMachine>() : null;
            if (machine != null) machine.EnterDriving();
        }

        void TruckAndExcavator(bool work)
        {
            if (truck == null || excavator == null || truck.IsDriven) return;
            bool active = work || demoLoad;
            switch (truck.CurrentMode)
            {
                case DumpTruck.Mode.Idle:
                    if (truck.LoadM3 > truck.Capacity * 0.5f) TryDump();
                    // Не ночевать у отвала: там полосы бульдозера — пустой самосвал ждёт смены у места погрузки.
                    else if (active || FlatDistance(truck.transform.position, truck.dumpPosition) < 15f) truck.GoLoad();
                    break;
                case DumpTruck.Mode.WaitLoad:
                    if (excavator.Loading || excavator.IsDriven || !excavator.ArmClear) { settleTicks = 0; break; }
                    if (truck.LoadM3 >= truck.Capacity - excavator.bucketCapacity * 0.6f || soilExhausted)
                    {
                        // Последний ковш ещё падает гранулами: ждём ~2,5 с, пока они лягут и впитаются в кузов.
                        if (++settleTicks < 10) break;
                        settleTicks = 0;
                        soilExhausted = false;
                        TryDump();
                    }
                    else if (active) excavator.RequestLoad(truck, demoLoad);
                    break;
            }
        }

        void TryDump()
        {
            if (dozer != null && dozer.InDumpZone && !dozer.IsDriven)
            {
                truck.SetWaiting("ждёт: на отвале бульдозер");
                return;
            }
            dumpLock = true;
            truck.GoDump();
        }

        void OnLoadFinished(Excavator e)
        {
            // Грунт кончился, а в кузове что-то есть — везём что есть.
            // (самосвал тронется в TruckAndExcavator, когда ковш уйдёт от кузова).
            if (truck != null && truck.CurrentMode == DumpTruck.Mode.WaitLoad && truck.LoadM3 > 0.3f) soilExhausted = true;
            else if (truck != null && truck.LoadM3 <= 0.3f) demoLoad = false;
        }

        void OnDumped(DumpTruck t)
        {
            dumpLock = false;
            demoLoad = false;
            EventLog.Add($"Самосвал высыпал грунт в отвал, всего вывезено {t.HauledM3:0.0} м³", t.transform.position, t.transform);
        }

        void Dozer(bool work)
        {
            if (dozer == null || dozer.IsDriven) return;
            bool truckInZone = dumpLock || truck != null && (truck.CurrentMode is DumpTruck.Mode.ToDump or DumpTruck.Mode.Tipping or DumpTruck.Mode.Lowering
                // Самосвал ближе 15 м к месту разгрузки (уезжает под погрузку или ночевал там в Idle): бульдозер
                // не выходит на полосы — иначе оба встают нос к носу (стоп по SweepTest у обоих).
                || FlatDistance(truck.transform.position, truck.dumpPosition) < 15f);
            if (dozer.IsWorking)
            {
                // Уже едет к началу прохода, а самосвал в зоне — уступает и уходит на стоянку (утренний клинч:
                // самосвал ночевал у отвала, бульдозер вышел на полосу у него за кормой).
                if (truckInZone && dozer.Approaching) dozer.GoPark();
                return;
            }
            if (truckInZone || !(work || demoPush))
            {
                // Освобождаем подъезд к отвалу: бульдозер не ждёт в зоне разгрузки, а уходит на стоянку.
                if (!dozer.AtPark) dozer.GoPark();
                return;
            }
            if (BestLane(demoPush ? 0.05f : 1f, out var start, out var end)) dozer.PushLane(start, end);
            else if (demoPush)
            {
                // Полосы пусты — толкаем через центр масс отвала.
                var c = dump != null ? dump.CenterOfMass() : laneOrigin;
                var dir = laneDirection.normalized;
                start = c - dir * (laneLength * 0.5f);
                dozer.PushLane(start, start + dir * laneLength);
            }
            else if (!dozer.AtPark) dozer.GoPark();
        }

        static float FlatDistance(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        void OnPassFinished(Bulldozer d)
        {
            demoPush = false;
            EventLog.Add($"Бульдозер протолкал призму {d.PushedThisPass:0.0} м³ (проход {d.Passes})", d.transform.position, d.transform);
        }

        /// <summary>Полоса, у которой в первой половине больше всего грунта (там, куда высыпает самосвал).</summary>
        bool BestLane(float minVolume, out Vector3 start, out Vector3 end)
        {
            start = end = default;
            if (dump == null) return false;
            var dir = laneDirection.normalized;
            var side = new Vector3(dir.z, 0f, -dir.x);
            float best = minVolume;
            bool found = false;
            for (int k = 0; k < laneCount; k++)
            {
                float offset = ((k + 1) / 2) * laneSpacing * (k % 2 == 0 ? 1f : -1f);
                Vector3 s = laneOrigin + side * offset;
                float v = 0f;
                for (float t = 3f; t <= laneLength * 0.55f; t += 1.5f) v += dump.VolumeInCircle(s + dir * t, 1.5f) * 0.5f;
                if (v > best) { best = v; start = s; end = s + dir * laneLength; found = true; }
            }
            return found;
        }

        void Crane(bool work)
        {
            if (crane == null || crane.IsDriven || crane.IsWorking || pallets == null) return;
            if (!(work || demoLift)) return;
            int free = FreeSlot();
            BrickPallet next = null;
            foreach (var p in pallets)
                if (p != null && !p.OnFoundation && !p.Hooked) { next = p; break; }
            if (next != null && free >= 0)
            {
                crane.Lift(next, slots[free]);
                return;
            }
            if (!demoLift) return;
            // Демо после окончания работ: вернуть поддон на склад.
            foreach (var p in pallets)
            {
                if (p == null || !p.OnFoundation) continue;
                int s = FreeStorage();
                if (s >= 0) crane.Lift(p, storage[s]);
                break;
            }
            demoLift = false;
        }

        void OnPalletPlaced(TruckCrane c, BrickPallet p)
        {
            demoLift = false;
            CountPallets();
            EventLog.Add($"Кран поставил поддон кирпича: на фундаменте {PalletsDelivered} из {PalletsTotal}", p.transform.position, p.transform);
        }

        int FreeSlot()
        {
            if (slots == null) return -1;
            for (int i = 0; i < slots.Length; i++)
                if (!Occupied(slots[i])) return i;
            return -1;
        }

        int FreeStorage()
        {
            if (storage == null) return -1;
            for (int i = 0; i < storage.Length; i++)
                if (!Occupied(storage[i])) return i;
            return -1;
        }

        bool Occupied(Vector3 spot)
        {
            foreach (var p in pallets)
            {
                if (p == null) continue;
                Vector3 d = p.transform.position - spot;
                d.y = 0f;
                if (d.magnitude < 0.9f) return true;
            }
            return false;
        }

        void CountPallets()
        {
            if (pallets == null) return;
            int n = 0;
            foreach (var p in pallets)
            {
                if (p == null) continue;
                Vector3 d = p.transform.position - foundationCenter;
                p.OnFoundation = !p.Hooked && Mathf.Abs(d.x) <= foundationSize.x * 0.5f && Mathf.Abs(d.z) <= foundationSize.y * 0.5f
                                 && d.y > -0.4f;
                if (p.OnFoundation) n++;
            }
            PalletsDelivered = n;
        }

        void ParkForNight()
        {
            parkedForNight = true;
            if (excavator != null && !excavator.IsDriven) excavator.StopWork();
            if (dozer != null && !dozer.IsDriven && !dozer.IsWorking) dozer.GoPark();
            if (crane != null && !crane.IsDriven && !crane.IsWorking && crane.Outriggers01 > 0.5f) crane.Stow();
        }

        // ---------- Двойник ----------

        bool OnTwinRoute(string vehicleId, Vector3[] points, string task)
        {
            if (truck != null && vehicleId == truck.machineId)
            {
                if (task == "dump" && (points == null || points.Length == 0)) { truck.StartTipping(); return true; }
                if (task == "load") { DemoExcavatorLoad(); return true; }
                return truck.DriveRoute(points, task == "dump");
            }
            if (task != "demo") return false;
            if (excavator != null && vehicleId == excavator.machineId) { DemoExcavatorLoad(); return true; }
            if (dozer != null && vehicleId == dozer.machineId) { DemoBulldozerPush(); return true; }
            if (crane != null && vehicleId == crane.machineId) { DemoCraneLift(); return true; }
            return false;
        }

        /// <summary>snapshot.extra["construction"] для панели двойника (раз в секунду).</summary>
        object Telemetry()
        {
            var machines = new List<object>();
            foreach (var m in ConstructionMachine.All)
                machines.Add(new Dictionary<string, object>
                {
                    ["id"] = m.machineId, ["kind"] = m.Kind, ["name"] = m.displayName, ["state"] = m.State,
                    ["position"] = m.Position, ["heading"] = m.HeadingDeg, ["speed"] = m.SpeedMps,
                    ["load_m3"] = m.LoadM3, ["load"] = m.LoadFraction, ["driven"] = m.IsDriven, ["working"] = m.IsWorking,
                });
            return new Dictionary<string, object>
            {
                ["progress"] = Progress, ["pit"] = PitProgress, ["pallets"] = PalletsDelivered, ["pallets_total"] = PalletsTotal,
                ["hauled_m3"] = HauledM3, ["spoil_m3"] = SpoilM3, ["dump_m3"] = DumpHeapM3, ["granules"] = GranulesActive,
                ["machines"] = machines,
            };
        }

        /// <summary>Та же телеметрия строкой JSON (для отладки и других потребителей).</summary>
        public string TelemetryJson()
        {
            var w = new TwinJsonWriter();
            w.Any(Telemetry());
            return w.ToString();
        }

        // ---------- Сохранение ----------

        [Serializable]
        sealed class PalletSave
        {
            public Vector3 position;
            public Quaternion rotation;
        }

        [Serializable]
        sealed class SaveData
        {
            public float pitDepth, pitRemoved, pitHand;
            public int[] spoil, dump;
            public MachineSave[] machines;
            public PalletSave[] pallets;
        }

        public string Capture()
        {
            granules?.AbsorbAll();
            var data = new SaveData
            {
                pitDepth = pit != null ? pit.Depth : 0f,
                pitRemoved = pit != null ? pit.RemovedCubicMeters : 0f,
                pitHand = pit != null ? pit.HandDugCubicMeters : 0f,
                spoil = spoil != null ? spoil.CaptureHeights() : null,
                dump = dump != null ? dump.CaptureHeights() : null,
            };
            var list = new List<MachineSave>();
            foreach (var m in Machines()) list.Add(m.Capture());
            data.machines = list.ToArray();
            var ps = new List<PalletSave>();
            if (pallets != null)
                foreach (var p in pallets)
                    ps.Add(p != null ? new PalletSave { position = p.transform.position, rotation = p.transform.rotation } : new PalletSave());
            data.pallets = ps.ToArray();
            return JsonUtility.ToJson(data);
        }

        public void Restore(string json)
        {
            var data = string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<SaveData>(json);
            if (data == null) return;
            granules?.AbsorbAll();
            foreach (var m in Machines()) m.ExitDriving();
            pit?.RestoreState(data.pitDepth, data.pitRemoved, data.pitHand);
            spoil?.RestoreHeights(data.spoil);
            dump?.RestoreHeights(data.dump);
            if (data.machines != null)
                foreach (var s in data.machines)
                foreach (var m in Machines())
                    if (m.machineId == s.id) m.Restore(s);
            if (data.pallets != null && pallets != null)
                for (int i = 0; i < pallets.Length && i < data.pallets.Length; i++)
                {
                    var p = pallets[i];
                    if (p == null) continue;
                    p.transform.SetPositionAndRotation(data.pallets[i].position, data.pallets[i].rotation);
                    p.Body.position = data.pallets[i].position;
                    p.Body.rotation = data.pallets[i].rotation;
                    if (!p.Body.isKinematic) { p.Body.linearVelocity = Vector3.zero; p.Body.angularVelocity = Vector3.zero; }
                }
            demoLoad = demoPush = demoLift = dumpLock = false;
            CountPallets();
        }

        // ---------- Вождение: камера ----------

        void OnDrivenChanged(ConstructionMachine m)
        {
            var cam = SimsCamera.Main;
            if (cam == null) return;
            if (m != null)
            {
                followed = m.cameraTarget != null ? m.cameraTarget : m.transform;
                cam.BeginFollow(followed);
                orbitYaw = 0f;
                orbitPitch = 16f;
            }
            else if (followed != null)
            {
                cam.EndFollow();
                followed = null;
            }
        }

        void LateUpdate()
        {
            var m = ConstructionMachine.Driven;
            var cam = SimsCamera.Main;
            if (m == null || cam == null || followed == null) return;
            // Камера погони поверх SimsCamera: курс следует за машиной, ПКМ — облёт.
            var mouse = Mouse.current;
            if (mouse != null && mouse.rightButton.isPressed)
            {
                Vector2 d = mouse.delta.ReadValue();
                orbitYaw += d.x * 0.2f;
                orbitPitch = Mathf.Clamp(orbitPitch - d.y * 0.15f, -5f, 60f);
            }
            var t = cam.transform;
            if (ConstructionMachine.CabView)
            {
                t.SetPositionAndRotation(followed.position, Quaternion.Euler(8f + orbitPitch * 0.3f, followed.eulerAngles.y + orbitYaw, 0f));
                return;
            }
            Vector3 pivot = followed.position + Vector3.up * (m.cameraHeight * 0.4f);
            var rot = Quaternion.Euler(orbitPitch, m.transform.eulerAngles.y + orbitYaw, 0f);
            Vector3 pos = pivot - rot * Vector3.forward * m.cameraDistance;
            var terrain = Terrain.activeTerrain;
            if (terrain != null) pos.y = Mathf.Max(pos.y, terrain.SampleHeight(pos) + terrain.GetPosition().y + 1f);
            t.SetPositionAndRotation(pos, Quaternion.LookRotation(pivot - pos));
        }

        // ---------- Панель ----------

        void OnGUI()
        {
            if (PhotoMode.UiHidden) return;
            var cam = Camera.main;
            var driven = ConstructionMachine.Driven;
            bool near = cam != null && (cam.transform.position - transform.position).sqrMagnitude < panelDistance * panelDistance;
            if (!near && driven == null) return;
            if (panel == null)
            {
                panel = UiStyle.Panel(12);
                small = UiStyle.Panel(11);
                small.normal.background = null;
                // Заголовок лежит на фоне панели: свой фон не нужен (лишний draw call и SetPass каждый кадр).
                heading = UiStyle.Panel(12);
                heading.normal.background = null;
                heading.padding = new RectOffset(10, 10, 2, 2);   // строка 20 px: с отступами 6 + 6 текст обрезался сверху
                button = new GUIStyle(GUI.skin.button) { fontSize = 12 };
            }

            if (driven != null)
            {
                string head = $"{driven.displayName} — {driven.State}, {driven.SpeedMps * 3.6f:0} км/ч" +
                              (driven.LoadM3 > 0.01f ? $", груз {driven.LoadM3:0.0} м³" : "");
                string text = head + "\n" + driven.DriverHelp;
                // Над панелью часов (LifeHud внизу по центру), а не поверх неё.
                var help = new Rect(Screen.width * 0.5f - 330f, 0f, 660f, 0f);
                help.height = panel.CalcHeight(new GUIContent(text), help.width);
                help.y = Screen.height - Village.Life.LifeHud.ClockTop - 8f - help.height;
                GUI.Box(help, text, panel);
                if (Event.current.type == EventType.Repaint) UiInput.Block(help);
                return;
            }

            const float w = 300f;
            var r = new Rect(Screen.width - w - 10f, 130f, w, 372f);
            GUI.Box(r, "", panel);
            if (Event.current.type == EventType.Repaint) UiInput.Block(r);
            float y = r.y + 8f;
            GUI.Label(new Rect(r.x + 8f, y, w - 16f, 20f), $"Стройка коровника — {Progress * 100f:0} %", heading);
            y += 24f;
            string stats = $"Котлован {PitProgress * 100f:0} %, поддоны {PalletsDelivered}/{PalletsTotal}, вывезено {HauledM3:0.0} м³\n" +
                           $"Отвал {DumpHeapM3:0} м³, ручной грунт {SpoilM3:0} м³, гранул {GranulesActive}";
            GUI.Label(new Rect(r.x + 8f, y, w - 16f, 36f), stats, small);
            y += 38f;
            foreach (var m in Machines())
            {
                GUI.Label(new Rect(r.x + 8f, y, w - 92f, 32f), $"{m.displayName}: {m.State}", small);
                if (GUI.Button(new Rect(r.x + w - 82f, y + 4f, 74f, 22f), "Сесть", button)) m.EnterDriving();
                y += 34f;
            }
            y += 4f;
            if (GUI.Button(new Rect(r.x + 8f, y, w - 16f, 24f), "Экскаватор → самосвал", button)) DemoExcavatorLoad();
            y += 28f;
            if (GUI.Button(new Rect(r.x + 8f, y, w - 16f, 24f), "Бульдозер двигает кучу", button)) DemoBulldozerPush();
            y += 28f;
            if (GUI.Button(new Rect(r.x + 8f, y, w - 16f, 24f), "Кран переносит поддон", button)) DemoCraneLift();
            y += 28f;
            if (GUI.Button(new Rect(r.x + 8f, y, w - 16f, 24f), "Всё сразу (приёмка)", button)) RunAllDemo();
        }
    }
}
