using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Village.Core
{
    /// <summary>
    /// Панели IMGUI регистрируют свои прямоугольники каждый кадр; клик мыши над ними не уходит в мир
    /// (не выбирает объект и не отправляет жителя в точку).
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class UiInput
    {
        static readonly List<Rect> current = new(), previous = new();
        static int frame = -1;

        /// <summary>Вызывать из OnGUI: прямоугольник в координатах GUI (начало — левый верхний угол).</summary>
        public static void Block(Rect guiRect)
        {
            Swap();
            current.Add(guiRect);
        }

        public static bool PointerOverUi()
        {
            Swap();
            var mouse = Mouse.current;
            if (mouse == null) return false;
            Vector2 p = mouse.position.ReadValue();
            p.y = Screen.height - p.y;
            foreach (var r in previous) if (r.Contains(p)) return true;
            foreach (var r in current) if (r.Contains(p)) return true;
            return false;
        }

        static void Swap()
        {
            if (frame == Time.frameCount) return;
            frame = Time.frameCount;
            previous.Clear();
            previous.AddRange(current);
            current.Clear();
        }
    }
}
