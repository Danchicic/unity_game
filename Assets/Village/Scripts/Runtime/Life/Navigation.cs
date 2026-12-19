using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.AI;

namespace Village.Life
{
    /// <summary>Области NavMesh и их стоимость (PRD): дорога 1, трава 2, пашня 5, грядки 10.</summary>
    public static class NavAreas
    {
        public const int Walkable = 0, NotWalkable = 1, Road = 3, Plough = 4, Garden = 5;

        public static void ApplyCosts()
        {
            NavMesh.SetAreaCost(Walkable, 2f);
            NavMesh.SetAreaCost(Road, 1f);
            NavMesh.SetAreaCost(Plough, 5f);
            NavMesh.SetAreaCost(Garden, 10f);
        }

        public static bool Snap(Vector3 point, out Vector3 snapped, float radius = 4f)
        {
            if (NavMesh.SamplePosition(point, out var hit, radius, NavMesh.AllAreas))
            {
                snapped = hit.position;
                return true;
            }
            snapped = point;
            return false;
        }
    }

    /// <summary>
    /// Движение по готовому пути NavMesh без агента: путь считается один раз (NavMesh.CalculatePath), дальше
    /// объект идёт по углам ломаной с заданной скоростью. Так живут жители вдали от камеры (лимит 40 активных
    /// агентов) и коровы — без лишней стоимости обхода препятствий.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class PathFollower
    {
        static NavMeshPath scratch;
        readonly List<Vector3> corners = new();
        int index;

        public Vector3 Destination { get; private set; }
        public bool HasPath => index < corners.Count;
        public bool Partial { get; private set; }

        public bool Plan(Vector3 from, Vector3 to, float snapRadius = 6f)
        {
            corners.Clear();
            index = 0;
            if (!NavMesh.SamplePosition(from, out var a, 4f, NavMesh.AllAreas)) return false;
            if (!NavMesh.SamplePosition(to, out var b, snapRadius, NavMesh.AllAreas)) return false;
            scratch ??= new NavMeshPath();
            if (!NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, scratch)) return false;
            if (scratch.status == NavMeshPathStatus.PathInvalid) return false;
            Partial = scratch.status == NavMeshPathStatus.PathPartial;
            corners.AddRange(scratch.corners);
            index = corners.Count > 1 ? 1 : 0;
            Destination = corners[^1];
            return true;
        }

        /// <summary>Подхватывает путь, по которому шёл NavMeshAgent (при переходе агент → без агента).</summary>
        public void Adopt(Vector3[] agentCorners, Vector3 destination)
        {
            corners.Clear();
            corners.AddRange(agentCorners);
            index = corners.Count > 1 ? 1 : 0;
            Destination = destination;
            Partial = false;
        }

        public void Clear()
        {
            corners.Clear();
            index = 0;
        }

        public float RemainingDistance(Vector3 position)
        {
            if (!HasPath) return 0f;
            float d = Flat(corners[index] - position);
            for (int i = index; i < corners.Count - 1; i++) d += Flat(corners[i + 1] - corners[i]);
            return d;
        }

        /// <summary>Сдвигает позицию на distance вдоль пути. Высота берётся с ломаной (углы лежат на NavMesh).</summary>
        public Vector3 Advance(Vector3 position, float distance, out Vector3 direction)
        {
            direction = Vector3.zero;
            while (distance > 0f && index < corners.Count)
            {
                Vector3 target = corners[index];
                Vector3 delta = target - position;
                delta.y = 0f;
                float length = delta.magnitude;
                if (length < 1e-4f) { position = target; index++; continue; }
                direction = delta / length;
                if (distance >= length)
                {
                    position = target;
                    distance -= length;
                    index++;
                }
                else
                {
                    Vector3 from = index > 0 ? corners[index - 1] : position;
                    position += direction * distance;
                    float segment = Flat(target - from);
                    float t = segment > 1e-4f ? 1f - (length - distance) / segment : 1f;
                    position.y = Mathf.Lerp(from.y, target.y, Mathf.Clamp01(t));
                    distance = 0f;
                }
            }
            return position;
        }

        static float Flat(Vector3 v) => Mathf.Sqrt(v.x * v.x + v.z * v.z);
    }
}
