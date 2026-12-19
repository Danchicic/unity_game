using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using Village.CameraRig;
using Village.Characters;

namespace Village.Interior
{
    /// <summary>
    /// Вид от первого лица в горнице (C — переключить). Мышь вращает взгляд (курсор захвачен):
    /// рысканье ψ += Δx·s, тангаж θ = clamp(θ − Δy·s, −80°, 80°); камера — в глазах жителя.
    /// Житель поворачивается по ψ, а SimsCamera получает тот же курс (BeginFollow), поэтому WASD
    /// идёт «куда смотрю». Тело жителя рисуется только тенью. Вне горницы — снова третье лицо.
    /// </summary>
    [DefaultExecutionOrder(1000)]          // после SimsCamera.LateUpdate, до порталов
    public sealed class InteriorView : MonoBehaviour
    {
        public HouseRoom room;
        public float eyeHeight = 1.62f;
        public float sensitivity = 0.12f;
        public float nearClip = 0.05f;

        [System.NonSerialized] bool firstPerson;
        [System.NonSerialized] float yaw, pitch, savedNear;
        [System.NonSerialized] VillagerController body;
        [System.NonSerialized] Camera cam;
        [System.NonSerialized] Renderer[] hidden;
        [System.NonSerialized] ShadowCastingMode[] savedModes;

        public bool FirstPerson => firstPerson;

        public void SetFirstPerson(bool on)
        {
            if (on == firstPerson) return;
            if (on)
            {
                body = VillagerController.Controlled;
                cam = Camera.main;
                if (body == null || cam == null) return;
                firstPerson = true;
                yaw = body.transform.eulerAngles.y;
                pitch = 5f;
                savedNear = cam.nearClipPlane;
                cam.nearClipPlane = nearClip;
                hidden = body.GetComponentsInChildren<Renderer>();
                savedModes = new ShadowCastingMode[hidden.Length];
                for (int i = 0; i < hidden.Length; i++)
                {
                    savedModes[i] = hidden[i].shadowCastingMode;
                    hidden[i].shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                }
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
            else
            {
                firstPerson = false;
                if (cam != null) cam.nearClipPlane = savedNear;
                if (hidden != null)
                    for (int i = 0; i < hidden.Length; i++)
                        if (hidden[i] != null) hidden[i].shadowCastingMode = savedModes[i];
                hidden = null;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                if (body != null && body.IsControlled) SimsCamera.Main?.BeginFollow(body.transform);
                body = null;
            }
        }

        void OnDisable() => SetFirstPerson(false);

        void Update()
        {
            var vc = VillagerController.Controlled;
            bool inside = vc != null && room != null && room.Contains(vc.transform.position);
            if (firstPerson && (!inside || vc != body)) { SetFirstPerson(false); return; }
            var kb = Keyboard.current;
            if (Village.Menu.PauseMenu.IsOpen) return;
            if (inside && kb != null && kb.cKey.wasPressedThisFrame) SetFirstPerson(!firstPerson);
        }

        void LateUpdate()
        {
            if (!firstPerson || body == null || cam == null) return;
            var mouse = Mouse.current;
            if (mouse != null)
            {
                Vector2 d = mouse.delta.ReadValue() * sensitivity;
                yaw += d.x;
                pitch = Mathf.Clamp(pitch - d.y, -80f, 80f);
            }
            body.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            SimsCamera.Main?.BeginFollow(body.transform);     // курс движения WASD = курс взгляда
            cam.transform.SetPositionAndRotation(body.transform.position + Vector3.up * eyeHeight, Quaternion.Euler(pitch, yaw, 0f));
        }
    }
}
