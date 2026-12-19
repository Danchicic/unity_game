using UnityEngine;

namespace Village.Construction
{
    /// <summary>
    /// Учебная математика строительной техники (практика 12–16). Всё — чистые функции без состояния,
    /// поэтому их можно проверить отдельно от сцены.
    /// </summary>
    public static class ConstructionMath
    {
        public const float G = 9.81f;

        /// <summary>
        /// Обратная задача кинематики (ОЗК) двухзвенника «стрела–рукоять» в вертикальной плоскости стрелы.
        /// Дано: точка p (вперёд r, вверх y) относительно шарнира стрелы, длины звеньев l₁, l₂.
        /// Треугольник «шарнир стрелы – шарнир рукояти – p» задан тремя сторонами l₁, l₂, d = |p|, углы — по теореме
        /// косинусов: cos γ = (l₁² + l₂² − d²) / (2 l₁ l₂) — угол в «локте»; cos β = (l₁² + d² − l₂²) / (2 l₁ d) — угол
        /// между стрелой и направлением на p. Конфигурация «локоть вверх» (как у экскаватора):
        /// θ₁ = atan2(y, r) + β — угол стрелы к горизонту, θ₂ = −(π − γ) — угол рукояти относительно стрелы.
        /// Если точка вне кольца |l₁ − l₂| ≤ d ≤ l₁ + l₂, d прижимается к границе (рука тянется насколько может), результат false.
        /// </summary>
        public static bool TwoLinkIK(Vector2 p, float l1, float l2, out float theta1, out float theta2)
        {
            float d = p.magnitude;
            bool reachable = true;
            float dMax = l1 + l2 - 1e-3f, dMin = Mathf.Abs(l1 - l2) + 1e-3f;
            if (d > dMax) { d = dMax; reachable = false; }
            else if (d < dMin) { d = dMin; reachable = false; }
            float cosGamma = (l1 * l1 + l2 * l2 - d * d) / (2f * l1 * l2);
            float cosBeta = (l1 * l1 + d * d - l2 * l2) / (2f * l1 * d);
            float gamma = Mathf.Acos(Mathf.Clamp(cosGamma, -1f, 1f));
            float beta = Mathf.Acos(Mathf.Clamp(cosBeta, -1f, 1f));
            theta1 = Mathf.Atan2(p.y, p.x) + beta;
            theta2 = -(Mathf.PI - gamma);
            return reachable;
        }

        /// <summary>Прямая задача: конец рукояти = l₁(cos θ₁, sin θ₁) + l₂(cos(θ₁+θ₂), sin(θ₁+θ₂)).</summary>
        public static Vector2 TwoLinkFK(float theta1, float theta2, float l1, float l2) =>
            new(l1 * Mathf.Cos(theta1) + l2 * Mathf.Cos(theta1 + theta2),
                l1 * Mathf.Sin(theta1) + l2 * Mathf.Sin(theta1 + theta2));

        /// <summary>
        /// Танковая (дифференциальная) схема: скорости гусениц v_L, v_R при колее B дают
        /// v = (v_L + v_R) / 2 — скорость центра, ω = (v_L − v_R) / B — угловая скорость рыскания, рад/с
        /// (знак как у угла рыскания Unity: левая гусеница быстрее — поворот направо, по часовой сверху).
        /// </summary>
        public static void TankForward(float vL, float vR, float gauge, out float v, out float omega)
        {
            v = 0.5f * (vL + vR);
            omega = (vL - vR) / gauge;
        }

        /// <summary>Обратно: v_L = v + ωB/2, v_R = v − ωB/2; если гусеница быстрее v_max, обе масштабируются (поворот сохраняется).</summary>
        public static void TankInverse(float v, float omega, float gauge, float vMax, out float vL, out float vR)
        {
            vL = v + omega * gauge * 0.5f;
            vR = v - omega * gauge * 0.5f;
            float m = Mathf.Max(Mathf.Abs(vL), Mathf.Abs(vR));
            if (m > vMax && m > 1e-4f)
            {
                vL *= vMax / m;
                vR *= vMax / m;
            }
        }

        /// <summary>Период малых колебаний груза на канате (математический маятник): T = 2π√(l/g).</summary>
        public static float PendulumPeriod(float length) => 2f * Mathf.PI * Mathf.Sqrt(Mathf.Max(0.01f, length) / G);

        /// <summary>
        /// Гашение раскачивания переносом точки подвеса: горизонтальное ускорение груза ẍ = (g/l)(x_п − x). Если вести
        /// оголовок в x_п = x_цели − c·ẋ, то ẍ + (g/l)c·ẋ + (g/l)(x − x_цели) = 0 — затухающий осциллятор с ω₀ = √(g/l)
        /// и коэффициентом затухания ζ = c·ω₀ / 2, отсюда c = 2ζ·√(l/g).
        /// </summary>
        public static float SwayDampingGain(float ropeLength, float zeta) => 2f * zeta * Mathf.Sqrt(Mathf.Max(0.01f, ropeLength) / G);

        /// <summary>
        /// Стрела крана: чтобы оголовок оказался на вылете R и высоте H над шарниром стрелы, нужна длина L = √(R² + H²)
        /// и угол подъёма α = atan2(H, R). Если L не помещается в [lMin, lMax], длина прижимается, а угол берётся так,
        /// чтобы сохранить вылет: R = L cos α ⇒ α = arccos(R / L) (оголовок окажется ниже или выше заданного).
        /// </summary>
        public static void BoomForReach(float reach, float height, float lMin, float lMax, out float length, out float angleDeg)
        {
            length = Mathf.Sqrt(reach * reach + height * height);
            if (length >= lMin && length <= lMax)
            {
                angleDeg = Mathf.Atan2(height, reach) * Mathf.Rad2Deg;
                return;
            }
            length = Mathf.Clamp(length, lMin, lMax);
            angleDeg = Mathf.Acos(Mathf.Clamp(reach / length, -1f, 1f)) * Mathf.Rad2Deg;
        }

        /// <summary>Длина гидроцилиндра между точками на двух звеньях с углом φ между ними (теорема косинусов): L² = a² + b² − 2ab·cos φ.</summary>
        public static float RamLength(float a, float b, float angleRad) =>
            Mathf.Sqrt(Mathf.Max(0f, a * a + b * b - 2f * a * b * Mathf.Cos(angleRad)));

        /// <summary>
        /// Точка контура гусеницы («стадион» в плоскости YZ: две прямые ветви и две полуокружности радиуса r вокруг осей
        /// ленивца и звёздочки). Длина контура P = 2(z_пер − z_зад) + 2πr; параметр s ∈ [0, P) отсчитывается от заднего
        /// конца верхней ветви по ходу ленты. Возвращает позицию (y, z), касательную и наружную нормаль.
        /// </summary>
        public static void TrackLoop(float s, float frontZ, float rearZ, float axleY, float radius,
            out Vector2 position, out Vector2 tangent, out Vector2 normal)
        {
            float straight = frontZ - rearZ, arc = Mathf.PI * radius;
            float perimeter = 2f * straight + 2f * arc;
            s = Mathf.Repeat(s, perimeter);
            if (s < straight)                                       // верхняя ветвь: назад → вперёд
            {
                position = new Vector2(axleY + radius, rearZ + s);
                tangent = new Vector2(0f, 1f);
                normal = new Vector2(1f, 0f);
                return;
            }
            s -= straight;
            if (s < arc)                                            // передняя полуокружность: сверху вниз
            {
                float psi = s / radius;
                normal = new Vector2(Mathf.Cos(psi), Mathf.Sin(psi));
                position = new Vector2(axleY, frontZ) + normal * radius;
                tangent = new Vector2(-Mathf.Sin(psi), Mathf.Cos(psi));
                return;
            }
            s -= arc;
            if (s < straight)                                       // нижняя ветвь лежит на земле: вперёд → назад
            {
                position = new Vector2(axleY - radius, frontZ - s);
                tangent = new Vector2(0f, -1f);
                normal = new Vector2(-1f, 0f);
                return;
            }
            s -= straight;
            {
                float psi = Mathf.PI + s / radius;                  // задняя полуокружность: снизу вверх
                normal = new Vector2(Mathf.Cos(psi), Mathf.Sin(psi));
                position = new Vector2(axleY, rearZ) + normal * radius;
                tangent = new Vector2(-Mathf.Sin(psi), Mathf.Cos(psi));
            }
        }

        /// <summary>Конус с углом естественного откоса φ: V = π r² h / 3, h = r tg φ ⇒ r = ∛(3V / (π tg φ)).</summary>
        public static float ConeRadius(float volume, float reposeDeg) =>
            Mathf.Pow(3f * Mathf.Max(0f, volume) / (Mathf.PI * Mathf.Tan(reposeDeg * Mathf.Deg2Rad)), 1f / 3f);

        /// <summary>Центр масс двух тел: c = (m₁c₁ + m₂c₂) / (m₁ + m₂) — кузов с грузом смещает центр масс самосвала.</summary>
        public static Vector3 CombinedCenter(float m1, Vector3 c1, float m2, Vector3 c2) =>
            m1 + m2 > 1e-4f ? (m1 * c1 + m2 * c2) / (m1 + m2) : c1;
    }
}
