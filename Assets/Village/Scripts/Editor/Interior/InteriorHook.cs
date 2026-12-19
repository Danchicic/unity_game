using System.Linq;
using UnityEngine;
using Village.Characters;
using Village.EditorTools.Interior;
using Village.Interior;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Портал в горницу у дома игрока (двор 10, индекс 9): резная рама на входной двери поверх крыльца
    /// (дверь — на стороне +X дома, z = d/2 − 1,4), невидимый пандус на крыльцо (0,7 м — выше шага
    /// CharacterController 0,35 м) и InteriorLink, который догружает 02_House и связывает порталы.
    /// </summary>
    public static partial class InteriorHook
    {
        public static void Build(LifeContext ctx)
        {
            InteriorFactory.Begin();
            var yard = ctx.yards.First(y => y.isPlayer);
            var yardGo = ctx.statics.transform.Find($"Дворы/Двор {yard.index + 1} (двор игрока)");
            Transform house = null;
            if (yardGo != null)
                foreach (Transform child in yardGo)
                    if (child.name.StartsWith("House_")) { house = child; break; }
            if (house == null)
            {
                Debug.LogWarning("[Interior] Дом игрока не найден — портал в горницу не построен");
                return;
            }

            // Размеры дома — из его основного BoxCollider (w × eave × d), как в BuildingFactory.HousePrefab.
            var box = house.GetComponent<BoxCollider>();
            float w = box.size.x, d = box.size.z;
            const float porchTop = 0.5f + 0.2f;            // фундамент + настил крыльца
            float doorZ = d * 0.5f - 1.4f;

            var group = ctx.Group("Портал в горницу");
            var portal = InteriorFactory.Portal("Портал в горницу", group, 0.95f, 1.85f, "Village");
            portal.transform.SetPositionAndRotation(
                house.TransformPoint(new Vector3(w * 0.5f + 0.05f, porchTop, doorZ)),
                house.rotation * Quaternion.LookRotation(Vector3.right));
            portal.renderDistance = 45f;

            // Пандус от края крыльца к земле: наклон α = atan(0,7 / 0,95) ≈ 36° < slopeLimit 50°.
            const float run = 0.95f;
            float length = Mathf.Sqrt(run * run + porchTop * porchTop);
            float angle = Mathf.Atan2(porchTop, run) * Mathf.Rad2Deg;
            var rot = Quaternion.Euler(0f, 0f, -angle);
            Vector3 top = new(w * 0.5f + 1.7f, porchTop, doorZ), bottom = new(w * 0.5f + 1.7f + run, 0f, doorZ);
            Vector3 center = (top + bottom) * 0.5f - rot * Vector3.up * 0.05f;
            var ramp = new GameObject("Пандус крыльца (коллайдер)");
            ramp.transform.SetParent(group, false);
            ramp.transform.SetPositionAndRotation(house.TransformPoint(center), house.rotation * rot);
            ramp.AddComponent<BoxCollider>().size = new Vector3(length + 0.1f, 0.1f, 1.5f);

            var link = group.gameObject.AddComponent<InteriorLink>();
            link.portal = portal;
            link.defaultVillager = ctx.playerVillager != null ? ctx.playerVillager.GetComponent<VillagerController>() : null;
        }
    }
}
