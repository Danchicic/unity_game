using System.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.Characters;
using Village.Core;

namespace Village.Interior
{
    /// <summary>
    /// Корень сцены 02_House (горница + сени). Два режима:
    /// • аддитивно из деревни (есть <see cref="InteriorLink.Active"/>): собственный «автономный» набор
    ///   (камера, солнце, житель) удаляется, портал сеней связывается с порталом на крыльце;
    /// • сцена открыта отдельно: включается автономный набор, портал сеней смотрит во двор-макет,
    ///   шаг в него загружает деревню и ставит жителя на крыльцо.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class HouseRoom : MonoBehaviour
    {
        /// <summary>Где собрана горница: за краем карты деревни (0…1536 по x/z), чтобы не пересекаться с ней.</summary>
        public static readonly Vector3 Origin = new(-1000f, 0f, -1000f);

        public static HouseRoom Instance { get; private set; }

        public ViewPortal exitPortal;
        [Tooltip("Точка вида «во двор» для автономного режима (лицо +Z смотрит во двор-макет).")]
        public Transform yardViewPoint;
        public GameObject standaloneRig;
        public VillagerController standaloneVillager;
        public HouseInteractor interactor;
        public InteriorView view;
        [Tooltip("Объём горницы и сеней в мировых координатах.")]
        public Bounds bounds = new(Origin, new Vector3(10f, 4f, 7f));
        [Tooltip("Множитель рассеянного света неба в комнате.")]
        public float ambientInside = 0.4f;

        [System.NonSerialized] float fade;
        [System.NonSerialized] bool leaving;

        public bool Standalone { get; private set; }

        public bool Contains(Vector3 world) => bounds.Contains(world);

        void Awake()
        {
            Instance = this;
            if (InteriorLink.Active != null)
            {
                if (standaloneRig != null) Destroy(standaloneRig);
                InteriorLink.Active.Attach(this);
                return;
            }
            Standalone = true;
            if (exitPortal != null)
            {
                exitPortal.destination = yardViewPoint;
                exitPortal.Traveled += OnStandaloneExit;
            }
            if (standaloneRig != null) standaloneRig.SetActive(true);
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        void Start()
        {
            if (!Standalone || standaloneVillager == null) return;
            standaloneVillager.TakeControl();
            PhotoMode.Toast("Горница: H — шпаргалка практик 8–11, C — вид от 1-го/3-го лица, Esc — меню", 6f);
        }

        void OnStandaloneExit(VillagerController v)
        {
            if (leaving) return;
            if (!Application.CanStreamedLevelBeLoaded(SceneNav.Village))
            {
                PhotoMode.Toast("Сцена 01_Village не в списке сборки");
                return;
            }
            StartCoroutine(LoadVillage());
        }

        IEnumerator LoadVillage()
        {
            leaving = true;
            for (float t = 0f; t < 0.3f; t += Time.unscaledDeltaTime)
            {
                fade = t / 0.3f;
                yield return null;
            }
            fade = 1f;
            InteriorLink.SpawnAtPorch = true;
            SceneNav.Load(SceneNav.Village);
        }

        void OnGUI()
        {
            if (fade <= 0f) return;
            GUI.depth = -100;
            ViewPortal.DrawFade(fade);
        }
    }
}
