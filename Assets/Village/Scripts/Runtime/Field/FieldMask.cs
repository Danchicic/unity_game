using UnityEngine;

namespace Village.Field
{
    /// <summary>
    /// Маска состояния участка поля: сетка клеток cell × cell метров (по умолчанию 0,5 м), в каждой — байт
    /// состояния. Орудие «рисует» полосой своей ширины: клетка меняется, если её центр ближе w/2 к отрезку
    /// пути рабочей точки (расстояние до отрезка: t = clamp((p − a)·(b − a)/|b − a|², 0, 1), d = |p − (a + t(b − a))|).
    /// Для шейдера маска кодируется в RGBA32 «порогами» (R — вспахано и дальше, G — подготовлено и дальше,
    /// B — засеяно, A — убрано): состояния монотонны, поэтому билинейная фильтрация даёт мягкие границы полос.
    /// Счётчики клеток по состояниям ведутся инкрементально — процент обработки считается за O(1).
    /// </summary>
    public sealed class FieldMask
    {
        public const byte Stubble = 0, Ploughed = 1, Prepared = 2, Sown = 3, Harvested = 4;
        const byte StateMask = 0x0F, SprayedFlag = 0x10;

        public readonly Rect rect;      // мировые XZ: x — Rect.x, z — Rect.y
        public readonly float cell;
        public readonly int nx, nz;
        public readonly byte[] cells;
        public int Total => cells.Length;
        /// <summary>Растёт при каждом изменении (по нему растения перестраивают инстансы).</summary>
        public int Version { get; private set; }
        public Texture2D Texture { get; private set; }

        readonly int[] counts = new int[5];
        int sprayed;
        // Прямоугольник изменённых клеток с прошлого TakeDirty (по нему растения перестраивают только свои куски).
        int dirtyI0 = int.MaxValue, dirtyJ0 = int.MaxValue, dirtyI1 = -1, dirtyJ1 = -1;
        Color32[] pixels;
        bool textureDirty;

        public FieldMask(Rect worldRect, float cellSize)
        {
            rect = worldRect;
            cell = Mathf.Max(0.1f, cellSize);
            nx = Mathf.Max(1, Mathf.CeilToInt(rect.width / cell));
            nz = Mathf.Max(1, Mathf.CeilToInt(rect.height / cell));
            cells = new byte[nx * nz];
            counts[Stubble] = cells.Length;
        }

        public static byte State(byte v) => (byte)(v & StateMask);
        public static bool IsSprayed(byte v) => (v & SprayedFlag) != 0;

        public int Count(byte state) => counts[state];
        public float Fraction(byte state) => counts[state] / (float)cells.Length;
        public float SprayedFraction => sprayed / (float)cells.Length;
        /// <summary>Площадь клетки, м².</summary>
        public float CellArea => cell * cell;

        public Vector3 CellCenter(int i, int j) => new(rect.xMin + (i + 0.5f) * cell, 0f, rect.yMin + (j + 0.5f) * cell);

        public byte Get(int i, int j) => cells[j * nx + i];

        /// <summary>Во что переводит клетку операция (255 — не меняет).</summary>
        static byte Target(FieldOp op, byte state) => op switch
        {
            FieldOp.Plough => state == Ploughed ? (byte)255 : Ploughed,
            FieldOp.Cultivate => state == Ploughed ? Prepared : (byte)255,
            FieldOp.Sow => state == Prepared ? Sown : (byte)255,
            FieldOp.Harvest => state == Sown ? Harvested : (byte)255,
            _ => 255,
        };

        void Set(int index, byte value)
        {
            byte old = cells[index];
            if (old == value) return;
            counts[State(old)]--;
            counts[State(value)]++;
            if (IsSprayed(old)) sprayed--;
            if (IsSprayed(value)) sprayed++;
            cells[index] = value;
            textureDirty = true;
            int i = index % nx, j = index / nx;
            if (i < dirtyI0) dirtyI0 = i;
            if (i > dirtyI1) dirtyI1 = i;
            if (j < dirtyJ0) dirtyJ0 = j;
            if (j > dirtyJ1) dirtyJ1 = j;
        }

        /// <summary>Забрать прямоугольник клеток [i0..i1]×[j0..j1], изменённых с прошлого вызова; false — изменений нет.</summary>
        public bool TakeDirty(out int i0, out int j0, out int i1, out int j1)
        {
            i0 = dirtyI0; j0 = dirtyJ0; i1 = dirtyI1; j1 = dirtyJ1;
            dirtyI0 = dirtyJ0 = int.MaxValue;
            dirtyI1 = dirtyJ1 = -1;
            return i1 >= i0 && j1 >= j0;
        }

        /// <summary>Применить операцию к одной клетке; true — клетка изменилась.</summary>
        bool Apply(int index, FieldOp op)
        {
            byte v = cells[index], s = State(v);
            if (op == FieldOp.Spray)
            {
                if (s != Sown || IsSprayed(v)) return false;
                Set(index, (byte)(v | SprayedFlag));
                return true;
            }
            byte t = Target(op, s);
            if (t == 255) return false;
            // Вспашка и уборка сбрасывают отметку опрыскивания, остальные операции её сохраняют.
            byte keep = op == FieldOp.Plough || op == FieldOp.Harvest ? (byte)0 : (byte)(v & SprayedFlag);
            Set(index, (byte)(t | keep));
            return true;
        }

        /// <summary>Полоса полуширины half вдоль отрезка a→b (мир XZ). Возвращает число изменённых клеток.</summary>
        public int Paint(Vector3 a, Vector3 b, float half, FieldOp op)
        {
            float minX = Mathf.Min(a.x, b.x) - half, maxX = Mathf.Max(a.x, b.x) + half;
            float minZ = Mathf.Min(a.z, b.z) - half, maxZ = Mathf.Max(a.z, b.z) + half;
            int i0 = Mathf.Max(0, Mathf.FloorToInt((minX - rect.xMin) / cell)), i1 = Mathf.Min(nx - 1, Mathf.FloorToInt((maxX - rect.xMin) / cell));
            int j0 = Mathf.Max(0, Mathf.FloorToInt((minZ - rect.yMin) / cell)), j1 = Mathf.Min(nz - 1, Mathf.FloorToInt((maxZ - rect.yMin) / cell));
            if (i0 > i1 || j0 > j1) return 0;
            float abx = b.x - a.x, abz = b.z - a.z;
            float len2 = abx * abx + abz * abz;
            float half2 = half * half;
            int changed = 0;
            for (int j = j0; j <= j1; j++)
            {
                float pz = rect.yMin + (j + 0.5f) * cell;
                for (int i = i0; i <= i1; i++)
                {
                    float px = rect.xMin + (i + 0.5f) * cell;
                    float t = len2 < 1e-6f ? 0f : Mathf.Clamp01(((px - a.x) * abx + (pz - a.z) * abz) / len2);
                    float dx = px - (a.x + abx * t), dz = pz - (a.z + abz * t);
                    if (dx * dx + dz * dz > half2) continue;
                    if (Apply(j * nx + i, op)) changed++;
                }
            }
            if (changed > 0) Version++;
            return changed;
        }

        /// <summary>Доля клеток полосы (как в Paint), которые эта операция уже не изменит, — ряд можно пропустить.</summary>
        public float DoneFraction(Vector3 a, Vector3 b, float half, FieldOp op)
        {
            int total = 0, done = 0;
            float abx = b.x - a.x, abz = b.z - a.z, len2 = abx * abx + abz * abz, half2 = half * half;
            int i0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(a.x, b.x) - half - rect.xMin) / cell));
            int i1 = Mathf.Min(nx - 1, Mathf.FloorToInt((Mathf.Max(a.x, b.x) + half - rect.xMin) / cell));
            int j0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(a.z, b.z) - half - rect.yMin) / cell));
            int j1 = Mathf.Min(nz - 1, Mathf.FloorToInt((Mathf.Max(a.z, b.z) + half - rect.yMin) / cell));
            for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                Vector3 p = CellCenter(i, j);
                float t = len2 < 1e-6f ? 0f : Mathf.Clamp01(((p.x - a.x) * abx + (p.z - a.z) * abz) / len2);
                float dx = p.x - (a.x + abx * t), dz = p.z - (a.z + abz * t);
                if (dx * dx + dz * dz > half2) continue;
                total++;
                byte v = cells[j * nx + i];
                bool can = op == FieldOp.Spray ? State(v) == Sown && !IsSprayed(v) : Target(op, State(v)) != 255;
                if (!can) done++;
            }
            return total == 0 ? 1f : done / (float)total;
        }

        /// <summary>Довести операцию по всему участку (кнопка «следующая стадия», завершение стадии). Возвращает число клеток.</summary>
        public int ApplyAll(FieldOp op)
        {
            int changed = 0;
            for (int k = 0; k < cells.Length; k++) if (Apply(k, op)) changed++;
            if (changed > 0) Version++;
            return changed;
        }

        /// <summary>Все клетки в одно состояние (новый цикл — стерня; загрузка сохранения).</summary>
        public void Fill(byte state)
        {
            for (int k = 0; k < cells.Length; k++) Set(k, state);
            Version++;
        }

        /// <summary>Загрузка из сохранения (байты клеток); неверный размер — игнор.</summary>
        public bool Load(byte[] data)
        {
            if (data == null || data.Length != cells.Length) return false;
            for (int k = 0; k < cells.Length; k++) Set(k, data[k]);
            Version++;
            return true;
        }

        /// <summary>Залить изменения в текстуру (не чаще нескольких раз в секунду: весь массив ~50 КБ).</summary>
        public Texture2D Upload()
        {
            if (Texture == null)
            {
                Texture = new Texture2D(nx, nz, TextureFormat.RGBA32, false, true)
                {
                    name = "FieldMask",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontSave,
                };
                pixels = new Color32[cells.Length];
                textureDirty = true;
            }
            if (!textureDirty) return Texture;
            textureDirty = false;
            for (int k = 0; k < cells.Length; k++)
            {
                byte s = State(cells[k]);
                pixels[k] = new Color32(
                    s >= Ploughed && s != Harvested ? (byte)255 : (byte)0,
                    s >= Prepared && s != Harvested ? (byte)255 : (byte)0,
                    s == Sown ? (byte)255 : (byte)0,
                    s == Harvested ? (byte)255 : (byte)0);
            }
            Texture.SetPixels32(pixels);
            Texture.Apply(false);
            return Texture;
        }

        public void Dispose()
        {
            if (Texture != null) { if (Application.isPlaying) Object.Destroy(Texture); else Object.DestroyImmediate(Texture); }
            Texture = null;
        }
    }
}
