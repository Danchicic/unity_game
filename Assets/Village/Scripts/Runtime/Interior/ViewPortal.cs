using System;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Village.Characters;

namespace Village.Interior
{
    /// <summary>
    /// Видимый портал (практика 8–9): в проёме рамы виден «другой конец» — живая картинка второй камеры.
    ///
    /// Система координат портала: начало — середина порога, +Y вверх, +Z — «лицо» портала (откуда подходят).
    /// Матрица перехода из пространства портала A в пространство портала B:
    ///   M = B · R_y(180°) · A⁻¹,
    /// где A, B — матрицы localToWorld рам, R_y(180°) разворачивает «вход» в «выход» (шагнул в лицо A —
    /// вышел из лица B). Камера портала = M × камера игрока: она стоит за рамой B так же, как игрок стоит
    /// перед рамой A, и смотрит с той же проекцией.
    ///
    /// Всё, что за рамой B (стена дома, сени), не должно попасть в кадр: ближняя плоскость отсечения
    /// заменяется плоскостью рамы B — косая проекция Camera.CalculateObliqueMatrix(плоскость в пространстве
    /// камеры). Плоскость n·x + d = 0 с нормалью n = B.forward (в сторону видимой части) переводится в
    /// пространство камеры: n' = V·n, d' = −n'·(V·p), где V — worldToCamera, p — точка на раме.
    ///
    /// Поверхность рамы рисуется шейдером Village/PortalView: пиксель экрана берёт тот же пиксель текстуры.
    /// Рекурсия (портал в портале) не нужна: камера портала видит раму B с изнанки — та отсекается.
    /// Через триггер портала проходит житель под прямым управлением — событие <see cref="Traveled"/>.
    /// </summary>
    [DefaultExecutionOrder(2000)]       // после камер (SimsCamera, InteriorView) — иначе вид отстаёт на кадр
    public sealed class ViewPortal : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Interior.Portal");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        static readonly int IdleId = Shader.PropertyToID("_Idle");
        static readonly int FlipId = Shader.PropertyToID("_FlipY");
        static readonly int SizeId = Shader.PropertyToID("_Size");
        static readonly Matrix4x4 HalfTurn = Matrix4x4.Rotate(Quaternion.Euler(0f, 180f, 0f));

        public string title = "Портал";
        [Tooltip("Другой конец: рама второго портала или точка вида (тоже +Z — лицо).")]
        public Transform destination;
        [Tooltip("Плоскость-поверхность (Quad, лицом +Z) с материалом Village/PortalView.")]
        public MeshRenderer surface;
        public Vector2 size = new(0.95f, 2f);
        [Tooltip("Дальше этого расстояния от камеры игрока вид не обновляется.")]
        public float renderDistance = 40f;
        [Range(0.25f, 1f)] public float resolutionScale = 0.5f;
        [Tooltip("Если картинка в портале перевёрнута на этой платформе — включить.")]
        public bool flipY;
        [Tooltip("Сдвиг плоскости отсечения вдоль нормали рамы, м.")]
        public float clipOffset = 0f;
        [Tooltip("Повторный проход не раньше чем через, с.")]
        public float cooldown = 1.5f;

        /// <summary>Житель под прямым управлением шагнул в портал.</summary>
        public event Action<VillagerController> Traveled;

        [NonSerialized] Camera portalCamera;
        [NonSerialized] RenderTexture target;
        [NonSerialized] Material material;
        [NonSerialized] readonly Plane[] frustum = new Plane[6];
        [NonSerialized] float blockedUntil;

        public Camera PortalCamera => portalCamera;
        public bool Rendering => portalCamera != null && portalCamera.enabled;

        void Awake()
        {
            if (surface != null)
            {
                material = new Material(surface.sharedMaterial) { name = surface.sharedMaterial.name + " (" + title + ")" };
                material.SetVector(SizeId, new Vector4(size.x, size.y, 0f, 0f));
                surface.sharedMaterial = material;
            }

            var go = new GameObject("Камера портала: " + title);
            go.transform.SetParent(transform, false);
            portalCamera = go.AddComponent<Camera>();
            portalCamera.enabled = false;
            var data = portalCamera.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = false;       // постобработку один раз сделает камера игрока
            data.antialiasing = AntialiasingMode.None;
            data.renderShadows = true;
            data.requiresDepthOption = CameraOverrideOption.Off;
            data.requiresColorOption = CameraOverrideOption.Off;
        }

        void OnDestroy()
        {
            if (target != null) { target.Release(); Destroy(target); }
            if (material != null) Destroy(material);
        }

        void OnDisable()
        {
            if (portalCamera != null) portalCamera.enabled = false;
        }

        void LateUpdate()
        {
            using (Marker.Auto())
            {
                var main = Camera.main;
                bool linked = destination != null && destination.gameObject.activeInHierarchy;
                if (material != null)
                {
                    material.SetFloat(IdleId, linked ? 0f : 1f);
                    material.SetFloat(FlipId, flipY ? 1f : 0f);
                }
                bool render = linked && main != null && main != portalCamera && Visible(main);
                portalCamera.enabled = render;
                if (!render) return;

                EnsureTarget(main);
                Place(main);
            }
        }

        /// <summary>Портал виден: камера перед лицом рамы, недалеко, и рама попадает в пирамиду видимости.</summary>
        bool Visible(Camera main)
        {
            if (surface == null) return false;
            Vector3 eye = main.transform.position;
            if (Vector3.Dot(eye - transform.position, transform.forward) < 0.01f) return false;
            if ((eye - transform.position).sqrMagnitude > renderDistance * renderDistance) return false;
            GeometryUtility.CalculateFrustumPlanes(main, frustum);
            return GeometryUtility.TestPlanesAABB(frustum, surface.bounds);
        }

        void EnsureTarget(Camera main)
        {
            int w = Mathf.Max(64, Mathf.RoundToInt(main.pixelWidth * resolutionScale));
            int h = Mathf.Max(64, Mathf.RoundToInt(main.pixelHeight * resolutionScale));
            if (target != null && target.width == w && target.height == h) return;
            if (target != null) { target.Release(); Destroy(target); }
            target = new RenderTexture(w, h, 24, RenderTextureFormat.DefaultHDR) { name = "Портал " + title };
            target.Create();
            portalCamera.targetTexture = target;
            if (material != null) material.SetTexture(MainTexId, target);
        }

        void Place(Camera main)
        {
            // Камера портала = M × камера игрока.
            Matrix4x4 world = Transfer(transform, destination) * main.transform.localToWorldMatrix;
            portalCamera.transform.SetPositionAndRotation(world.GetPosition(), world.rotation);

            portalCamera.fieldOfView = main.fieldOfView;
            portalCamera.nearClipPlane = main.nearClipPlane;
            portalCamera.farClipPlane = main.farClipPlane;
            portalCamera.cullingMask = main.cullingMask;
            portalCamera.layerCullDistances = main.layerCullDistances;
            portalCamera.depth = main.depth - 1f;
            portalCamera.clearFlags = main.clearFlags;
            portalCamera.backgroundColor = main.backgroundColor;
            portalCamera.ResetProjectionMatrix();
            portalCamera.aspect = main.aspect;

            // Косая ближняя плоскость: отсечь всё, что позади рамы B.
            Vector4 clip = CameraSpacePlane(portalCamera.worldToCameraMatrix, destination.position, destination.forward, clipOffset);
            portalCamera.projectionMatrix = main.CalculateObliqueMatrix(clip);
        }

        // ---------- Математика (статические функции — их проверяет и учебный тест) ----------

        /// <summary>M = B · R_y(180°) · A⁻¹: переводит мировые точки «перед A» в мировые точки «за B».</summary>
        public static Matrix4x4 Transfer(Transform from, Transform to) =>
            to.localToWorldMatrix * HalfTurn * from.worldToLocalMatrix;

        /// <summary>
        /// Плоскость (точка p, нормаль n) в пространстве камеры как Vector4 (n'.x, n'.y, n'.z, d'):
        /// видимая сторона — куда смотрит n. offset сдвигает плоскость вдоль n.
        /// </summary>
        public static Vector4 CameraSpacePlane(Matrix4x4 worldToCamera, Vector3 point, Vector3 normal, float offset)
        {
            Vector3 p = worldToCamera.MultiplyPoint(point + normal * offset);
            Vector3 n = worldToCamera.MultiplyVector(normal).normalized;
            return new Vector4(n.x, n.y, n.z, -Vector3.Dot(p, n));
        }

        /// <summary>
        /// Перенос персонажа через портал: поза = M × поза, затем — на exitDistance м перед лицом выхода
        /// (чтобы не стоять в триггере), ноги — на пороге. CharacterController на время выключается.
        /// </summary>
        public static void Teleport(CharacterController body, Transform from, Transform to, float exitDistance = 1.3f)
        {
            Matrix4x4 m = Transfer(from, to);
            Vector3 p = m.MultiplyPoint3x4(body.transform.position);
            Vector3 forward = m.MultiplyVector(body.transform.forward);
            Vector3 local = to.InverseTransformPoint(p);
            local = new Vector3(Mathf.Clamp(local.x, -0.25f, 0.25f), 0.03f, exitDistance);
            PlaceAt(body, to.TransformPoint(local), forward, to.forward);
            var portal = to.GetComponent<ViewPortal>();
            if (portal != null) portal.blockedUntil = Time.time + portal.cooldown;
        }

        /// <summary>Поставить персонажа перед лицом рамы (лицом от неё).</summary>
        public static void PlaceInFront(CharacterController body, Transform frame, float distance = 1.3f)
        {
            PlaceAt(body, frame.TransformPoint(new Vector3(0f, 0.03f, distance)), frame.forward, frame.forward);
            var portal = frame.GetComponent<ViewPortal>();
            if (portal != null) portal.blockedUntil = Time.time + portal.cooldown;
        }

        static void PlaceAt(CharacterController body, Vector3 position, Vector3 forward, Vector3 fallback)
        {
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-4f) forward = new Vector3(fallback.x, 0f, fallback.z);
            bool was = body.enabled;
            body.enabled = false;
            body.transform.SetPositionAndRotation(position, Quaternion.LookRotation(forward.normalized, Vector3.up));
            body.enabled = was;
            Physics.SyncTransforms();
        }

        void OnTriggerEnter(Collider other)
        {
            if (Time.time < blockedUntil) return;
            var vc = other.GetComponentInParent<VillagerController>();
            if (vc == null || !vc.IsControlled) return;
            blockedUntil = Time.time + cooldown;
            Traveled?.Invoke(vc);
        }

        /// <summary>Чёрная шторка поверх экрана (IMGUI), alpha 0..1.</summary>
        public static void DrawFade(float alpha)
        {
            if (alpha <= 0.001f) return;
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, alpha);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = old;
        }
    }
}
