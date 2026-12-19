using System.Collections.Generic;
using System.Text;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Life;

namespace Village.Field
{
    /// <summary>
    /// Стадии поля (PRD «Поле»): стерня → вспахано → подготовлено → засеяно → всходы → рост (3 стадии) → созрело →
    /// убрано → снова стерня. Первые стадии меняет техника (по покрытию маски), стадии роста — игровое время.
    /// </summary>
    public enum FieldStage { Stubble, Ploughed, Prepared, Sown, Sprouts, Growth1, Growth2, Growth3, Ripe, Harvested }

    /// <summary>Полевая операция (что делает машина/орудие). Haul — отвозка зерна прицепом.</summary>
    public enum FieldOp { None, Plough, Cultivate, Sow, Spray, Harvest, Haul, Drive }

    /// <summary>Тип сцепки: навеска (жёстко, с подъёмом гидравликой) или дышло (свободный поворот).</summary>
    public enum HitchKind { Mounted, Trailed }

    /// <summary>Русские названия и коды задач для интерфейса и цифрового двойника.</summary>
    public static class FieldNames
    {
        static readonly string[] stages =
            { "стерня", "вспахано", "подготовлено", "засеяно", "всходы", "рост 1", "рост 2", "рост 3", "созрело", "убрано" };

        public static string Stage(FieldStage s) => stages[(int)s];

        static readonly string[] stageCodes =
            { "stubble", "ploughed", "prepared", "sown", "sprouts", "growth1", "growth2", "growth3", "ripe", "harvested" };

        /// <summary>Код стадии для двойника.</summary>
        public static string Code(FieldStage s) => stageCodes[(int)s];

        public static string Op(FieldOp op) => op switch
        {
            FieldOp.Plough => "вспашка",
            FieldOp.Cultivate => "культивация",
            FieldOp.Sow => "посев",
            FieldOp.Spray => "опрыскивание",
            FieldOp.Harvest => "уборка",
            FieldOp.Haul => "отвозка зерна",
            FieldOp.Drive => "переезд",
            _ => "нет задачи",
        };

        /// <summary>Код задачи для двойника: "plough", "cultivate", "sow", "spray", "harvest", "haul", "drive", "idle".</summary>
        public static string Code(FieldOp op) => op switch
        {
            FieldOp.Plough => "plough",
            FieldOp.Cultivate => "cultivate",
            FieldOp.Sow => "sow",
            FieldOp.Spray => "spray",
            FieldOp.Harvest => "harvest",
            FieldOp.Haul => "haul",
            FieldOp.Drive => "drive",
            _ => "idle",
        };

        public static FieldOp Parse(string task)
        {
            switch ((task ?? "drive").Trim().ToLowerInvariant())
            {
                case "plough": case "plow": return FieldOp.Plough;
                case "cultivate": case "harrow": return FieldOp.Cultivate;
                case "sow": case "seed": return FieldOp.Sow;
                case "spray": return FieldOp.Spray;
                case "harvest": return FieldOp.Harvest;
                case "haul": return FieldOp.Haul;
                case "drive": case "": return FieldOp.Drive;
                default: return FieldOp.None;
            }
        }
    }

    /// <summary>
    /// Геометрия полевых работ и кинематика сцепки.
    /// Челнок: ряд i идёт вдоль Z на x = x₀ + s·w·(i + ½) (s = ±1 — в какую сторону переходим), чётные ряды — на север,
    /// нечётные — на юг; переход между рядами — «омега» (VehicleMath.OmegaTurn).
    /// Прицеп на дышле (одноосный, серьга на c позади задней оси трактора, ось прицепа на L₂ позади серьги):
    /// θ̇₂ = v/L₂·sin(θ₁ − θ₂) − c·θ̇₁/L₂·cos(θ₁ − θ₂) (при c = 0 — классическое θ̇₂ = v/L₂·sin(θ₁ − θ₂)).
    /// В установившемся повороте радиуса R серьга идёт по радиусу √(R² + c²), ось прицепа — по r₂ = √(R² + c² − L₂²)
    /// (прицеп «срезает» поворот), угол складывания φ = atg(c/R) + atg(L₂/r₂).
    /// Задним ходом (v &lt; 0) это уравнение неустойчиво (φ растёт) — прицепы ИИ задом не сдаёт.
    /// </summary>
    public static class FieldMath
    {
        /// <summary>Скорость изменения курса прицепа θ̇₂ по кинематике сцепки (см. summary).</summary>
        public static float TrailerHeadingRate(float v, float theta1, float theta1Rate, float theta2, float hitchOffset, float trailerLength)
        {
            float phi = theta1 - theta2;
            return v / trailerLength * Mathf.Sin(phi) - hitchOffset * theta1Rate / trailerLength * Mathf.Cos(phi);
        }

        /// <summary>Радиус, по которому в установившемся повороте идёт ось прицепа: r₂ = √(R² + c² − L₂²).</summary>
        public static float TrailerTurnRadius(float tractorRadius, float hitchOffset, float trailerLength) =>
            Mathf.Sqrt(Mathf.Max(0f, tractorRadius * tractorRadius + hitchOffset * hitchOffset - trailerLength * trailerLength));

        /// <summary>Число рядов челнока шириной w на участке ширины width (последний ряд может перекрываться).</summary>
        public static int RowCount(float width, float w) => Mathf.Max(1, Mathf.CeilToInt(width / Mathf.Max(0.1f, w) - 0.05f));

        /// <summary>
        /// Линия ряда i (центр захвата) на участке plot (мировые XZ: x — Rect.x, z — Rect.y). Ряд обрезан по
        /// участку и продлён на lead за края (орудие опускается/поднимается до/после кромки).
        /// stepSign = +1 — ряды идут на восток (+X), −1 — на запад.
        /// </summary>
        public static void RowLine(Rect plot, int i, float w, int stepSign, float lead, out Vector3 start, out Vector3 end)
        {
            int n = RowCount(plot.width, w);
            float offset = Mathf.Min(w * (i + 0.5f), plot.width - w * 0.5f);   // последний ряд прижат к кромке
            if (n == 1) offset = plot.width * 0.5f;
            float x = stepSign > 0 ? plot.xMin + offset : plot.xMax - offset;
            var south = new Vector3(x, 0f, plot.yMin - lead);
            var north = new Vector3(x, 0f, plot.yMax + lead);
            bool up = i % 2 == 0;
            start = up ? south : north;
            end = up ? north : south;
        }

        /// <summary>
        /// Маневр подъезда задом к орудию. Строим путь «отъезда» передним ходом из позы сцепки P (курс n): прямо
        /// на straight, дуга радиуса r в сторону side (поворот на 90°), ещё tail по прямой — конец E. Задний ход по
        /// этому пути в обратном порядке (E → P) приводит заднюю ось в P с курсом n. Возвращает точки E → P (+0,3 м за P).
        /// </summary>
        public static List<Vector3> ReverseApproach(Vector3 p, Vector3 n, Vector3 side, float straight, float r, float tail, float step = 1f)
        {
            var fwd = new List<Vector3> { p };
            n.y = side.y = 0f;
            n.Normalize();
            side.Normalize();
            for (float s = step; s < straight; s += step) fwd.Add(p + n * s);
            Vector3 a = p + n * straight;
            fwd.Add(a);
            Vector3 c = a + side * r;   // центр дуги
            int k = Mathf.Max(4, Mathf.CeilToInt(Mathf.PI * 0.5f * r / step));
            for (int i = 1; i <= k; i++)
            {
                float t = Mathf.PI * 0.5f * i / k;
                fwd.Add(c - side * (r * Mathf.Cos(t)) + n * (r * Mathf.Sin(t)));
            }
            Vector3 b = fwd[^1];
            for (float s = step; s <= tail + 1e-3f; s += step) fwd.Add(b + side * s);
            fwd.Reverse();
            // Машина считает путь пройденным за ~0,3 м до конца — продлеваем на 0,3 м, чтобы встать точно в P.
            fwd.Add(p - n * 0.3f);
            return fwd;
        }

        /// <summary>
        /// Маршрут-«змейка» из двойника: на концах рядов точки делают разворот на 180° через короткий переход
        /// шириной w. Колёсная машина так не повернёт (w &lt; 2R), поэтому пара точек конца ряда A и начала
        /// следующего B заменяется «омегой» (VehicleMath.OmegaTurn): курс до A и после B противоположны (cos &lt; −0,8),
        /// |AB| &lt; 3R. Высота точек обнуляется (машина сама берёт высоту террейна).
        /// </summary>
        public static List<Vector3> SmoothSnake(IReadOnlyList<Vector3> pts, float r)
        {
            var output = new List<Vector3>(pts.Count + 32);
            int n = pts.Count;
            for (int i = 0; i < n; i++)
            {
                Vector3 a = Flat(pts[i]);
                if (i >= 1 && i + 2 < n)
                {
                    Vector3 b = Flat(pts[i + 1]);
                    Vector3 fin = a - Flat(pts[i - 1]), fout = Flat(pts[i + 2]) - b, ab = b - a;
                    float w = ab.magnitude;
                    if (fin.sqrMagnitude > 1e-4f && fout.sqrMagnitude > 1e-4f && w > 0.1f && w < 3f * r &&
                        Vector3.Dot(fin.normalized, fout.normalized) < -0.8f)
                    {
                        output.Add(a);
                        Vector3 f = fin.normalized;
                        Vector3 side = ab - f * Vector3.Dot(ab, f);
                        if (side.sqrMagnitude < 1e-4f) { output.Add(b); i++; continue; }
                        VehicleMath.OmegaTurn(a, f, side.normalized, side.magnitude, r, output);
                        i++;   // B уже конец «омеги»
                        continue;
                    }
                }
                output.Add(a);
            }
            return output;
        }

        /// <summary>Курс (рад) из рыскания Unity.</summary>
        public static float Heading(Transform t)
        {
            Vector3 f = t.forward;
            return Mathf.Atan2(f.z, f.x);
        }

        public static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);
    }

    /// <summary>
    /// Реестр полевой техники и полей для цифрового двойника и интерфейса (только чтение): машины (FieldMachine —
    /// id, позиция, скорость, топливо, задача, поле и его стадия, % обработки) и поля (FieldCycle — стадия, % операции).
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class FieldTelemetry
    {
        static readonly List<FieldMachine> machines = new();
        static readonly List<FieldCycle> fields = new();
        public static IReadOnlyList<FieldMachine> Machines => machines;
        public static IReadOnlyList<FieldCycle> Fields => fields;
        /// <summary>Сколько раз страховка сцепки возвращала орудие на место (норма — 0).</summary>
        public static int HitchResnaps;
        /// <summary>Сколько раз машина не смогла сцепиться с первого раза и подъезжала повторно.</summary>
        public static int HitchRetries;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetValues()
        {
            HitchResnaps = HitchRetries = 0;
            providers = false;
        }

        static bool providers;

        /// <summary>
        /// Данные для цифрового двойника: snapshot.extra["fields"] — стадии и % по полям, extra["fieldMachines"] —
        /// машины (id, позиция, курс, скорость, топливо, задача, орудие, поле, стадия, %). Раз в секунду.
        /// </summary>
        internal static void EnsureTwinProviders()
        {
            if (providers) return;
            providers = true;
            Twin.TwinTelemetry.Register("fields", FieldsSnapshot);
            Twin.TwinTelemetry.Register("fieldMachines", MachinesSnapshot);
        }

        static object FieldsSnapshot()
        {
            var list = new List<object>();
            foreach (var f in fields)
            {
                if (f == null) continue;
                list.Add(new Dictionary<string, object>
                {
                    ["id"] = f.fieldId, ["name"] = f.displayName, ["crop"] = f.cropName,
                    ["stage"] = FieldNames.Code(f.Stage), ["stageText"] = FieldNames.Stage(f.Stage),
                    ["op"] = FieldNames.Code(f.NeededOp), ["progress"] = f.Progress01,
                    ["areaHa"] = f.AreaHectares, ["harvestedTons"] = f.HarvestedTons, ["demo"] = f.DemoActive,
                    ["min"] = f.plotMin, ["max"] = f.plotMax,
                });
            }
            return list;
        }

        static object MachinesSnapshot()
        {
            var list = new List<object>();
            foreach (var m in machines)
            {
                if (m == null) continue;
                list.Add(new Dictionary<string, object>
                {
                    ["id"] = m.Id, ["name"] = m.DisplayName, ["pos"] = m.Position, ["heading"] = m.HeadingDeg,
                    ["speedKmh"] = m.SpeedKmh, ["fuelL"] = m.FuelLiters, ["fuel"] = m.Fuel01,
                    ["task"] = m.TaskCode, ["status"] = m.TaskText, ["implement"] = m.ImplementName,
                    ["field"] = m.CurrentField != null ? m.CurrentField.fieldId : "",
                    ["fieldStage"] = m.CurrentField != null ? FieldNames.Code(m.CurrentField.Stage) : "",
                    ["fieldProgress"] = m.FieldProgress01, ["twin"] = m.TwinActive, ["loadT"] = m.LoadTons,
                });
            }
            return list;
        }

        internal static void Register(FieldMachine m) { if (!machines.Contains(m)) machines.Add(m); }
        internal static void Unregister(FieldMachine m) => machines.Remove(m);
        internal static void Register(FieldCycle f) { if (!fields.Contains(f)) fields.Add(f); }
        internal static void Unregister(FieldCycle f) => fields.Remove(f);

        public static FieldMachine FindMachine(string id)
        {
            foreach (var m in machines) if (m != null && m.Id == id) return m;
            return null;
        }

        public static FieldCycle FindField(string id)
        {
            foreach (var f in fields) if (f != null && f.fieldId == id) return f;
            return null;
        }

        /// <summary>Сводка одной строкой на машину/поле (оверлей, лог двойника).</summary>
        public static string Describe()
        {
            var sb = new StringBuilder();
            foreach (var f in fields)
                sb.AppendLine($"Поле «{f.displayName}»: {FieldNames.Stage(f.Stage)}, {f.ProgressText}");
            foreach (var m in machines)
                sb.AppendLine($"{m.Id}: {m.DisplayName} — {m.TaskText}, {m.SpeedKmh:0} км/ч, топливо {m.FuelLiters:0} л");
            if (HitchResnaps > 0 || HitchRetries > 0) sb.AppendLine($"Сцепка: повторных подъездов {HitchRetries}, возвратов орудия {HitchResnaps}");
            return sb.ToString();
        }
    }
}
