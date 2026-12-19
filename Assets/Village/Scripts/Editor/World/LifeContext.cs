using System.Collections.Generic;
using UnityEngine;
using L = Village.EditorTools.World.VillageLayout;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Что знают сборщики этапа «Жизнь» о собранной деревне. VillageBuilder.Build создаёт контекст после
    /// статики и игрока и по очереди вызывает: NavMeshBaker → PeopleBuilder → AnimalBuilder → RailBuilder → RoadAirBuilder.
    /// </summary>
    public sealed class LifeContext
    {
        public Terrain terrain;
        public List<L.Yard> yards;
        public GameObject statics;      // «Деревня (статика)»
        public GameObject dynamics;     // «Физические объекты»
        public GameObject life;         // «Жизнь» — корень для всего живого и движущегося (новое в этапе 3)
        public GameObject controls;     // «Управление» (VillageControls, оверлеи)
        public GameObject playerVillager;
        public Camera camera;
        public GameObject villagerPrefab;

        public float Height(Vector2 local) => terrain.SampleHeight(L.ToWorld(local));
        public Vector3 World(Vector2 local, float lift = 0f) => L.ToWorld(local, Height(local) + lift);

        public Transform Group(string name)
        {
            var t = life.transform.Find(name);
            if (t != null) return t;
            var go = new GameObject(name);
            go.transform.SetParent(life.transform, false);
            return go.transform;
        }
    }
}
