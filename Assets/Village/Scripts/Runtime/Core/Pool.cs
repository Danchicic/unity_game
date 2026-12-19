using System.Collections.Generic;
using UnityEngine;

namespace Village.Core
{
    /// <summary>
    /// Пул объектов (практика 6–7): частые короткоживущие предметы — зёрна, яйца, звуки сцепок — не создаются
    /// и не уничтожаются в игровом цикле, а берутся из стека и возвращаются в него.
    /// </summary>
    public sealed class Pool<T> where T : Component
    {
        readonly Stack<T> free = new();
        readonly T prefab;
        readonly Transform parent;

        public int CountAll { get; private set; }
        public int CountActive => CountAll - free.Count;

        public Pool(T prefab, Transform parent, int prewarm)
        {
            this.prefab = prefab;
            this.parent = parent;
            for (int i = 0; i < prewarm; i++) free.Push(Create());
        }

        T Create()
        {
            var item = Object.Instantiate(prefab, parent);
            item.gameObject.SetActive(false);
            CountAll++;
            return item;
        }

        public T Get(Vector3 position, Quaternion rotation)
        {
            var item = free.Count > 0 ? free.Pop() : Create();
            item.transform.SetPositionAndRotation(position, rotation);
            item.gameObject.SetActive(true);
            return item;
        }

        public void Release(T item)
        {
            if (item == null || !item.gameObject.activeSelf) return;
            item.gameObject.SetActive(false);
            free.Push(item);
        }
    }
}
