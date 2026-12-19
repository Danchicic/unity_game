using System.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using Village.CameraRig;
using Village.Characters;
using Village.Core;
using Village.Life;

namespace Village.Interior
{
    /// <summary>
    /// Связь деревни с горницей (сцена 02_House). При старте деревни горница догружается аддитивно (она
    /// собрана далеко за краем карты, в точке HouseRoom.Origin), её портал связывается с порталом у крыльца,
    /// и оба показывают «живой» вид друг друга. Деревня продолжает жить, пока игрок в горнице.
    /// Войти: житель под прямым управлением шагает в раму на крыльце, либо ЛКМ по раме в режиме обзора
    /// (выбранный или «свой» житель берётся под управление). Выйти: портал в сенях горницы; отпустить
    /// управление в горнице (V/Esc) — житель выходит на крыльцо.
    /// </summary>
    [AutoStaticsCleanup]
    public sealed partial class InteriorLink : MonoBehaviour, ISaveable, Village.Saving.IRestoreOrder
    {
        public static InteriorLink Active { get; private set; }
        /// <summary>Игрок (житель под управлением) сейчас в горнице — например, чтобы погода не шла в комнате.</summary>
        public static bool PlayerInside { get; private set; }
        /// <summary>Выставляет отдельно открытая горница перед загрузкой деревни: появиться на крыльце.</summary>
        public static bool SpawnAtPorch;

        public ViewPortal portal;
        public VillagerController defaultVillager;
        public float fadeTime = 0.4f;
        [Tooltip("Плечо камеры от третьего лица в горнице, м.")]
        public float roomFollowDistance = 2.4f;

        [System.NonSerialized] HouseRoom room;
        [System.NonSerialized] VillagerController inside;
        [System.NonSerialized] bool busy, hovered;
        [System.NonSerialized] float fade, savedAmbient, savedReflections, savedFollow;
        [System.NonSerialized] GUIStyle hint;

        public HouseRoom Room => room;
        public bool Ready => room != null;
        /// <summary>Идёт вход/выход (затемнение).</summary>
        public bool Busy => busy;
        /// <summary>Житель в горнице (под управлением) или null.</summary>
        public VillagerController Inside => inside;

        void Awake()
        {
            Active = this;
            PlayerInside = false;
        }

        void OnEnable() => SaveRegistry.Register(this);
        void OnDisable() => SaveRegistry.Unregister(this);

        void OnDestroy()
        {
            if (Active != this) return;
            if (PlayerInside) RestoreRoomSettings();
            Active = null;
            PlayerInside = false;
        }

        IEnumerator Start()
        {
            if (portal != null) portal.Traveled += OnPortal;
            if (Application.CanStreamedLevelBeLoaded(SceneNav.House))
            {
                var op = SceneManager.LoadSceneAsync(SceneNav.House, LoadSceneMode.Additive);
                while (op != null && !op.isDone) yield return null;
            }
            else Debug.LogWarning("[Interior] Сцена 02_House не в списке сборки — портал без связи (меню «Деревня/5»).");

            if (SpawnAtPorch && defaultVillager != null && portal != null)
            {
                SpawnAtPorch = false;
                yield return null;          // после VillageControls.Start (он выбирает жителя и ставит камеру)
                defaultVillager.TakeControl();
                ViewPortal.PlaceInFront(defaultVillager.GetComponent<CharacterController>(), portal.transform);
                SimsCamera.Main?.BeginFollow(defaultVillager.transform);
                InteriorProgress.Mark(InteriorProgress.Step.PortalBack);
            }
        }

        /// <summary>Вызывает HouseRoom.Awake аддитивно загруженной горницы.</summary>
        public void Attach(HouseRoom house)
        {
            room = house;
            portal.destination = house.exitPortal.transform;
            house.exitPortal.destination = portal.transform;
            house.exitPortal.Traveled += v => { if (!busy) StartCoroutine(Exit(v, true)); };
        }

        void OnPortal(VillagerController v)
        {
            if (busy) return;
            if (room == null) { PhotoMode.Toast("Горница ещё не загружена (соберите сцену 02_House: меню «Деревня/5»)"); return; }
            StartCoroutine(Enter(v));
        }

        /// <summary>
        /// Войти в горницу без шага в раму (кнопка «Показать» практик 8–11): житель v, иначе «свой» житель
        /// (defaultVillager) берётся под управление и переносится через портал. false — горница ещё не загружена
        /// или идёт переход.
        /// </summary>
        public bool EnterNow(VillagerController v = null)
        {
            if (PlayerInside) return true;
            if (busy || room == null || portal == null) return false;
            if (Village.Construction.ConstructionMachine.Driven != null) Village.Construction.ConstructionMachine.Driven.ExitDriving();
            v ??= defaultVillager;
            if (v == null) return false;
            v.TakeControl();
            StartCoroutine(Enter(v));
            return true;
        }

        IEnumerator Enter(VillagerController v)
        {
            busy = true;
            yield return Fade(0f, 1f);
            room.interactor?.Drop();
            ViewPortal.Teleport(v.GetComponent<CharacterController>(), portal.transform, room.exitPortal.transform);
            inside = v;
            PlayerInside = true;
            ApplyRoomSettings();
            SimsCamera.Main?.BeginFollow(v.transform);
            InteriorProgress.Mark(InteriorProgress.Step.PortalIn);
            PhotoMode.Toast("Горница: H — шпаргалка практик 8–11, C — вид от 1-го/3-го лица", 5f);
            yield return Fade(1f, 0f);
            busy = false;
        }

        IEnumerator Exit(VillagerController v, bool viaPortal)
        {
            busy = true;
            yield return Fade(0f, 1f);
            room.interactor?.Drop();
            room.view?.SetFirstPerson(false);
            if (v != null)
            {
                var cc = v.GetComponent<CharacterController>();
                if (viaPortal) ViewPortal.Teleport(cc, room.exitPortal.transform, portal.transform);
                else ViewPortal.PlaceInFront(cc, portal.transform);
                if (v.IsControlled) SimsCamera.Main?.BeginFollow(v.transform);
                else SimsCamera.Main?.LookAt(v.transform.position, 25f);
            }
            inside = null;
            PlayerInside = false;
            RestoreRoomSettings();
            if (viaPortal) InteriorProgress.Mark(InteriorProgress.Step.PortalBack);
            else PhotoMode.Toast("Житель вышел из горницы на крыльцо");
            yield return Fade(1f, 0f);
            busy = false;
        }

        IEnumerator Fade(float from, float to)
        {
            for (float t = 0f; t < fadeTime * 0.5f; t += Time.unscaledDeltaTime)
            {
                fade = Mathf.Lerp(from, to, t / (fadeTime * 0.5f));
                yield return null;
            }
            fade = to;
        }

        // В горнице меньше рассеянного света неба (стены и потолок его закрывают) и короче плечо камеры.
        void ApplyRoomSettings()
        {
            savedAmbient = RenderSettings.ambientIntensity;
            savedReflections = RenderSettings.reflectionIntensity;
            RenderSettings.ambientIntensity = savedAmbient * room.ambientInside;
            RenderSettings.reflectionIntensity = savedReflections * room.ambientInside;
            if (SimsCamera.Main != null)
            {
                savedFollow = SimsCamera.Main.followDistance;
                SimsCamera.Main.followDistance = Mathf.Min(savedFollow, roomFollowDistance);
            }
        }

        void RestoreRoomSettings()
        {
            RenderSettings.ambientIntensity = savedAmbient;
            RenderSettings.reflectionIntensity = savedReflections;
            if (SimsCamera.Main != null && savedFollow > 0f) SimsCamera.Main.followDistance = savedFollow;
        }

        void Update()
        {
            hovered = false;
            if (busy || portal == null) return;
            var controlled = VillagerController.Controlled;
            if (controlled != null) return;
            // За рулём машины стройки и под меню паузы клик по раме не уводит в горницу.
            if (Village.Construction.ConstructionMachine.Driven != null || Village.Menu.PauseMenu.IsOpen) return;

            // Режим обзора: ЛКМ по раме — войти (луч видит и триггеры).
            var mouse = Mouse.current;
            var cam = Camera.main;
            if (mouse == null || cam == null) return;
            var ray = cam.ScreenPointToRay(mouse.position.ReadValue());
            if (!Physics.Raycast(ray, out var hit, 300f, ~0, QueryTriggerInteraction.Collide)) return;
            if (hit.collider.GetComponentInParent<ViewPortal>() != portal) return;
            hovered = true;
            if (!mouse.leftButton.wasPressedThisFrame || UiInput.PointerOverUi()) return;
            if (room == null) { OnPortal(null); return; }

            VillagerController v = null;
            if (Villager.Selected != null) v = Villager.Selected.GetComponent<VillagerController>();
            if (v == null) v = defaultVillager;
            if (v == null) return;
            v.TakeControl();
            StartCoroutine(Enter(v));
        }

        void LateUpdate()
        {
            // Управление отпустили в горнице (V/Esc) — житель выходит на крыльцо, иначе ИИ искал бы путь вне NavMesh.
            if (!PlayerInside || busy) return;
            if (inside == null) { PlayerInside = false; RestoreRoomSettings(); return; }
            if (!inside.IsControlled) StartCoroutine(Exit(inside, false));
        }

        // ---------- Сохранение (ключ "house:player"): был ли игрок в горнице ----------
        // Жители восстанавливаются раньше (порядок 0) и при этом отпускают управление; здесь (порядок 50) житель
        // снова берётся под управление и остаётся в комнате. Горница догружается асинхронно — при загрузке
        // из меню ждём её (до 20 с).

        [System.Serializable]
        struct LinkState
        {
            public bool inside;
            public string villager;
        }

        public string SaveKey => "house:player";
        public int RestoreOrder => 50;

        public string Capture() => JsonUtility.ToJson(new LinkState
        {
            inside = PlayerInside && inside != null,
            villager = inside != null ? inside.name : "",
        });

        public void Restore(string json)
        {
            var s = string.IsNullOrEmpty(json) ? default : JsonUtility.FromJson<LinkState>(json);
            if (!s.inside)
            {
                // Сохранение сделано во дворе: житель уже стоит на сохранённом месте — без выхода на крыльцо.
                if (PlayerInside)
                {
                    inside = null;
                    PlayerInside = false;
                    room?.view?.SetFirstPerson(false);
                    RestoreRoomSettings();
                }
                return;
            }
            if (room != null && !busy) PlaceInside(s.villager);
            else StartCoroutine(RestoreWhenReady(s.villager));
        }

        IEnumerator RestoreWhenReady(string villagerName)
        {
            for (float t = 0f; (room == null || busy) && t < 20f; t += Time.unscaledDeltaTime) yield return null;
            if (room != null) PlaceInside(villagerName);
        }

        void PlaceInside(string villagerName)
        {
            VillagerController v = null;
            foreach (var villager in Villager.All)
                if (villager.name == villagerName) { v = villager.GetComponent<VillagerController>(); break; }
            if (v == null) v = defaultVillager;
            if (v == null) return;
            v.TakeControl();
            if (!room.Contains(v.transform.position))
                ViewPortal.PlaceInFront(v.GetComponent<CharacterController>(), room.exitPortal.transform);
            inside = v;
            if (!PlayerInside)
            {
                PlayerInside = true;
                ApplyRoomSettings();
            }
            SimsCamera.Main?.BeginFollow(v.transform);
        }

        void OnGUI()
        {
            if (fade > 0f)
            {
                GUI.depth = -100;
                ViewPortal.DrawFade(fade);
            }
            if (PhotoMode.UiHidden || portal == null) return;
            string text = null;
            if (hovered) text = "ЛКМ — войти в горницу (портал)";
            else if (!PlayerInside && VillagerController.Controlled != null &&
                     (VillagerController.Controlled.transform.position - portal.transform.position).sqrMagnitude < 16f)
                text = "Шагните в резную раму — портал в горницу";
            if (text == null) return;
            hint ??= UiStyle.Panel(14, TextAnchor.MiddleCenter);
            var size = hint.CalcSize(new GUIContent(text));
            var mouse = Mouse.current;
            Vector2 at = hovered && mouse != null
                ? new Vector2(mouse.position.ReadValue().x, Screen.height - mouse.position.ReadValue().y - 34f)
                : new Vector2(Screen.width * 0.5f, Screen.height * 0.7f);
            GUI.Label(new Rect(at.x - size.x * 0.5f, at.y, size.x, size.y), text, hint);
        }
    }
}
