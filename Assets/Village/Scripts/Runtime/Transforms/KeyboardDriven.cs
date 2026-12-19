using UnityEngine;
using UnityEngine.InputSystem;

namespace Village.Transforms
{
    /// <summary>Общая часть скриптов Move / Scale / Rotate: чтение клавиатуры и правило «только для выбранного».</summary>
    public abstract class KeyboardDriven : MonoBehaviour
    {
        [Tooltip("Реагировать на клавиши только когда объект выбран (нужно, если у нескольких объектов одинаковые клавиши).")]
        public bool onlyWhenSelected;

        SelectableObject selectable;

        protected virtual void Awake() => selectable = GetComponent<SelectableObject>();

        protected bool InputAllowed
        {
            get
            {
                if (Keyboard.current == null) return false;
                if (!onlyWhenSelected) return true;
                return selectable != null && selectable.IsSelected;
            }
        }

        protected static float Axis(Key positive, Key negative)
        {
            var kb = Keyboard.current;
            float value = 0f;
            if (positive != Key.None && kb[positive].isPressed) value += 1f;
            if (negative != Key.None && kb[negative].isPressed) value -= 1f;
            return value;
        }
    }
}
