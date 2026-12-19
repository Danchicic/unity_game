using UnityEngine;
using UnityEngine.InputSystem;

namespace Village.Transforms
{
    /// <summary>
    /// Практика 3, скрипт Scale: масштаб отдельно по осям X, Y, Z.
    /// По умолчанию 1/2 — X больше/меньше, 3/4 — Y, 5/6 — Z.
    /// </summary>
    public sealed class Scale : KeyboardDriven
    {
        [Tooltip("Изменение масштаба в единицах в секунду.")]
        [Min(0f)] public float speed = 1f;
        public float minScale = 0.1f;
        public float maxScale = 10f;

        public Key growX = Key.Digit1, shrinkX = Key.Digit2;
        public Key growY = Key.Digit3, shrinkY = Key.Digit4;
        public Key growZ = Key.Digit5, shrinkZ = Key.Digit6;

        void Update()
        {
            if (!InputAllowed) return;
            var delta = new Vector3(Axis(growX, shrinkX), Axis(growY, shrinkY), Axis(growZ, shrinkZ));
            if (delta == Vector3.zero) return;

            Vector3 scale = transform.localScale + delta * (speed * Time.deltaTime);
            scale.x = Mathf.Clamp(scale.x, minScale, maxScale);
            scale.y = Mathf.Clamp(scale.y, minScale, maxScale);
            scale.z = Mathf.Clamp(scale.z, minScale, maxScale);
            transform.localScale = scale;
        }
    }
}
