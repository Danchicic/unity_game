using System;
using System.Collections.Generic;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Core;
using Village.Life;

namespace Village.Field
{
    /// <summary>
    /// Цикл поля (практики 12–16): участок поля с маской состояний (FieldMask), стадия, рост по игровому времени,
    /// заявки техники на операции. Операционные стадии (стерня → вспахано → подготовлено → засеяно, созрело → убрано)
    /// меняются, когда покрытие маски нужным состоянием ≥ completeShare (остаток клеток доводится сразу — края
    /// и огрехи). Стадии роста — по часам: от посева до созревания 4 игровых дня (PRD), в демо — по demoStageHours.
    /// Вид: меш-подложка участка с шейдером Village/FieldSoil (маска → смешение текстур), растения — FieldCrop
    /// (RenderMeshInstanced). TerrainData не меняется вовсе — откатывать нечего.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class FieldCycle : MonoBehaviour, ISaveable
    {
        static readonly ProfilerMarker Marker = new("Field.Cycle");
        static readonly List<FieldCycle> all = new();
        public static IReadOnlyList<FieldCycle> All => all;
        /// <summary>Любое поле сменило стадию (журнал, интерфейс, двойник).</summary>
        public static event Action<FieldCycle> AnyStageChanged;

        static readonly int MaskId = Shader.PropertyToID("_Mask");
        static readonly int CanopyId = Shader.PropertyToID("_Canopy");
        static readonly int CanopyColorId = Shader.PropertyToID("_CanopyColor");

        [Header("Участок (мир)")]
        public string fieldId = "north";
        public string displayName = "северное поле";
        public string cropName = "пшеница";
        [Tooltip("Участок: min/max по X и Z мира. Ряды идут вдоль Z.")]
        public Vector2 plotMin, plotMax;
        public float cellSize = 0.5f;
        [Tooltip("+1 — ряды переходят на восток (+X), −1 — на запад.")]
        public int stepSign = 1;
        [Tooltip("Конец дороги у поля (въезд).")]
        public Vector3 gate;
        [Tooltip("Где комбайн выгружает бункер в прицеп (поза на краю поля) и куда смотрит.")]
        public Vector3 unloadPoint;
        public float unloadYaw = 90f;
        [Tooltip("Где отвозчик ждёт комбайн.")]
        public Vector3 haulWaitPoint;
        public float haulWaitYaw;

        [Header("Вид")]
        public MeshRenderer overlay;
        public FieldCrop crop;
        public Color youngCanopy = new(0.33f, 0.52f, 0.2f), ripeCanopy = new(0.8f, 0.66f, 0.3f);

        [Header("Агрономия")]
        [Tooltip("Стадия при первом запуске.")]
        public FieldStage startStage = FieldStage.Stubble;
        [Tooltip("Часы игрового времени: засеяно→всходы, всходы→рост1, рост1→рост2, рост2→рост3, рост3→созрело (сумма 96 ч = 4 дня).")]
        public float[] growthHours = { 12f, 18f, 22f, 22f, 22f };
        [Tooltip("Убрано → стерня (новый цикл), ч.")]
        public float restHours = 12f;
        [Tooltip("Длительность каждой стадии роста в демо-режиме, ч (при ×10 1 ч = 6 с).")]
        public float demoStageHours = 1f;
        [Tooltip("Демо: сколько проходов каждой операции машина делает «вживую»; остаток поля засчитывается разом.")]
        public int demoRows = 6;
        [Tooltip("Урожайность, т/га; опрыскивание прибавляет sprayBonus.")]
        public float yieldPerHectare = 3.2f;
        public float sprayBonus = 0.15f;
        [Tooltip("Доля покрытия, при которой операция считается выполненной.")]
        public float completeShare = 0.96f;

        public FieldMask Mask { get; private set; }
        public FieldStage Stage { get; private set; }
        /// <summary>Когда началась текущая стадия (GameClock.TotalHours).</summary>
        public double StageSince { get; private set; }
        public bool DemoActive { get; private set; }
        /// <summary>Убрано за последний цикл, т.</summary>
        public float HarvestedTons { get; private set; }
        public Rect Plot => Rect.MinMaxRect(plotMin.x, plotMin.y, plotMax.x, plotMax.y);
        public float AreaHectares => (plotMax.x - plotMin.x) * (plotMax.y - plotMin.y) / 10000f;
        public bool Sprayed => Mask != null && Mask.SprayedFraction >= 0.8f * Mask.Fraction(FieldMask.Sown) && Mask.Count(FieldMask.Sown) > 0;
        public string SaveKey => "field:" + fieldId;
        public event Action<FieldCycle> StageChanged;

        readonly Dictionary<FieldOp, FieldMachine> claims = new();
        readonly Dictionary<FieldOp, double> waitingSince = new();
        Material sharedOverlay, overlayInstance;
        float timer;
        bool sprayLogged;

        void Awake()
        {
            Mask = new FieldMask(Plot, cellSize);
            Stage = startStage;
            StageSince = GameClock.TotalHours;
            FillForStage(startStage);
        }

        void OnEnable()
        {
            all.Add(this);
            FieldTelemetry.Register(this);
            FieldTelemetry.EnsureTwinProviders();
            SaveRegistry.Register(this);
            if (overlay != null && overlayInstance == null)
            {
                sharedOverlay = overlay.sharedMaterial;
                if (sharedOverlay != null)
                {
                    // Свой экземпляр материала на поле (маска у каждого поля своя); при выключении — возврат общего.
                    overlayInstance = new Material(sharedOverlay) { name = sharedOverlay.name + " (" + fieldId + ")", hideFlags = HideFlags.DontSave };
                    overlay.sharedMaterial = overlayInstance;
                }
            }
            ApplyVisuals(true);
        }

        void OnDisable()
        {
            all.Remove(this);
            FieldTelemetry.Unregister(this);
            SaveRegistry.Unregister(this);
            if (overlay != null && sharedOverlay != null) overlay.sharedMaterial = sharedOverlay;
            if (overlayInstance != null) { if (Application.isPlaying) Destroy(overlayInstance); else DestroyImmediate(overlayInstance); }
            overlayInstance = null;
        }

        void OnDestroy() => Mask?.Dispose();

        public static FieldCycle Find(string id)
        {
            foreach (var f in all) if (f.fieldId == id) return f;
            return null;
        }

        /// <summary>Участок, внутри которого (с запасом margin) лежит точка.</summary>
        public static FieldCycle At(Vector3 world, float margin = 0f)
        {
            foreach (var f in all)
                if (world.x >= f.plotMin.x - margin && world.x <= f.plotMax.x + margin &&
                    world.z >= f.plotMin.y - margin && world.z <= f.plotMax.y + margin)
                    return f;
            return null;
        }

        // ---------- Что нужно полю ----------

        /// <summary>Какая операция нужна полю сейчас (None — ждёт роста или отдыхает).</summary>
        public FieldOp NeededOp => Stage switch
        {
            FieldStage.Stubble => FieldOp.Plough,
            FieldStage.Ploughed => FieldOp.Cultivate,
            FieldStage.Prepared => FieldOp.Sow,
            FieldStage.Sprouts or FieldStage.Growth1 => Sprayed ? FieldOp.None : FieldOp.Spray,
            FieldStage.Ripe => FieldOp.Harvest,
            _ => FieldOp.None,
        };

        /// <summary>Нужна ли полю операция op прямо сейчас.</summary>
        public bool Needs(FieldOp op) => op != FieldOp.None && NeededOp == op;

        /// <summary>Доля выполненной текущей операции (0..1) или прогресс роста/отдыха.</summary>
        public float Progress01
        {
            get
            {
                if (Mask == null) return 0f;
                switch (Stage)
                {
                    case FieldStage.Stubble: return Mask.Fraction(FieldMask.Ploughed);
                    case FieldStage.Ploughed: return Mask.Fraction(FieldMask.Prepared);
                    case FieldStage.Prepared: return Mask.Fraction(FieldMask.Sown);
                    case FieldStage.Ripe: return Mask.Fraction(FieldMask.Harvested);
                    case FieldStage.Harvested: return Mathf.Clamp01((float)((GameClock.TotalHours - StageSince) / StageHours(Stage)));
                    default:
                        return Mathf.Clamp01((float)((GameClock.TotalHours - StageSince) / StageHours(Stage)));
                }
            }
        }

        public string ProgressText
        {
            get
            {
                var op = NeededOp;
                if (Stage == FieldStage.Ripe || op == FieldOp.Plough || op == FieldOp.Cultivate || op == FieldOp.Sow)
                    return $"{FieldNames.Op(op)} {Progress01 * 100f:0} %";
                if (op == FieldOp.Spray) return $"рост {Progress01 * 100f:0} %, опрыскивание {Mask.SprayedFraction * 100f:0} %";
                return Stage == FieldStage.Harvested ? $"отдых {Progress01 * 100f:0} %" : $"рост {Progress01 * 100f:0} %";
            }
        }

        double StageHours(FieldStage s)
        {
            if (s == FieldStage.Harvested) return DemoActive ? demoStageHours : restHours;
            int k = (int)s - (int)FieldStage.Sown;
            if (k < 0 || k >= growthHours.Length) return 1.0;
            return DemoActive ? demoStageHours : growthHours[k];
        }

        // ---------- Заявки техники ----------

        /// <summary>Сколько игровых часов операция op ждёт исполнителя (для «запасной» техники).</summary>
        public float WaitingHours(FieldOp op)
        {
            if (!Needs(op)) return 0f;
            if (!waitingSince.TryGetValue(op, out double since)) waitingSince[op] = since = GameClock.TotalHours;
            return (float)(GameClock.TotalHours - since);
        }

        public FieldMachine ClaimedBy(FieldOp op) => claims.TryGetValue(op, out var m) && m != null ? m : null;

        /// <summary>Взять операцию: одна машина на операцию поля.</summary>
        public bool TryClaim(FieldOp op, FieldMachine m)
        {
            var current = ClaimedBy(op);
            if (current != null && current != m) return false;
            claims[op] = m;
            return true;
        }

        public void Release(FieldMachine m)
        {
            FieldOp found = FieldOp.None;
            foreach (var kv in claims) if (kv.Value == m) found = kv.Key;
            if (found != FieldOp.None) claims.Remove(found);
        }

        // ---------- Работа орудий ----------

        /// <summary>
        /// Орудие прошло рабочей точкой от a до b с шириной захвата width. Для уборки возвращает намолот, т
        /// (урожайность × площадь убранных клеток); убирать можно только созревшее поле.
        /// </summary>
        public float Paint(FieldOp op, Vector3 a, Vector3 b, float width)
        {
            if (Mask == null || op == FieldOp.None || op == FieldOp.Drive || op == FieldOp.Haul) return 0f;
            if (op == FieldOp.Harvest && Stage != FieldStage.Ripe) return 0f;
            if (op == FieldOp.Sow && Stage != FieldStage.Prepared) return 0f;
            int changed = Mask.Paint(a, b, width * 0.5f, op);
            if (changed == 0) return 0f;
            if (op == FieldOp.Plough && Stage >= FieldStage.Sown)
            {
                // Перепахали посевы (приказ двойника): поле снова «вспахано».
                SetStage(FieldStage.Ploughed, $"{displayName}: посевы перепаханы");
            }
            return op == FieldOp.Harvest ? Tons(changed) : 0f;
        }

        float Tons(int cellCount) =>
            cellCount * Mask.CellArea / 10000f * yieldPerHectare * (1f + (Sprayed || Mask.SprayedFraction > 0.5f ? sprayBonus : 0f));

        void Update()
        {
            using (Marker.Auto())
            {
                timer -= Time.deltaTime;
                if (timer > 0f) return;
                timer = 0.25f;
                CheckStage();
                ApplyVisuals(false);
            }
        }

        /// <summary>Переходы стадий: по покрытию маски (операции) и по часам (рост, отдых).</summary>
        void CheckStage()
        {
            switch (Stage)
            {
                case FieldStage.Stubble when Mask.Fraction(FieldMask.Ploughed) >= completeShare:
                    Mask.ApplyAll(FieldOp.Plough);
                    SetStage(FieldStage.Ploughed, $"{displayName} вспахано");
                    break;
                case FieldStage.Ploughed when Mask.Fraction(FieldMask.Prepared) >= completeShare:
                    Mask.ApplyAll(FieldOp.Cultivate);
                    SetStage(FieldStage.Prepared, $"{displayName}: культивация закончена, можно сеять");
                    break;
                case FieldStage.Prepared when Mask.Fraction(FieldMask.Sown) >= completeShare:
                    Mask.ApplyAll(FieldOp.Sow);
                    SetStage(FieldStage.Sown, $"{displayName} засеяно ({cropName})");
                    break;
                case FieldStage.Ripe when Mask.Count(FieldMask.Sown) <= Mask.Total * (1f - completeShare):
                    // Огрехи по краям — тоже в бункер «вне кадра», чтобы урожай сошёлся.
                    float rest = Tons(Mask.ApplyAll(FieldOp.Harvest));
                    if (rest > 0f) FarmStock.GrainTons += rest;
                    SetStage(FieldStage.Harvested, $"{displayName} убрано: {HarvestedTons + rest:0.0} т");
                    break;
                case >= FieldStage.Sown and < FieldStage.Ripe:
                case FieldStage.Harvested:
                    if (GameClock.TotalHours - StageSince >= StageHours(Stage)) NextTimedStage();
                    break;
            }
            if (Stage is FieldStage.Sprouts or FieldStage.Growth1 && !sprayLogged && Sprayed)
            {
                sprayLogged = true;
                EventLog.Add($"{displayName}: посевы обработаны (+{sprayBonus * 100f:0} % к урожаю)", Center, transform);
            }
        }

        void NextTimedStage()
        {
            if (Stage == FieldStage.Harvested)
            {
                Mask.Fill(FieldMask.Stubble);
                HarvestedTons = 0f;
                sprayLogged = false;
                SetStage(FieldStage.Stubble, $"{displayName}: новый цикл — стерня, ждёт вспашки");
                if (DemoActive)
                {
                    DemoActive = false;
                    EventLog.Add($"Демо поля «{displayName}» завершено: все стадии пройдены", Center, transform);
                }
                return;
            }
            var next = Stage + 1;
            SetStage(next, next == FieldStage.Ripe ? $"{displayName}: {cropName} созрела — пора убирать" : $"{displayName}: {FieldNames.Stage(next)}");
        }

        void SetStage(FieldStage s, string log)
        {
            if (Stage == s) return;
            Stage = s;
            StageSince = GameClock.TotalHours;
            waitingSince.Clear();
            claims.Clear();   // исполнители сами увидят, что операция закрыта
            if (!string.IsNullOrEmpty(log)) EventLog.Add(log, Center, transform);
            ApplyVisuals(true);
            StageChanged?.Invoke(this);
            AnyStageChanged?.Invoke(this);
        }

        /// <summary>Учесть намолот (комбайн выгрузил в прицеп/на ток) — для сводки по полю.</summary>
        public void AddHarvested(float tons) => HarvestedTons += tons;

        public Vector3 Center => new((plotMin.x + plotMax.x) * 0.5f, transform.position.y, (plotMin.y + plotMax.y) * 0.5f);

        // ---------- Демонстрация ----------

        /// <summary>
        /// «Следующая стадия»: доводит текущую операцию по всему участку (или пропускает остаток роста/отдыха).
        /// Машины, занятые операцией, увидят смену стадии и поедут дальше/домой.
        /// </summary>
        public void AdvanceStage()
        {
            switch (Stage)
            {
                case FieldStage.Stubble: Mask.ApplyAll(FieldOp.Plough); break;
                case FieldStage.Ploughed: Mask.ApplyAll(FieldOp.Cultivate); break;
                case FieldStage.Prepared: Mask.ApplyAll(FieldOp.Sow); break;
                case FieldStage.Ripe:
                    float tons = Tons(Mask.ApplyAll(FieldOp.Harvest));
                    FarmStock.GrainTons += tons;
                    HarvestedTons += tons;
                    break;
                default:
                    StageSince = GameClock.TotalHours - StageHours(Stage) - 0.01;
                    break;
            }
            CheckStage();
        }

        /// <summary>
        /// Демо всех стадий: скорость ×10, техника работает вне расписания, стадии роста — по demoStageHours.
        /// Площадь поля настоящая (северное 3,66 га), а скорость техники — реальная (м/с) при игровой минуте = 1 с:
        /// одна вспашка К-700 (захват 2,8 м, 78 проходов по 168 м ≈ 13 км) заняла бы ~90 игровых часов. Поэтому в
        /// демо каждая операция делает demoRows проходов вживую (сцепка, опускание орудия, развороты, выгрузка
        /// комбайна в прицеп), а остаток засчитывается разом (CompleteOperation; намолот остатка — сразу на ток).
        /// Полный круг при ×10 — около 10–12 минут. Вне демо техника обрабатывает всё поле по расписанию 8–17.
        /// </summary>
        public void RunAllStagesDemo()
        {
            DemoActive = true;
            GameClock.SetSpeed(GameClock.Speeds.Length - 1);
            EventLog.Add($"Демо поля «{displayName}»: все стадии при ×10", Center, transform);
        }

        public void StopDemo() => DemoActive = false;

        /// <summary>Демо: машина сделала rows проходов — пора засчитать остаток операции разом.</summary>
        public bool DemoShortcut(int rows) => DemoActive && demoRows > 0 && rows >= demoRows;

        /// <summary>Довести операцию op по всему полю (огрехи, остаток в демо). Опрыскивание стадию не меняет.</summary>
        public void CompleteOperation(FieldOp op)
        {
            if (op == FieldOp.Spray)
            {
                Mask.ApplyAll(FieldOp.Spray);
                CheckStage();
                return;
            }
            if (op == NeededOp) AdvanceStage();
        }

        // ---------- Вид ----------

        void FillForStage(FieldStage s)
        {
            byte state = s switch
            {
                FieldStage.Stubble => FieldMask.Stubble,
                FieldStage.Ploughed => FieldMask.Ploughed,
                FieldStage.Prepared => FieldMask.Prepared,
                FieldStage.Harvested => FieldMask.Harvested,
                _ => FieldMask.Sown,
            };
            Mask.Fill(state);
        }

        /// <summary>Доля «зелени» издали (подложка под растениями): всходы 0,2 … рост 3 / созрело 0,95.</summary>
        public float CanopyCover => Stage switch
        {
            FieldStage.Sprouts => 0.2f,
            FieldStage.Growth1 => 0.5f,
            FieldStage.Growth2 => 0.75f,
            FieldStage.Growth3 => 0.9f,
            FieldStage.Ripe => 0.95f,
            _ => 0f,
        };

        public Color CanopyColor => Stage switch
        {
            FieldStage.Growth3 => Color.Lerp(youngCanopy, ripeCanopy, 0.35f),
            FieldStage.Ripe => ripeCanopy,
            _ => youngCanopy,
        };

        void ApplyVisuals(bool force)
        {
            if (Mask == null) return;
            var tex = Mask.Upload();
            if (overlayInstance != null)
            {
                if (force || overlayInstance.GetTexture(MaskId) != tex) overlayInstance.SetTexture(MaskId, tex);
                overlayInstance.SetFloat(CanopyId, CanopyCover);
                overlayInstance.SetColor(CanopyColorId, CanopyColor);
            }
            if (crop != null) crop.Refresh(this, force);
        }

        // ---------- Сохранение ----------

        [Serializable]
        struct SaveData
        {
            public int stage;
            public double stageSince;
            public float harvested;
            public bool demo;
            public string cells;
        }

        public string Capture() => JsonUtility.ToJson(new SaveData
        {
            stage = (int)Stage,
            stageSince = StageSince,
            harvested = HarvestedTons,
            demo = DemoActive,
            cells = Convert.ToBase64String(Mask.cells),
        });

        public void Restore(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            var d = JsonUtility.FromJson<SaveData>(json);
            Stage = (FieldStage)Mathf.Clamp(d.stage, 0, (int)FieldStage.Harvested);
            StageSince = d.stageSince;
            HarvestedTons = d.harvested;
            DemoActive = d.demo;
            claims.Clear();
            waitingSince.Clear();
            byte[] data = null;
            try { data = Convert.FromBase64String(d.cells ?? ""); } catch (FormatException) { }
            if (!Mask.Load(data)) FillForStage(Stage);
            sprayLogged = Sprayed;
            ApplyVisuals(true);
            StageChanged?.Invoke(this);
        }
    }
}
