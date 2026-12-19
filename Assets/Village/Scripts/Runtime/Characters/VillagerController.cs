using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using Village.CameraRig;
using Village.Core;
using Village.Transforms;

namespace Village.Characters
{
    /// <summary>
    /// Житель под прямым управлением (режим «Прямое управление», клавиша V на выбранном жителе):
    /// WASD относительно камеры, Shift — бег, Space — прыжок. CharacterController не даёт пройти сквозь стены
    /// (практика 4–5), а физические предметы житель толкает. V или Esc возвращают камеру в обзор.
    /// Вне прямого управления компонент и CharacterController выключены — жителя ведёт Villager.
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(CharacterController))]
    public sealed partial class VillagerController : MonoBehaviour
    {
        public static VillagerController Controlled { get; private set; }

        public float walkSpeed = 2f;
        public float runSpeed = 5.3f;
        public float jumpHeight = 1.1f;
        public float gravity = -15f;
        public float pushPower = 2.5f;
        public AudioClip[] footsteps;
        public AudioClip landing;

        static readonly int SpeedId = Animator.StringToHash("Speed");
        static readonly int MotionSpeedId = Animator.StringToHash("MotionSpeed");
        static readonly int GroundedId = Animator.StringToHash("Grounded");
        static readonly int JumpId = Animator.StringToHash("Jump");
        static readonly int FreeFallId = Animator.StringToHash("FreeFall");

        CharacterController controller;
        Animator animator;
        AudioSource audioSource;
        float verticalVelocity, speed, fallTime;

        public bool IsControlled => Controlled == this;

        /// <summary>true — игрок взял жителя под прямое управление, false — отпустил (житель снова живёт сам).</summary>
        public event System.Action<bool> ControlChanged;

        void Awake()
        {
            controller = GetComponent<CharacterController>();
            animator = GetComponentInChildren<Animator>();
            audioSource = GetComponent<AudioSource>();
        }

        void OnDisable()
        {
            if (Controlled == this) Release();
        }

        public void TakeControl()
        {
            if (Controlled == this) return;
            if (Controlled != null) Controlled.Release();
            Controlled = this;
            verticalVelocity = speed = fallTime = 0f;
            ControlChanged?.Invoke(true);
            if (!enabled) enabled = true;                                   // на случай жителя без мозга Villager
            if (!controller.enabled) controller.enabled = true;
            SimsCamera.Main?.BeginFollow(transform);
            PhotoMode.Toast("Прямое управление: WASD, Shift — бег, Space — прыжок, ПКМ — обзор, V/Esc — выйти");
        }

        public void Release()
        {
            if (Controlled != this) return;
            Controlled = null;
            SimsCamera.Main?.EndFollow();
            ControlChanged?.Invoke(false);
        }

        void Update()
        {
            // Без прямого управления житель живёт сам (Villager + NavMeshAgent), CharacterController выключен.
            if (!IsControlled || !controller.enabled) return;
            Vector2 input = Vector2.zero;
            bool run = false, jump = false;
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) input.y += 1;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) input.y -= 1;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) input.x += 1;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) input.x -= 1;
                run = kb.shiftKey.isPressed;
                jump = kb.spaceKey.wasPressedThisFrame;
            }

            bool grounded = controller.isGrounded;
            if (grounded)
            {
                fallTime = 0f;
                if (verticalVelocity < 0f) verticalVelocity = -2f;
                if (jump) verticalVelocity = Mathf.Sqrt(jumpHeight * -2f * gravity);
            }
            else
            {
                fallTime += Time.deltaTime;
            }
            verticalVelocity += gravity * Time.deltaTime;

            float target = input == Vector2.zero ? 0f : (run ? runSpeed : walkSpeed);
            speed = Mathf.MoveTowards(speed, target, 12f * Time.deltaTime);

            Vector3 move = Vector3.zero;
            if (input != Vector2.zero)
            {
                float camYaw = SimsCamera.Main != null ? SimsCamera.Main.Yaw : 0f;
                move = Quaternion.Euler(0f, camYaw, 0f) * new Vector3(input.x, 0f, input.y).normalized;
                var look = Quaternion.LookRotation(move);
                transform.rotation = Quaternion.Slerp(transform.rotation, look, 1f - Mathf.Exp(-12f * Time.deltaTime));
            }

            controller.Move(move * (speed * Time.deltaTime) + Vector3.up * (verticalVelocity * Time.deltaTime));

            if (animator != null)
            {
                animator.SetFloat(SpeedId, speed);
                animator.SetFloat(MotionSpeedId, 1f);
                animator.SetBool(GroundedId, controller.isGrounded);
                animator.SetBool(JumpId, jump && grounded);
                animator.SetBool(FreeFallId, fallTime > 0.25f);
            }
        }

        // Житель толкает физические предметы (бочки, тюки, ворота).
        void OnControllerColliderHit(ControllerColliderHit hit)
        {
            var body = hit.collider.attachedRigidbody;
            if (body == null || body.isKinematic || hit.moveDirection.y < -0.3f) return;
            Vector3 push = new Vector3(hit.moveDirection.x, 0f, hit.moveDirection.z);
            body.AddForceAtPosition(push * pushPower, hit.point, ForceMode.Impulse);
        }

        // События из анимаций Starter Assets.
        void OnFootstep(AnimationEvent e)
        {
            if (e.animatorClipInfo.weight < 0.5f || footsteps == null || footsteps.Length == 0 || audioSource == null) return;
            audioSource.PlayOneShot(footsteps[Random.Range(0, footsteps.Length)], 0.5f);
        }

        void OnLand(AnimationEvent e)
        {
            if (e.animatorClipInfo.weight < 0.5f || landing == null || audioSource == null) return;
            audioSource.PlayOneShot(landing, 0.6f);
        }
    }
}
