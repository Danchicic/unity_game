using UnityEngine;
using UnityEngine.InputSystem;

namespace Village.Transforms
{
    /// <summary>
    /// Практика 3, скрипт Rotate: вращение вокруг осей X, Y, Z (по умолчанию клавиши X, Y, Z;
    /// с зажатым Shift — в обратную сторону).
    /// </summary>
    public sealed class Rotate : KeyboardDriven
    {
        [Tooltip("Градусы в секунду.")]
        public float degreesPerSecond = 90f;
        public Space space = Space.World;
        public Key aroundX = Key.X;
        public Key aroundY = Key.Y;
        public Key aroundZ = Key.Z;

        void Update()
        {
            if (!InputAllowed) return;
            var kb = Keyboard.current;
            var axes = new Vector3(
                aroundX != Key.None && kb[aroundX].isPressed ? 1f : 0f,
                aroundY != Key.None && kb[aroundY].isPressed ? 1f : 0f,
                aroundZ != Key.None && kb[aroundZ].isPressed ? 1f : 0f);
            if (axes == Vector3.zero) return;

            float sign = kb.shiftKey.isPressed ? -1f : 1f;
            transform.Rotate(axes * (sign * degreesPerSecond * Time.deltaTime), space);
        }
    }
}
