using UnityEngine;

namespace Village.Construction
{
    /// <summary>
    /// Гидроцилиндр между двумя звеньями: гильза крепится в точке A, шток — в точке B. Длина цилиндра d = |B − A|
    /// меняется вместе с углом шарнира (теорема косинусов, ConstructionMath.RamLength); ступени телескопа
    /// раздвигаются равномерно: ступень k стоит на (d − ℓ)·k / (N − 1), последняя кончается ровно в B.
    /// Чисто визуальный компонент: усилие и скорость задаёт владелец-машина.
    /// </summary>
    public sealed class HydraulicRam : MonoBehaviour
    {
        public Transform anchorA;
        public Transform anchorB;
        public Transform[] stages;
        public float stageLength = 1f;

        /// <summary>Текущая длина A–B, м (для телеметрии и отладки).</summary>
        public float Length { get; private set; }

        void LateUpdate()
        {
            if (anchorA == null || anchorB == null) return;
            Vector3 a = anchorA.position, b = anchorB.position, d = b - a;
            Length = d.magnitude;
            if (Length < 1e-4f) return;
            var up = transform.parent != null ? transform.parent.up : Vector3.up;
            if (Mathf.Abs(Vector3.Dot(d / Length, up)) > 0.995f) up = transform.parent != null ? transform.parent.forward : Vector3.forward;
            transform.SetPositionAndRotation(a, Quaternion.LookRotation(d, up));
            if (stages == null || stages.Length == 0) return;
            int n = stages.Length;
            for (int k = 0; k < n; k++)
            {
                if (stages[k] == null) continue;
                float z = n > 1 ? (Length - stageLength) * k / (n - 1) : 0f;
                stages[k].localPosition = new Vector3(0f, 0f, z);
                stages[k].localRotation = Quaternion.identity;
            }
        }
    }
}
