using UnityEngine;
using UnityEngine.AI;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Вырез в NavMesh под технику и грузы, построенные после запекания (стройка, орудия, прицеп):
    /// NavMeshObstacle-коробка по коллайдерам объекта (в его локальных осях) + запас pad.
    /// carveOnlyStationary: режет, пока объект стоит ≥ 1 с (стоянка, работа на месте), и не пересчитывает
    /// NavMesh каждый кадр в движении — жители обходят стоящую машину, а едущая сама тормозит перед ними.
    /// </summary>
    public static class NavCarve
    {
        public static NavMeshObstacle Add(GameObject go, float pad = 0.4f)
        {
            var t = go.transform;
            bool any = false;
            var b = new Bounds();
            foreach (var c in go.GetComponentsInChildren<Collider>(true))
            {
                if (c.isTrigger || c is WheelCollider) continue;
                // Восемь углов мирового AABB коллайдера → в локальные оси корня.
                var w = c.bounds;
                for (int k = 0; k < 8; k++)
                {
                    var corner = new Vector3((k & 1) == 0 ? w.min.x : w.max.x, (k & 2) == 0 ? w.min.y : w.max.y, (k & 4) == 0 ? w.min.z : w.max.z);
                    var local = t.InverseTransformPoint(corner);
                    if (!any) { b = new Bounds(local, Vector3.zero); any = true; }
                    else b.Encapsulate(local);
                }
            }
            if (!any) return null;
            var o = go.GetComponent<NavMeshObstacle>();
            if (o == null) o = go.AddComponent<NavMeshObstacle>();
            o.shape = NavMeshObstacleShape.Box;
            o.center = b.center;
            o.size = new Vector3(b.size.x + 2f * pad, Mathf.Max(b.size.y, 1f), b.size.z + 2f * pad);
            o.carving = true;
            o.carveOnlyStationary = true;
            o.carvingMoveThreshold = 0.3f;
            o.carvingTimeToStationary = 1f;
            return o;
        }
    }
}
