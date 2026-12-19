using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Village.Life
{
    /// <summary>
    /// «Умный объект» как в Sims: сообщает, какие действия на нём можно выполнить и какие потребности они
    /// закрывают (каталог по виду объекта), и держит слоты — точки, куда встают жители.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class SmartObject : MonoBehaviour
    {
        public static readonly List<SmartObject> All = new();

        public SmartKind kind;
        public string title = "Объект";
        [Tooltip("Номер двора-владельца; −1 — общественный объект.")]
        public int ownerYard = -1;
        [Tooltip("Точки для жителей в локальных координатах.")]
        public Vector3[] slots = { new(0f, 0f, -1.2f) };

        // Только рантайм: без NonSerialized перезагрузка домена при входе в Play Mode восстанавливает
        // приватный массив как пустой (длина 0), и ни один слот нельзя занять.
        [System.NonSerialized] Villager[] occupants;

        public ActionDef[] Actions => ActionCatalog.For(kind);
        public int SlotCount => Mathf.Max(1, slots.Length);

        void OnEnable()
        {
            if (occupants == null || occupants.Length != SlotCount) occupants = new Villager[SlotCount];
            All.Add(this);
        }

        void OnDisable() => All.Remove(this);

        public bool HasFreeSlot()
        {
            if (occupants == null || occupants.Length != SlotCount) occupants = new Villager[SlotCount];
            foreach (var o in occupants) if (o == null) return true;
            return false;
        }

        public int Occupants
        {
            get
            {
                int n = 0;
                if (occupants != null) foreach (var o in occupants) if (o != null) n++;
                return n;
            }
        }

        public int Reserve(Villager v)
        {
            if (occupants == null || occupants.Length != SlotCount) occupants = new Villager[SlotCount];
            for (int i = 0; i < occupants.Length; i++) if (occupants[i] == v) return i;
            for (int i = 0; i < occupants.Length; i++)
                if (occupants[i] == null) { occupants[i] = v; return i; }
            return -1;
        }

        public void Release(Villager v)
        {
            if (occupants == null) return;
            for (int i = 0; i < occupants.Length; i++) if (occupants[i] == v) occupants[i] = null;
        }

        public Vector3 SlotPosition(int slot) =>
            slots.Length == 0 ? transform.position : transform.TransformPoint(slots[Mathf.Clamp(slot, 0, slots.Length - 1)]);

        /// <summary>Куда смотреть, стоя в слоте: на центр объекта.</summary>
        public Vector3 LookPoint => transform.position;
    }
}
