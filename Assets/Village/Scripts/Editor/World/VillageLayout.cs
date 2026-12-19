using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.EditorTools.World
{
    /// <summary>
    /// План деревни из раздела PRD «Карта деревни». Координаты локальные: (0, 0) — центр карты 1,5 × 1,5 км,
    /// ось +Z — север. Ядро деревни ~500 × 400 м: две улицы с 35 дворами, центр, ферма, скотный и машинный двор,
    /// ток с элеватором и ж/д тупиком; вокруг — 4 поля, луг, река с мостом, пруд, взлётка, стройка и лес.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class VillageLayout
    {
        public const float Size = 1536f;
        public const float Half = Size * 0.5f;
        public const float TerrainHeight = 60f;
        public const float BaseHeight = 20f;
        public const float WaterLevel = BaseHeight - 1.5f;
        public const float RailZ = 262f;
        public const float RailStartX = 100f;   // тупик западнее элеватора: поезду нужно ~90 м, чтобы подать под трубу все 8 хопперов
        public const float YardWidth = 24f;
        public const float YardDepth = 40f;

        public static Vector3 ToWorld(Vector2 local, float y = 0f) => new(local.x + Half, y, local.y + Half);
        public static Vector2 ToLocal(Vector3 world) => new(world.x - Half, world.z - Half);

        // ---------- Дороги ----------
        public readonly struct Road
        {
            public readonly Vector2[] points;
            public readonly float width;
            public Road(float width, params Vector2[] points) { this.width = width; this.points = points; }
        }

        public static readonly Road[] Roads =
        {
            new(8f, new Vector2(-240, 0), new Vector2(400, 0), new Vector2(540, 0)),            // Центральная улица и дальше к востоку
            new(7f, new Vector2(-240, -110), new Vector2(50, -110), new Vector2(50, 0)),        // Садовая улица и связка с Центральной
            new(7f, new Vector2(-240, 100), new Vector2(-240, -110)),                           // Западный проезд
            new(7f, new Vector2(-240, 100), new Vector2(260, 100)),                             // Фермерская дорога
            new(7f, new Vector2(260, 0), new Vector2(260, 245)),                                // К току и элеватору
            new(6f, new Vector2(400, 0), new Vector2(400, 330)),                                // К северо-восточному полю через переезд
            new(6f, new Vector2(40, 100), new Vector2(40, 300)),                                // К северному полю
            new(6f, new Vector2(-240, 0), new Vector2(-310, 0)),                                // К западному полю
            new(6f, new Vector2(0, -110), new Vector2(0, -385), new Vector2(60, -385)),         // На юг: мост, взлётка
        };

        // ---------- Зоны ----------
        public static readonly Rect FieldWest = MinMax(-520, -150, -310, 90);
        public static readonly Rect FieldNorth = MinMax(-150, 300, 80, 480);
        public static readonly Rect FieldNorthEast = MinMax(330, 300, 520, 470);
        public static readonly Rect FieldSouth = MinMax(-250, -470, -30, -340);
        public static readonly Rect[] Fields = { FieldWest, FieldNorth, FieldNorthEast, FieldSouth };

        public static readonly Rect Meadow = MinMax(-300, -235, 300, -165);
        public static readonly Rect Airstrip = MinMax(60, -400, 660, -370);
        public static readonly Rect Construction = MinMax(-310, -95, -250, -20);
        public static readonly Rect Center = MinMax(60, -25, 170, 25);
        public static readonly Rect DairyPad = MinMax(-270, 110, -100, 240);
        public static readonly Rect LivestockPad = MinMax(-90, 110, 30, 240);
        public static readonly Rect MachinePad = MinMax(60, 110, 150, 200);
        public static readonly Rect GrainPad = MinMax(170, 150, 300, 258);
        public static readonly Rect Core = MinMax(-320, -180, 320, 300);

        public static readonly Rect[] DirtPads = { DairyPad, LivestockPad, Construction };
        public static readonly Rect[] GravelPads = { MachinePad, GrainPad, Center };

        public static readonly Vector2 Pond = new(120, -195);
        public const float PondRadius = 22f;

        public static Rect MinMax(float x0, float z0, float x1, float z1) => Rect.MinMaxRect(x0, z0, x1, z1);

        public static float RiverZ(float x) => -270f + 35f * Mathf.Sin(x / 170f) + 15f * Mathf.Sin(x / 57f + 1f);
        public static float RiverDistance(float x, float z) => Mathf.Abs(z - RiverZ(x));

        // ---------- Дворы ----------
        public readonly struct Yard
        {
            public readonly int index;
            public readonly Vector2 front;   // середина передней (уличной) границы
            public readonly float yaw;       // 0 — двор уходит на север, 180 — на юг
            public readonly bool isPlayer;
            public readonly bool lastInRow;
            public Yard(int index, Vector2 front, float yaw, bool isPlayer, bool lastInRow)
            { this.index = index; this.front = front; this.yaw = yaw; this.isPlayer = isPlayer; this.lastInRow = lastInRow; }

            public Quaternion Rotation => Quaternion.Euler(0, yaw, 0);
            /// <summary>Локальная точка двора (x поперёк, z вглубь от улицы) → локальная точка карты.</summary>
            public Vector2 Point(float x, float z)
            {
                Vector3 p = Rotation * new Vector3(x, 0, z);
                return front + new Vector2(p.x, p.z);
            }
        }

        public static List<Yard> Yards()
        {
            var yards = new List<Yard>();
            void Row(float startX, int count, float frontZ, float yaw, int playerIndex = -1)
            {
                for (int i = 0; i < count; i++)
                {
                    float x = startX + YardWidth * (i + 0.5f);
                    // Для дворов на южной стороне «левая» граница двора смотрит на восток — порядок обхода зеркальный.
                    yards.Add(new Yard(yards.Count, new Vector2(x, frontZ), yaw, i == playerIndex, yaw == 0 ? i == count - 1 : i == 0));
                }
            }
            Row(-200, 10, 6, 0, playerIndex: 9);    // Центральная, север
            Row(-200, 10, -6, 180);                 // Центральная, юг
            Row(-200, 8, -104, 0);                  // Садовая, север
            Row(-200, 7, -116, 180);                // Садовая, юг
            return yards;
        }

        public static Rect YardRect(Yard y)
        {
            Vector2 a = y.Point(-YardWidth * 0.5f, 0), b = y.Point(YardWidth * 0.5f, YardDepth);
            return MinMax(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        /// <summary>Огород двора — в локальных координатах двора (x -7..5, z 26..34).</summary>
        public static Rect GardenRect(Yard y)
        {
            Vector2 a = y.Point(-7f, 26f), b = y.Point(5f, 34f);
            return MinMax(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        // ---------- Рельеф ----------
        static float Fbm(float x, float z, int octaves = 4)
        {
            float sum = 0, amp = 0.5f, freq = 1f;
            for (int i = 0; i < octaves; i++)
            {
                sum += amp * Mathf.PerlinNoise(x * freq + 31.7f, z * freq + 17.3f);
                amp *= 0.5f;
                freq *= 2.03f;
            }
            return sum / 0.9375f;
        }

        public static float SmoothStep(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        static float BoxDistance(float x, float z) => Mathf.Max(Mathf.Abs(x), Mathf.Abs(z));

        /// <summary>Маска прямоугольника с мягким краем falloff (1 внутри, 0 снаружи).</summary>
        public static float RectMask(Rect r, float x, float z, float falloff)
        {
            float dx = Mathf.Max(r.xMin - x, 0f, x - r.xMax);
            float dz = Mathf.Max(r.yMin - z, 0f, z - r.yMax);
            return 1f - SmoothStep(0f, falloff, Mathf.Sqrt(dx * dx + dz * dz));
        }

        /// <summary>Высота рельефа в метрах.</summary>
        public static float Height(float x, float z)
        {
            float h = BaseHeight + (Fbm(x * 0.006f, z * 0.006f) - 0.5f) * 1.2f;
            float dRiver = RiverDistance(x, z);

            float hills = SmoothStep(380f, 700f, BoxDistance(x, z)) * 26f * Fbm(x * 0.0035f + 5f, z * 0.0035f + 9f);
            hills *= SmoothStep(25f, 90f, dRiver);
            if (x > 150f) hills *= SmoothStep(14f, 55f, Mathf.Abs(z - RailZ));
            h += hills;

            float core = RectMask(Core, x, z, 70f);
            h = Mathf.Lerp(h, BaseHeight + (Fbm(x * 0.01f, z * 0.01f) - 0.5f) * 0.5f, core);
            h = Mathf.Lerp(h, BaseHeight, RectMask(MinMax(Airstrip.xMin - 20, Airstrip.yMin - 10, Airstrip.xMax + 20, Airstrip.yMax + 10), x, z, 45f));

            h -= 3.6f * (1f - SmoothStep(5f, 18f, dRiver)) + 0.8f * (1f - SmoothStep(18f, 45f, dRiver));
            float dPond = Vector2.Distance(new Vector2(x, z), Pond);
            h -= 2.8f * (1f - SmoothStep(12f, 24f, dPond));
            return h;
        }

        // ---------- Раскраска террейна: трава, грунт, гравий, пашня ----------
        public static float DistanceToRoad(Vector2 p, out float halfWidth)
        {
            float best = float.MaxValue;
            halfWidth = 3f;
            foreach (var road in Roads)
            {
                for (int i = 0; i < road.points.Length - 1; i++)
                {
                    float d = DistanceToSegment(p, road.points[i], road.points[i + 1]) - road.width * 0.5f;
                    if (d < best) { best = d; halfWidth = road.width * 0.5f; }
                }
            }
            return best;
        }

        public static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            return Vector2.Distance(p, a + ab * t);
        }

        /// <summary>Веса четырёх слоёв (трава, грунт, гравий, пашня) в точке; gardens — огороды дворов.</summary>
        public static Vector4 Splat(float x, float z, List<Rect> gardens)
        {
            var p = new Vector2(x, z);
            float road = 1f - SmoothStep(-0.5f, 1.5f, DistanceToRoad(p, out _));
            float gravel = road;
            foreach (var pad in GravelPads) gravel = Mathf.Max(gravel, RectMask(pad, x, z, 3f));
            if (x > RailStartX - 5f) gravel = Mathf.Max(gravel, 1f - SmoothStep(2f, 4f, Mathf.Abs(z - RailZ)));

            float dirt = 0f;
            foreach (var pad in DirtPads) dirt = Mathf.Max(dirt, RectMask(pad, x, z, 4f) * (0.45f + 0.5f * Mathf.PerlinNoise(x * 0.07f + 2f, z * 0.07f + 8f)));
            foreach (var g in gardens) dirt = Mathf.Max(dirt, RectMask(g, x, z, 0.8f));
            dirt = Mathf.Max(dirt, (1f - SmoothStep(8f, 16f, RiverDistance(x, z))) * 0.9f);
            dirt = Mathf.Max(dirt, (1f - SmoothStep(14f, 22f, Vector2.Distance(p, Pond))) * 0.8f);
            dirt = Mathf.Max(dirt, RectMask(Airstrip, x, z, 2f) * (0.45f + 0.3f * Mathf.PerlinNoise(x * 0.05f, z * 0.05f)));
            dirt = Mathf.Max(dirt, Mathf.Clamp01((Mathf.PerlinNoise(x * 0.02f + 3, z * 0.02f + 7) - 0.62f) * 2.5f) * 0.6f);

            float plough = 0f;
            foreach (var f in Fields) plough = Mathf.Max(plough, RectMask(f, x, z, 3f));

            gravel = Mathf.Clamp01(gravel);
            plough = Mathf.Clamp01(plough) * (1f - gravel);
            dirt = Mathf.Clamp01(dirt) * (1f - gravel) * (1f - plough);
            float grass = Mathf.Max(0f, 1f - gravel - dirt - plough);
            float sum = grass + dirt + gravel + plough;
            return new Vector4(grass, dirt, gravel, plough) / sum;
        }

        /// <summary>Можно ли ставить дерево или траву (не дорога, не поле, не вода, не площадка).</summary>
        public static bool IsOpenGround(float x, float z, float margin)
        {
            var p = new Vector2(x, z);
            if (DistanceToRoad(p, out _) < margin) return false;
            if (RiverDistance(x, z) < 12f + margin) return false;
            if (Vector2.Distance(p, Pond) < PondRadius + 4f + margin) return false;
            foreach (var f in Fields) if (Inflate(f, margin + 4f).Contains(p)) return false;
            foreach (var r in DirtPads) if (Inflate(r, margin).Contains(p)) return false;
            foreach (var r in GravelPads) if (Inflate(r, margin).Contains(p)) return false;
            if (Inflate(Airstrip, margin + 15f).Contains(p)) return false;
            if (x > RailStartX - 10f && Mathf.Abs(z - RailZ) < 10f + margin) return false;
            return true;
        }

        public static Rect Inflate(Rect r, float m) => MinMax(r.xMin - m, r.yMin - m, r.xMax + m, r.yMax + m);
    }
}
