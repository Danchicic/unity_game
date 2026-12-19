using UnityEngine;

namespace Village.Interior
{
    /// <summary>
    /// Шкаф или буфет: корпус (Rigidbody, коллайдеры стенок и полок) и дверцы на HingeJoint.
    /// Закрытая дверца — физический барьер (её коллайдер перекрывает проём), а Grabbable дополнительно
    /// проверяет <see cref="IsOpen"/> и показывает «Сначала откройте …».
    /// </summary>
    public sealed class Cabinet : MonoBehaviour
    {
        [Tooltip("В винительном падеже: «шкаф», «буфет».")]
        public string title = "шкаф";
        public HingedDoor[] doors;
        [Tooltip("Корпус — его BoxCollider-объём считается «внутри шкафа».")]
        public Transform body;
        public Vector3 innerCenter;
        public Vector3 innerSize = Vector3.one;

        public bool IsOpen
        {
            get
            {
                if (doors == null) return true;
                foreach (var d in doors) if (d != null && d.IsOpen) return true;
                return false;
            }
        }

        /// <summary>Точка внутри объёма корпуса (в локальных осях корпуса).</summary>
        public bool Holds(Vector3 world)
        {
            if (body == null) return false;
            Vector3 p = body.InverseTransformPoint(world) - innerCenter;
            Vector3 h = innerSize * 0.5f;
            return Mathf.Abs(p.x) <= h.x && Mathf.Abs(p.y) <= h.y && Mathf.Abs(p.z) <= h.z;
        }
    }
}
