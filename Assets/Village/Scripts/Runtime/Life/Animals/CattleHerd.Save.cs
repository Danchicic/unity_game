using UnityEngine;
using Village.Core;

namespace Village.Life
{
    /// <summary>
    /// Сохранение стада (ключ "herd", минимально): потребности каждого животного. Положения не пишем — стадо
    /// живёт по расписанию, поэтому при загрузке оно заново расставляется «по состоянию» на восстановленный час
    /// (как на старте сцены): утром и вечером — в стойлах, днём — на лугу, ночью — в загоне.
    /// </summary>
    public sealed partial class CattleHerd : ISaveable
    {
        [System.Serializable]
        sealed class State
        {
            public float[] needs;       // по 4 на животное подряд (сытость, вода, отдых, дойка)
        }

        public string SaveKey => "herd";

        void OnEnable() => SaveRegistry.Register(this);
        void OnDisable() => SaveRegistry.Unregister(this);

        public string Capture()
        {
            var state = new State { needs = new float[(all?.Length ?? 0) * 4] };
            for (int i = 0; i < (all?.Length ?? 0); i++)
                for (int k = 0; k < 4; k++) state.needs[i * 4 + k] = all[i].needs[k];
            return JsonUtility.ToJson(state);
        }

        public void Restore(string json)
        {
            if (all == null) return;
            var state = JsonUtility.FromJson<State>(json);
            foreach (var c in all)
            {
                c.StopRoute();
                FreeSlot(c);
                c.speed = 0f;
                c.resting = false;
            }
            for (int i = 0; i < slotOwner.Length; i++) slotOwner[i] = null;
            departedLogged = returnLogged = false;
            SpawnByState();
            if (state?.needs != null)
                for (int i = 0; i < all.Length && i * 4 + 3 < state.needs.Length; i++)
                    for (int k = 0; k < 4; k++) all[i].needs[k] = Mathf.Clamp(state.needs[i * 4 + k], 0f, 100f);
        }
    }
}
