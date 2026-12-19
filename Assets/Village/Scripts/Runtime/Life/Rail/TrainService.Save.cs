using UnityEngine;
using Village.Core;

namespace Village.Life
{
    /// <summary>
    /// Сохранение поезда (ключ "train", минимально): в какой день он уже приходил. Поезд в пути не сохраняется —
    /// при загрузке состав (если есть) тихо убирается, переезд открывается; если загружено время прибытия
    /// и поезд в этот день ещё не был — он придёт по расписанию.
    /// </summary>
    public sealed partial class TrainService : ISaveable
    {
        [System.Serializable]
        struct SaveState
        {
            public int lastArrivalDay;
        }

        public string SaveKey => "train";

        void OnEnable() => SaveRegistry.Register(this);
        void OnDisable() => SaveRegistry.Unregister(this);

        public string Capture() => JsonUtility.ToJson(new SaveState { lastArrivalDay = lastArrivalDay });

        public void Restore(string json)
        {
            var s = JsonUtility.FromJson<SaveState>(json);
            if (Active) Dismiss();
            lastArrivalDay = s.lastArrivalDay;
        }

        /// <summary>Убрать состав без записи в журнал (загрузка сохранения).</summary>
        void Dismiss()
        {
            if (crossingHeld && crossing != null) crossing.Open();
            crossingHeld = false;
            if (threat != null) Threats.Unregister(threat);
            threat = null;
            if (loader != null) loader.Stop();
            Destroy(root);
            root = null;
            units = null;
            dyn = null;
            state = State.None;
        }
    }
}
