using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using Village.Core;
using Village.Transforms;

namespace Village.CameraRig
{
    /// <summary>
    /// Основная камера деревни «как в Sims»: взгляд сверху-сбоку, зум 4–150 м с автонаклоном (ближе — ниже горизонт),
    /// панорама WASD / стрелки / край экрана, Q/E — поворот, средняя кнопка — орбита, двойной клик — перелёт к точке.
    /// В режиме прямого управления (<see cref="FollowTarget"/>) камера идёт за персонажем от третьего лица
    /// и не залезает в стены.
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(Camera))]
    public sealed partial class SimsCamera : MonoBehaviour
    {
        public static SimsCamera Main { get; private set; }

        [Header("Обзор")]
        public float minDistance = 4f;
        public float maxDistance = 150f;
        [Tooltip("Наклон на минимальном и максимальном удалении, градусы.")]
        public Vector2 pitchRange = new(28f, 68f);
        public float panSpeedAtMax = 90f;
        public float edgeScrollPixels = 6f;
        public float rotateSpeed = 90f;
        [Tooltip("Границы, в которых может находиться точка фокуса (XZ, мировые координаты).")]
        public Rect bounds = new(0, 0, 1536, 1536);

        [Header("Третье лицо")]
        public float followDistance = 4.5f;
        public float followHeight = 1.6f;
        public LayerMask collisionMask = ~0;

        [Header("Дальность отрисовки")]
        [Tooltip("Слой «Props» (заборы, огороды, реквизит, мелкая живность) не рисуется дальше этого расстояния, м; 0 — без ограничения.")]
        public float propsCullDistance = 160f;

        Vector3 focus;
        float yaw, distance = 60f, pitchOffset;
        Vector3 flyTarget;
        bool flying;
        float lastClickTime;
        float followYaw, followPitch = 12f;

        /// <summary>Цель для камеры от третьего лица; null — режим обзора.</summary>
        public Transform FollowTarget { get; set; }
        public float Yaw => FollowTarget != null ? followYaw : yaw;

        void Awake()
        {
            Main = this;
            focus = transform.position + transform.forward * 60f;
            yaw = transform.eulerAngles.y;
            ApplyCullDistances();
        }

        /// <summary>
        /// Camera.layerCullDistances не сериализуется (в сцене не сохраняется), поэтому дальность задаём при запуске.
        /// Объект слоя отбрасывается при отсечении камерой, если расстояние до него по оси взгляда больше порога.
        /// </summary>
        void ApplyCullDistances()
        {
            int props = LayerMask.NameToLayer("Props");
            if (props < 0 || propsCullDistance <= 0f || !TryGetComponent(out Camera cam)) return;
            var distances = cam.layerCullDistances;
            distances[props] = propsCullDistance;
            cam.layerCullDistances = distances;
        }

        public void LookAt(Vector3 point, float newDistance = -1f)
        {
            focus = point;
            if (newDistance > 0f) distance = Mathf.Clamp(newDistance, minDistance, maxDistance);
            flying = false;
        }

        public void FlyTo(Vector3 point)
        {
            flyTarget = point;
            flying = true;
        }

        void LateUpdate()
        {
            if (FollowTarget != null) UpdateFollow();
            else UpdateOverview();
        }

        void UpdateOverview()
        {
            var kb = Keyboard.current;
            var mouse = Mouse.current;
            float dt = Time.unscaledDeltaTime;
            float t = Mathf.InverseLerp(minDistance, maxDistance, distance);

            // Панорама.
            Vector2 move = Vector2.zero;
            if (kb != null)
            {
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) move.y += 1;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) move.y -= 1;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) move.x += 1;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) move.x -= 1;
                if (kb.qKey.isPressed) yaw += rotateSpeed * dt;
                if (kb.eKey.isPressed) yaw -= rotateSpeed * dt;
            }
            if (mouse != null && Application.isFocused)
            {
                Vector2 p = mouse.position.ReadValue();
                bool inside = p.x >= 0 && p.y >= 0 && p.x <= Screen.width && p.y <= Screen.height;
                if (inside)
                {
                    if (p.x < edgeScrollPixels) move.x -= 1;
                    if (p.x > Screen.width - edgeScrollPixels) move.x += 1;
                    if (p.y < edgeScrollPixels) move.y -= 1;
                    if (p.y > Screen.height - edgeScrollPixels) move.y += 1;
                }

                float scroll = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scroll) > 0.01f && inside)
                    distance = Mathf.Clamp(distance * Mathf.Pow(0.88f, Mathf.Sign(scroll)), minDistance, maxDistance);

                if (mouse.middleButton.isPressed)
                {
                    Vector2 delta = mouse.delta.ReadValue();
                    yaw += delta.x * 0.25f;
                    pitchOffset = Mathf.Clamp(pitchOffset - delta.y * 0.15f, -20f, 20f);
                }

                // ЛКМ камера не забирает (ею выбирают и приказывают — VillageControls); только двойной клик — перелёт.
                if (mouse.leftButton.wasPressedThisFrame && inside && !UiInput.PointerOverUi())
                {
                    if (Time.unscaledTime - lastClickTime < 0.3f && RaycastMouse(out var hit))
                        FlyTo(hit.point);
                    lastClickTime = Time.unscaledTime;
                }
            }

            if (move != Vector2.zero)
            {
                flying = false;
                var rot = Quaternion.Euler(0f, yaw, 0f);
                Vector3 dir = rot * new Vector3(move.x, 0f, move.y);
                float speed = Mathf.Lerp(10f, panSpeedAtMax, t);
                if (kb != null && kb.shiftKey.isPressed) speed *= 2.5f;
                focus += Vector3.ClampMagnitude(dir, 1f) * (speed * dt);
            }

            if (flying)
            {
                focus = Vector3.Lerp(focus, flyTarget, 1f - Mathf.Exp(-6f * dt));
                if ((focus - flyTarget).sqrMagnitude < 0.01f) flying = false;
            }

            focus.x = Mathf.Clamp(focus.x, bounds.xMin, bounds.xMax);
            focus.z = Mathf.Clamp(focus.z, bounds.yMin, bounds.yMax);
            focus.y = Mathf.Lerp(focus.y, GroundHeight(focus), 1f - Mathf.Exp(-8f * dt));

            float pitch = Mathf.Lerp(pitchRange.x, pitchRange.y, t) + pitchOffset;
            var orbit = Quaternion.Euler(pitch, yaw, 0f);
            Vector3 position = focus + orbit * new Vector3(0f, 0f, -distance);
            float minY = GroundHeight(position) + 1.5f;
            if (position.y < minY) position.y = minY;

            transform.SetPositionAndRotation(position, Quaternion.LookRotation(focus - position));
        }

        void UpdateFollow()
        {
            var mouse = Mouse.current;
            if (mouse != null && Application.isFocused)
            {
                if (mouse.rightButton.isPressed || mouse.middleButton.isPressed)
                {
                    Vector2 delta = mouse.delta.ReadValue();
                    followYaw += delta.x * 0.2f;
                    followPitch = Mathf.Clamp(followPitch - delta.y * 0.15f, -10f, 60f);
                }
                float scroll = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scroll) > 0.01f)
                    followDistance = Mathf.Clamp(followDistance * Mathf.Pow(0.9f, Mathf.Sign(scroll)), 1.8f, 12f);
            }

            Vector3 pivot = FollowTarget.position + Vector3.up * followHeight;
            var rot = Quaternion.Euler(followPitch, followYaw, 0f);
            Vector3 wanted = pivot + rot * new Vector3(0f, 0f, -followDistance);

            // Камера не проходит сквозь стены: укорачиваем плечо до препятствия.
            Vector3 dir = wanted - pivot;
            float length = dir.magnitude;
            if (Physics.SphereCast(pivot, 0.25f, dir / length, out var hit, length, collisionMask, QueryTriggerInteraction.Ignore)
                && hit.transform.root != FollowTarget.root)
                wanted = pivot + dir / length * Mathf.Max(0.4f, hit.distance);

            transform.SetPositionAndRotation(wanted, Quaternion.LookRotation(pivot - wanted));
            focus = FollowTarget.position;
        }

        /// <summary>Переход в режим от третьего лица за спиной персонажа.</summary>
        public void BeginFollow(Transform target)
        {
            FollowTarget = target;
            followYaw = target.eulerAngles.y;
            followPitch = 12f;
        }

        public void EndFollow()
        {
            if (FollowTarget != null)
            {
                focus = FollowTarget.position;
                yaw = followYaw;
                distance = Mathf.Max(distance, 25f);
            }
            FollowTarget = null;
        }

        public bool RaycastMouse(out RaycastHit hit)
        {
            hit = default;
            var mouse = Mouse.current;
            if (mouse == null) return false;
            var cam = GetComponent<Camera>();
            return Physics.Raycast(cam.ScreenPointToRay(mouse.position.ReadValue()), out hit, 2000f, ~0, QueryTriggerInteraction.Ignore);
        }

        static float GroundHeight(Vector3 p)
        {
            var terrain = Terrain.activeTerrain;
            return terrain != null ? terrain.SampleHeight(p) + terrain.transform.position.y : 0f;
        }
    }
}
