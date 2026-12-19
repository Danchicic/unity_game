using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Процедурная анимация четвероногого из частей (тело, голова на шарнире шеи, четыре ноги на шарнирах бёдер)
    /// для животных-GameObject'ов: коровы, телята, бык, собаки, кошки. Никаких клипов: фаза шага считается от
    /// пройденного расстояния, φ = путь / длина шага · 2π, поэтому ноги переставляются ровно с той скоростью,
    /// с какой движется тело, — без «скольжения». Порядок ног при шаге (латеральная походка): ЛЗ → ЛП → ПЗ → ПП.
    /// </summary>
    public sealed class QuadrupedRig : MonoBehaviour
    {
        public enum Pose { Stand, Graze, Lie, Sit }

        [Tooltip("Визуальный корень: опускается лёжа и подпрыгивает на шагу.")]
        public Transform model;
        [Tooltip("Шарнир шеи: голова поворачивается вокруг локальной X.")]
        public Transform head;
        [Tooltip("Шарниры ног: левая передняя, правая передняя, левая задняя, правая задняя.")]
        public Transform[] legs = new Transform[4];
        public Transform tail;
        [Header("Шаг (в локальных метрах модели)")]
        public float legLength = 0.75f;
        public float stride = 1.4f;
        public float bob = 0.03f;
        [Tooltip("Сдвиг фазы ног в долях цикла: ЛП, ПП, ЛЗ, ПЗ.")]
        public Vector4 gait = new(0.25f, 0.75f, 0f, 0.5f);
        [Header("Позы")]
        public float grazePitch = 55f;
        public float lieDrop = 0.5f;
        public float sitPitch = 25f;

        float distance, walkBlend, lieBlend, grazeBlend, sitBlend;
        Quaternion[] legRest;
        Quaternion headRest, tailRest;
        Vector3 modelRest;
        bool ready;

        /// <summary>Дополнительный наклон головы (лай, мычание), градусы; вниз — плюс.</summary>
        public float HeadExtra { get; set; }

        void Init()
        {
            if (ready) return;
            ready = true;
            legRest = new Quaternion[legs.Length];
            for (int i = 0; i < legs.Length; i++) legRest[i] = legs[i] != null ? legs[i].localRotation : Quaternion.identity;
            if (head != null) headRest = head.localRotation;
            if (tail != null) tailRest = tail.localRotation;
            if (model != null) modelRest = model.localPosition;
        }

        /// <summary>
        /// Кадр анимации. travelled — сколько метров тело прошло за кадр вдоль курса (плюс дуга поворота на месте),
        /// speed — текущая скорость, visible — рисовать ли (вдали только копим путь, позу не трогаем).
        /// </summary>
        public void Step(float travelled, float speed, Pose pose, float dt, bool visible)
        {
            Init();
            float scale = Mathf.Max(0.05f, transform.lossyScale.x);
            distance += travelled / scale;                     // путь в «локальных» метрах модели
            float k = 1f - Mathf.Exp(-6f * dt);
            walkBlend = Mathf.Lerp(walkBlend, Mathf.Clamp01(Mathf.Max(speed / scale / 0.25f, travelled / scale / Mathf.Max(1e-4f, dt) / 0.25f)), k);
            lieBlend = Mathf.Lerp(lieBlend, pose == Pose.Lie ? 1f : 0f, 1f - Mathf.Exp(-2f * dt));
            sitBlend = Mathf.Lerp(sitBlend, pose == Pose.Sit ? 1f : 0f, 1f - Mathf.Exp(-4f * dt));
            grazeBlend = Mathf.Lerp(grazeBlend, pose == Pose.Graze ? 1f : 0f, 1f - Mathf.Exp(-3f * dt));
            if (!visible) return;

            // Амплитуда махового угла: за опорную половину цикла стопа отходит назад на полшага,
            // 2·L·sin A = stride / 2  ⇒  A = asin(stride / 4L).
            float amplitude = Mathf.Asin(Mathf.Min(0.9f, stride / (4f * Mathf.Max(0.01f, legLength)))) * Mathf.Rad2Deg;
            float phase = distance / stride * 2f * Mathf.PI;
            for (int i = 0; i < legs.Length && i < 4; i++)
            {
                if (legs[i] == null) continue;
                float swing = amplitude * Mathf.Sin(phase + gait[i] * 2f * Mathf.PI) * walkBlend;
                // Лёжа: передние подогнуты назад (+), задние вперёд (−); сидя подогнуты только задние.
                float tuck = i < 2 ? 85f * lieBlend : -85f * Mathf.Max(lieBlend, sitBlend);
                legs[i].localRotation = legRest[i] * Quaternion.Euler(swing * (1f - lieBlend) + tuck, 0f, 0f);
            }

            if (model != null)
            {
                // Два толчка за цикл шага: |sin φ|.
                float lift = bob * Mathf.Abs(Mathf.Sin(phase)) * walkBlend;
                model.localPosition = modelRest + Vector3.up * (lift - lieDrop * lieBlend - lieDrop * 0.35f * sitBlend);
                model.localRotation = Quaternion.Euler(-sitPitch * sitBlend, 0f, 0f);
            }
            if (head != null)
            {
                float nod = 4f * Mathf.Sin(phase * 2f) * walkBlend;
                float pitch = grazePitch * grazeBlend * (0.9f + 0.1f * Mathf.Sin(Time.time * 0.9f)) + nod + 10f * lieBlend + HeadExtra
                              + sitPitch * sitBlend;
                head.localRotation = headRest * Quaternion.Euler(pitch, 0f, 0f);
            }
            if (tail != null)
                tail.localRotation = tailRest * Quaternion.Euler(0f, 0f, 14f * Mathf.Sin(Time.time * 1.7f + transform.position.x));
        }
    }

    /// <summary>
    /// Рулёжка животного-GameObject'а «за морковкой» (pure pursuit): курс поворачивается к цели с ограниченной
    /// угловой скоростью, а движение идёт только вдоль курса — тело не скользит боком. Скорость умножается на
    /// cos(угла до цели): к цели за спиной животное сначала разворачивается почти на месте.
    /// </summary>
    public static class AnimalSteer
    {
        public static Vector3 Step(Vector3 position, ref float heading, ref float speed, Vector3 target, float wantSpeed,
            float turnRate, float accel, float dt, float turnArm, out float travelled)
        {
            Vector3 to = target - position;
            to.y = 0f;
            float dist = to.magnitude;
            float targetSpeed = wantSpeed;
            float turned = 0f;
            if (dist > 0.02f)
            {
                float want = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
                float delta = Mathf.DeltaAngle(heading, want);
                float step = Mathf.Clamp(delta, -turnRate * dt, turnRate * dt);
                heading += step;
                turned = Mathf.Abs(step) * Mathf.Deg2Rad;
                targetSpeed *= Mathf.Clamp01(Mathf.Cos(delta * Mathf.Deg2Rad));
                // Не проскакиваем цель: v ≤ d / dt.
                targetSpeed = Mathf.Min(targetSpeed, dist / Mathf.Max(dt, 1e-4f));
            }
            else targetSpeed = 0f;
            speed = Mathf.MoveTowards(speed, targetSpeed, accel * dt);
            float rad = heading * Mathf.Deg2Rad;
            var forward = new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad));
            float move = speed * dt;
            // В фазу шага идёт и дуга, которую ноги описывают при повороте на месте (угол · плечо).
            travelled = move + turned * turnArm;
            return position + forward * move;
        }
    }
}
