using UnityEngine;

namespace Village.Construction
{
    /// <summary>
    /// Поддон кирпича — отдельное твёрдое тело (Box Collider, спит, пока его не тронули). Кран цепляет его стропами
    /// за четыре верхних угла; точка крюка — над центром на высоте строп, поэтому груз висит ровно (центр масс ниже
    /// точки подвеса — устойчивое равновесие маятника).
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public sealed class BrickPallet : MonoBehaviour
    {
        [Tooltip("Высота верха штабеля от низа поддона, м.")]
        public float topY = 1.04f;
        [Tooltip("Высота строп над штабелем (точка крюка), м.")]
        public float slingHeight = 1.4f;
        public Transform[] slingPoints;

        public Rigidbody Body
        {
            get
            {
                if (body == null) body = GetComponent<Rigidbody>();
                return body;
            }
        }

        [System.NonSerialized] Rigidbody body;
        /// <summary>Висит на крюке.</summary>
        public bool Hooked { get; set; }
        /// <summary>Стоит на фундаменте (считает ConstructionSite).</summary>
        public bool OnFoundation { get; set; }

        /// <summary>Точка подвеса в локальных координатах поддона.</summary>
        public Vector3 LocalHookPoint => new(0f, topY + slingHeight, 0f);
        public Vector3 HookPoint => transform.TransformPoint(LocalHookPoint);
    }
}
