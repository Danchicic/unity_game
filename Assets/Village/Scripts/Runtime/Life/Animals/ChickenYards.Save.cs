using UnityEngine;
using Village.Core;

namespace Village.Life
{
    /// <summary>
    /// Сохранение кур (ключ "chickens", минимально): сколько яиц лежит в гнезде каждого двора. Куры сами
    /// разойдутся по расписанию (ночью — в курятник), рассыпанное зерно не сохраняется.
    /// </summary>
    public sealed partial class ChickenYards : ISaveable
    {
        [System.Serializable]
        sealed class State
        {
            public int[] eggs;          // по группе (двору)
        }

        public string SaveKey => "chickens";

        protected override void OnEnable()
        {
            base.OnEnable();
            SaveRegistry.Register(this);
        }

        protected override void OnDisable()
        {
            SaveRegistry.Unregister(this);
            base.OnDisable();
        }

        public string Capture()
        {
            var state = new State { eggs = new int[eggs?.Length ?? 0] };
            for (int g = 0; g < state.eggs.Length; g++) state.eggs[g] = eggs[g].Count;
            return JsonUtility.ToJson(state);
        }

        public void Restore(string json)
        {
            if (eggs == null) return;
            var state = JsonUtility.FromJson<State>(json);
            for (int g = 0; g < eggs.Length; g++)
            {
                foreach (var e in eggs[g]) eggPool?.Release(e);
                eggs[g].Clear();
                int n = state?.eggs != null && g < state.eggs.Length ? state.eggs[g] : 0;
                for (int k = 0; k < n; k++) LayEgg(g);
            }
        }
    }
}
