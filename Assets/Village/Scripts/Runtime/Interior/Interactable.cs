using UnityEngine;

namespace Village.Interior
{
    /// <summary>
    /// Объект горницы, с которым работают «навести и нажать E» (или ЛКМ): выключатель, двери, вентилятор,
    /// жалюзи, печь. Луч от камеры находит коллайдер, HouseInteractor ищет на нём Interactable и показывает
    /// подсказку «{title}: E — {ActionText}».
    /// </summary>
    public abstract class Interactable : MonoBehaviour
    {
        public string title = "предмет";

        /// <summary>Что произойдёт по E, глаголом: «открыть», «включить тёплый свет».</summary>
        public abstract string ActionText { get; }

        /// <summary>Почему сейчас нельзя (null — можно).</summary>
        public virtual string BlockedReason => null;

        public abstract void Interact();

        protected void PlayOneShot(AudioClip clip, float volume = 0.7f)
        {
            var source = GetComponent<AudioSource>();
            if (source != null && clip != null) source.PlayOneShot(clip, volume);
        }
    }
}
