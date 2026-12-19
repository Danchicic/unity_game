using System.Collections.Generic;
using UnityEngine;
using Village.Characters;
using Village.Core;

namespace Village.Life
{
    /// <summary>
    /// Сохранение жителей (ключ "villagers"): позиция, поворот, потребности и выбранный житель.
    /// Текущее действие и очередь при загрузке прерываются — житель встаёт свободным на сохранённом месте и
    /// через ~1 с сам выбирает, чем заняться (по потребностям и расписанию на восстановленное время).
    /// Жители находятся по имени объекта («Житель 12: Анна Петрова») — имена задаёт сборщик и они уникальны.
    /// </summary>
    public sealed partial class Population : ISaveable
    {
        [System.Serializable]
        struct VillagerState
        {
            public string name;
            public Vector3 position;
            public float yaw;
            public float[] needs;
        }

        [System.Serializable]
        sealed class State
        {
            public string selected;
            public List<VillagerState> villagers = new();
        }

        public string SaveKey => "villagers";

        void OnEnable() => SaveRegistry.Register(this);
        void OnDisable() => SaveRegistry.Unregister(this);

        public string Capture()
        {
            var state = new State { selected = Villager.Selected != null ? Villager.Selected.name : "" };
            foreach (var v in Villager.All)
                state.villagers.Add(new VillagerState
                {
                    name = v.name,
                    position = v.transform.position,
                    yaw = v.transform.eulerAngles.y,
                    needs = (float[])v.needs.Clone(),
                });
            return JsonUtility.ToJson(state);
        }

        public void Restore(string json)
        {
            var state = JsonUtility.FromJson<State>(json);
            if (state?.villagers == null) return;
            var byName = new Dictionary<string, Villager>();
            foreach (var v in Villager.All) byName[v.name] = v;
            if (VillagerController.Controlled != null) VillagerController.Controlled.Release();
            foreach (var s in state.villagers)
                if (byName.TryGetValue(s.name, out var v)) v.RestoreSaved(s.position, s.yaw, s.needs);
            Villager.Select(!string.IsNullOrEmpty(state.selected) && byName.TryGetValue(state.selected, out var sel) ? sel : null);
            lodClock = 0f;      // пересчитать ближних и уровни анимации в следующем кадре
        }
    }

    public sealed partial class Villager
    {
        /// <summary>Загрузка: прервать действие и очередь, встать на место свободным, вернуть потребности.</summary>
        internal void RestoreSaved(Vector3 position, float yaw, float[] saved)
        {
            queue.Clear();
            Finish(false);
            if (agent.enabled) agent.enabled = false;
            path.Clear();
            transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            lastPosition = stuckRef = position;
            stuckClock = 0f;
            smoothedSpeed = animBlend = 0f;
            if (saved != null)
                for (int i = 0; i < needs.Length && i < saved.Length; i++) needs[i] = Mathf.Clamp(saved[i], 0f, 100f);
            nextThink = Time.time + Random.Range(0.5f, 1.5f);
        }
    }
}
