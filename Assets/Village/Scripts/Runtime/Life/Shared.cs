using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// Кого боятся животные: едущая техника, низко летящий Ан-2, бегущий человек. Источник регистрирует себя
    /// с радиусом (0 — сейчас не страшен), животные читают список.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class Threats
    {
        public sealed class Source
        {
            public Transform transform;
            public float radius;
        }

        static readonly List<Source> sources = new();
        public static IReadOnlyList<Source> All => sources;

        public static Source Register(Transform t, float radius)
        {
            var s = new Source { transform = t, radius = radius };
            sources.Add(s);
            return s;
        }

        public static void Unregister(Source s) => sources.Remove(s);

        /// <summary>Ближайшая угроза, в радиус которой попадает точка; false — бояться нечего.</summary>
        public static bool Nearest(Vector3 p, out Vector3 from, out float strength)
        {
            from = default;
            strength = 0f;
            foreach (var s in sources)
            {
                if (s.transform == null || s.radius <= 0f) continue;
                Vector3 d = p - s.transform.position;
                d.y = 0f;
                float k = 1f - d.magnitude / s.radius;
                if (k > strength) { strength = k; from = s.transform.position; }
            }
            return strength > 0f;
        }
    }

    /// <summary>Состояние железнодорожного переезда: пишет поезд/переезд, читают машины и жители.</summary>
    [AutoStaticsCleanup]
    public static partial class RailCrossing
    {
        public static bool Closed;
        public static Vector3 Position;
        /// <summary>Полуширина зоны, в которую нельзя въезжать при закрытом переезде (вдоль дороги), м.</summary>
        public static float HoldDistance = 14f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetValues() => Closed = false;
    }

    /// <summary>Приказы игрока системам, которые живут в разных модулях (HUD → Ан-2 и т. п.).</summary>
    [AutoStaticsCleanup]
    public static partial class LifeOrders
    {
        public static event System.Action An2Requested;
        public static void RequestAn2() => An2Requested?.Invoke();
        /// <summary>Есть ли подписчик (самолёт на месте и готов принять приказ).</summary>
        public static bool An2Available => An2Requested != null;
    }

    /// <summary>
    /// Мост «цифровой двойник ↔ сцена» для команд, исполняемых техникой: двойник (облако/панель) присылает
    /// маршрут в мировых координатах, подписчик-владелец машины его исполняет. Возвращает false, если машины
    /// с таким id нет (никто не взял команду).
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class TwinBridge
    {
        public delegate bool RouteHandler(string vehicleId, Vector3[] worldPoints, string task);
        static readonly List<RouteHandler> handlers = new();

        public static void Subscribe(RouteHandler h) { if (!handlers.Contains(h)) handlers.Add(h); }
        public static void Unsubscribe(RouteHandler h) => handlers.Remove(h);

        /// <summary>task — что делать на маршруте: "drive", "plough", "sow", "harvest" и т. п.</summary>
        public static bool RequestRoute(string vehicleId, Vector3[] worldPoints, string task = "drive")
        {
            foreach (var h in handlers) if (h(vehicleId, worldPoints, task)) return true;
            return false;
        }

        /// <summary>Id машин, которые сейчас принимают маршруты (для панели).</summary>
        public static readonly List<string> Vehicles = new();
    }
}
