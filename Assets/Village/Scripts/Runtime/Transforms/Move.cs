using UnityEngine;
using UnityEngine.InputSystem;

namespace Village.Transforms
{
    /// <summary>
    /// Практика 3, скрипт Move: перемещение объекта клавишами. Скорость умножается на Time.deltaTime,
    /// поэтому не зависит от FPS. Любую клавишу можно отключить значением None.
    /// </summary>
    public sealed class Move : KeyboardDriven
    {
        [Min(0f)] public float speed = 3f;

        [Header("По земле (X/Z)")]
        public Key forward = Key.W;
        public Key back = Key.S;
        public Key left = Key.A;
        public Key right = Key.D;

        [Header("По вертикали (Y)")]
        public Key up = Key.PageUp;
        public Key down = Key.PageDown;

        [Tooltip("Ограничение высоты, чтобы объект не уходил под землю.")]
        public float minY = 0.05f;

        void Update()
        {
            if (!InputAllowed) return;
            var direction = new Vector3(Axis(right, left), Axis(up, down), Axis(forward, back));
            if (direction == Vector3.zero) return;

            Vector3 position = transform.position + Vector3.ClampMagnitude(direction, 1f) * (speed * Time.deltaTime);
            position.y = Mathf.Max(position.y, minY);
            transform.position = position;
        }

        public void SetKeys(Key forward, Key back, Key left, Key right, Key up = Key.None, Key down = Key.None)
        {
            this.forward = forward; this.back = back; this.left = left; this.right = right; this.up = up; this.down = down;
        }
    }
}
