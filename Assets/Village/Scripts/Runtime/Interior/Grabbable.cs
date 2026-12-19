using UnityEngine;

namespace Village.Interior
{
    /// <summary>
    /// Физический предмет или мебель горницы: Rigidbody с массой и физматериалом. Лёгкое (≤ <see cref="MaxLiftMass"/>)
    /// берут в руки (F), тяжёлое тянут по полу (F), шкафы тяжелее <see cref="MaxDragMass"/> — только толкают.
    /// Если предмет лежит в шкафу (<see cref="container"/>), взять его можно лишь при открытой дверце.
    /// <see cref="sail"/> — «парусность» S (м²) для силы ветра вентилятора F = k·ω²·(1 − d/R)·cos θ·S.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public sealed class Grabbable : MonoBehaviour
    {
        public const float MaxLiftMass = 12f;
        public const float MaxDragMass = 80f;

        [Tooltip("Стабильный ключ для сохранений.")]
        public string id;
        public string title = "предмет";
        [Tooltip("Парусность S, м²: бумага — много, банка — мало.")]
        public float sail = 0.005f;
        [Tooltip("Шкаф, в котором предмет лежит изначально (null — снаружи).")]
        public Cabinet container;

        [System.NonSerialized] Rigidbody body;
        public Rigidbody Body => body != null ? body : body = GetComponent<Rigidbody>();

        public bool Liftable => Body.mass <= MaxLiftMass;
        public bool Draggable => Body.mass <= MaxDragMass;

        /// <summary>
        /// Предмет «в шкафу», пока его центр внутри объёма корпуса; закрытая дверца не даёт взять.
        /// </summary>
        public string BlockedReason
        {
            get
            {
                if (container == null || container.IsOpen || !container.Holds(Body.worldCenterOfMass)) return null;
                return "Сначала откройте " + container.title;
            }
        }
    }
}
