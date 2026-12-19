using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem;
using Village.Characters;
using Village.Core;

namespace Village.Interior
{
    /// <summary>
    /// Единый механизм «навести и нажать» в горнице (работает, пока житель под прямым управлением внутри):
    /// луч из камеры (от 1-го лица — центр экрана, от 3-го — курсор), предмет не дальше reach от груди.
    /// E / ЛКМ — действие Interactable (выключатель, дверь, вентилятор, жалюзи, печь).
    /// F — взять лёгкий предмет / тянуть тяжёлый / положить; ЛКМ с предметом — бросить.
    /// G — скорость вентилятора, Shift+G — поворот головы, J — жалюзи.
    ///
    /// Перенос физический: предмет привязан ConfigurableJoint к кинематическому телу «руки», линейный
    /// привод — пружина с демпфером F = k·Δx − c·v, k = m·ω₀², c = 2·ζ·m·ω₀ (ω₀ = 14 рад/с, ζ = 0,9):
    /// кружка стукается о мебель и не проходит сквозь стены, а при сильном зацеплении сустав рвётся
    /// (breakForce) и предмет падает. Тяжёлое (> 12 кг) тянется по полу: вертикальной пружины нет,
    /// сила ограничена — стол едет, шкаф сдвигается с трудом.
    /// </summary>
    [DefaultExecutionOrder(1500)]
    public sealed class HouseInteractor : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Interior.Interact");

        public HouseRoom room;
        public FloorFan fan;
        public Blinds blinds;
        public InteriorView view;
        [Tooltip("Кинематическое тело-«руки» без коллайдера.")]
        public Rigidbody hands;
        public float reach = 2.4f;
        public float holdDistance = 0.75f;
        public float holdHeight = 1.15f;
        public float throwSpeed = 6.5f;
        public float naturalFrequency = 14f;
        public float dampingRatio = 0.9f;
        [Tooltip("Предел силы волочения на килограмм массы, Н/кг (плюс 100 Н).")]
        public float dragForcePerKg = 15f;

        [System.NonSerialized] VillagerController player;
        [System.NonSerialized] Grabbable carried, aimedItem;
        [System.NonSerialized] Interactable aimedUse;
        [System.NonSerialized] ConfigurableJoint joint;
        [System.NonSerialized] bool dragging, carriedGravity;
        [System.NonSerialized] float dragDistance, flashUntil;
        [System.NonSerialized] string prompt, flash;
        [System.NonSerialized] readonly RaycastHit[] hits = new RaycastHit[24];
        [System.NonSerialized] readonly HitComparer byDistance = new();
        [System.NonSerialized] GUIStyle promptStyle, flashStyle, crossStyle;

        /// <summary>Житель под управлением сейчас в горнице.</summary>
        public bool Active { get; private set; }
        public Grabbable Carried => carried;

        void Update()
        {
            using (Marker.Auto())
            {
                var vc = VillagerController.Controlled;
                Active = vc != null && room != null && room.Contains(vc.transform.position);
                if (!Active)
                {
                    if (carried != null) Drop();
                    player = null;
                    prompt = null;
                    return;
                }
                player = vc;
                Aim();
                Keys();
                prompt = BuildPrompt();
            }
        }

        // ---------- Прицел ----------

        Ray AimRay(Camera cam)
        {
            var mouse = Mouse.current;
            if ((view != null && view.FirstPerson) || mouse == null) return cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            return cam.ScreenPointToRay(mouse.position.ReadValue());
        }

        Vector3 Chest => player.transform.position + Vector3.up * holdHeight;

        void Aim()
        {
            aimedUse = null;
            aimedItem = null;
            var cam = Camera.main;
            if (cam == null) return;
            Ray ray = AimRay(cam);
            Vector3 chest = Chest;
            float maxDistance = Vector3.Distance(ray.origin, chest) + reach;
            int n = Physics.RaycastNonAlloc(ray, hits, maxDistance, ~0, QueryTriggerInteraction.Ignore);
            System.Array.Sort(hits, 0, n, byDistance);
            for (int i = 0; i < n; i++)
            {
                var col = hits[i].collider;
                if (col.transform.IsChildOf(player.transform)) continue;              // сам житель
                if (carried != null && hits[i].rigidbody == carried.Body) continue;  // несомый предмет
                if ((hits[i].point - chest).sqrMagnitude > reach * reach) return;    // далеко — рукой не достать
                aimedUse = col.GetComponentInParent<Interactable>();
                var rb = hits[i].rigidbody;
                aimedItem = rb != null ? rb.GetComponent<Grabbable>() : null;
                return;
            }
        }

        sealed class HitComparer : System.Collections.Generic.IComparer<RaycastHit>
        {
            public int Compare(RaycastHit a, RaycastHit b) => a.distance.CompareTo(b.distance);
        }

        // ---------- Клавиши ----------

        void Keys()
        {
            if (Village.Menu.PauseMenu.IsOpen) return;   // под меню паузы клавиши горницы молчат
            var kb = Keyboard.current;
            var mouse = Mouse.current;
            bool click = mouse != null && mouse.leftButton.wasPressedThisFrame && !UiInput.PointerOverUi();

            if (kb != null && kb.gKey.wasPressedThisFrame && fan != null)
            {
                if (kb.shiftKey.isPressed) { fan.ToggleSwing(); Flash(fan.swing ? "Вентилятор: поворот головы ±40°" : "Вентилятор: поворот выключен"); }
                else { fan.CycleSpeed(); Flash("Вентилятор: " + FloorFan.SpeedNames[fan.speed]); }
            }
            if (kb != null && kb.jKey.wasPressedThisFrame && blinds != null)
            {
                blinds.Interact();
                Flash("Жалюзи: " + Blinds.StateNames[blinds.state]);
            }

            if (carried != null)
            {
                if (kb != null && kb.fKey.wasPressedThisFrame) Drop();
                else if (click && !dragging) Throw();
                return;
            }

            if ((kb != null && kb.eKey.wasPressedThisFrame) || (click && aimedUse != null))
            {
                if (aimedUse != null)
                {
                    string reason = aimedUse.BlockedReason;
                    if (reason != null) Flash(reason);
                    else
                    {
                        aimedUse.Interact();
                        if (aimedUse is HingedDoor) InteriorProgress.Mark(InteriorProgress.Step.Doors);
                    }
                }
            }

            if (kb != null && kb.fKey.wasPressedThisFrame)
            {
                if (aimedItem != null)
                {
                    string reason = aimedItem.BlockedReason;
                    if (reason != null) Flash(reason);
                    else if (!aimedItem.Draggable) Flash($"{Cap(aimedItem.title)}: {aimedItem.Body.mass:0} кг — не сдвинуть");
                    else PickUp(aimedItem);
                }
                else if (aimedUse is HingedDoor door && door.GetComponentInParent<Cabinet>() is { } cabinet && !cabinet.IsOpen)
                    Flash("Сначала откройте " + cabinet.title);     // закрытая дверца — барьер для луча и для рук
            }
        }

        // ---------- Взять / тянуть / положить / бросить ----------

        void PickUp(Grabbable g)
        {
            var body = g.Body;
            carried = g;
            dragging = !g.Liftable;
            if (g.container != null && !dragging) InteriorProgress.Mark(InteriorProgress.Step.Doors);
            InteriorProgress.Mark(InteriorProgress.Step.Furniture);

            Vector3 flat = body.worldCenterOfMass - player.transform.position;
            flat.y = 0f;
            dragDistance = Mathf.Max(0.9f, flat.magnitude);
            hands.transform.SetPositionAndRotation(HoldPoint(), HoldRotation());
            hands.position = hands.transform.position;      // кинематическое тело — сразу в новую точку
            hands.rotation = hands.transform.rotation;

            // Точка привода: в руках — центр масс; волоком — у пола под центром масс (иначе стол опрокидывается).
            Vector3 grip = body.worldCenterOfMass;
            if (dragging) grip.y = LowestPoint(g) + 0.1f;
            joint = g.gameObject.AddComponent<ConfigurableJoint>();
            joint.autoConfigureConnectedAnchor = false;
            joint.connectedBody = hands;
            joint.anchor = g.transform.InverseTransformPoint(grip);
            joint.connectedAnchor = dragging ? hands.transform.InverseTransformPoint(grip) : Vector3.zero;
            joint.xMotion = joint.yMotion = joint.zMotion = ConfigurableJointMotion.Free;
            // Волоком мебель не наклоняется (крен и тангаж заперты), поворачивается только по курсу.
            var tilt = dragging ? ConfigurableJointMotion.Locked : ConfigurableJointMotion.Free;
            joint.angularXMotion = tilt;
            joint.angularZMotion = tilt;
            joint.angularYMotion = ConfigurableJointMotion.Free;
            joint.enableCollision = false;

            // Пружина привода: k = m·ω₀², c = 2·ζ·m·ω₀ — время успокоения ≈ 4/(ζ·ω₀) ≈ 0,3 с при любой массе.
            // Волоком сила ограничена 15·m + 100 Н: стол едет легко, шкаф 65 кг — с усилием.
            float m = body.mass, w = naturalFrequency;
            var linear = new JointDrive
            {
                positionSpring = m * w * w,
                positionDamper = 2f * dampingRatio * m * w,
                maximumForce = dragging ? dragForcePerKg * m + 100f : m * 60f + 20f,
            };
            joint.xDrive = linear;
            joint.zDrive = linear;
            joint.yDrive = dragging ? new JointDrive() : linear;      // тянем по полу — вес держит пол
            Vector3 inertia = body.inertiaTensor;
            float I = Mathf.Max(inertia.x, Mathf.Max(inertia.y, inertia.z));
            var angular = new JointDrive
            {
                positionSpring = I * w * w,
                positionDamper = 2f * dampingRatio * I * w,
                maximumForce = float.MaxValue,
            };
            if (dragging)
            {
                joint.rotationDriveMode = RotationDriveMode.XYAndZ;
                joint.angularYZDrive = angular;
            }
            else
            {
                joint.rotationDriveMode = RotationDriveMode.Slerp;
                joint.slerpDrive = angular;
            }
            joint.breakForce = dragging ? float.PositiveInfinity : m * 140f + 40f;

            // В руках тяжесть «держит» рука: без компенсации пружина провисала бы на g/ω₀² ≈ 5 см.
            carriedGravity = body.useGravity;
            if (!dragging) body.useGravity = false;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.WakeUp();
            IgnorePlayer(true);
            Flash(dragging
                ? $"Тянете: {g.title} ({m:0} кг) — F отпустить"
                : $"В руках: {g.title} ({FormatMass(m)}) — F положить, ЛКМ бросить");
        }

        /// <summary>Отпустить предмет (при выходе из горницы тоже).</summary>
        public void Drop()
        {
            if (carried == null) return;
            IgnorePlayer(false);
            carried.Body.useGravity = carriedGravity;
            if (joint != null) Destroy(joint);
            joint = null;
            carried = null;
            dragging = false;
        }

        void Throw()
        {
            var body = carried.Body;
            var cam = Camera.main;
            Vector3 dir = cam != null && view != null && view.FirstPerson ? cam.transform.forward : player.transform.forward + Vector3.up * 0.25f;
            Drop();
            // Δv = v₀ / √m: лёгкое летит дальше, тяжёлое (чугунок) — вяло.
            body.AddForce(dir.normalized * (throwSpeed / Mathf.Sqrt(Mathf.Max(1f, body.mass))), ForceMode.VelocityChange);
        }

        void IgnorePlayer(bool ignore)
        {
            if (carried == null || player == null) return;
            var cc = player.GetComponent<CharacterController>();
            if (cc == null) return;
            foreach (var c in carried.GetComponentsInChildren<Collider>())
                Physics.IgnoreCollision(c, cc, ignore);
        }

        Vector3 HoldPoint()
        {
            var cam = Camera.main;
            if (dragging)
                return player.transform.position + Flat(player.transform.forward) * dragDistance;
            if (view != null && view.FirstPerson && cam != null)
                return cam.transform.position + cam.transform.forward * (holdDistance + 0.15f);
            return Chest + Flat(player.transform.forward) * holdDistance;
        }

        Quaternion HoldRotation() => Quaternion.LookRotation(Flat(player.transform.forward), Vector3.up);

        static float LowestPoint(Grabbable g)
        {
            float y = g.Body.worldCenterOfMass.y;
            foreach (var c in g.GetComponentsInChildren<Collider>())
                if (!c.isTrigger) y = Mathf.Min(y, c.bounds.min.y);
            return y;
        }

        static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
        }

        void FixedUpdate()
        {
            if (carried == null) return;
            if (joint == null || player == null)
            {
                // Сустав порвался (зацепили мебель) — предмет падает.
                IgnorePlayer(false);
                carried.Body.useGravity = carriedGravity;
                carried = null;
                Flash("Выскользнуло из рук");
                return;
            }
            hands.MovePosition(HoldPoint());
            hands.MoveRotation(HoldRotation());
            // Предмет застрял далеко за препятствием — отпускаем.
            if ((carried.Body.worldCenterOfMass - hands.position).sqrMagnitude > (dragging ? 2.5f * 2.5f : 1.6f * 1.6f)) Drop();
        }

        // ---------- Подсказки ----------

        void Flash(string text, float seconds = 2.5f)
        {
            flash = text;
            flashUntil = Time.unscaledTime + seconds;
        }

        string BuildPrompt()
        {
            if (carried != null)
                return dragging ? $"Тянете: {carried.title} — F отпустить" : $"В руках: {carried.title} — F положить, ЛКМ бросить";
            if (aimedItem != null)
            {
                string reason = aimedItem.BlockedReason;
                if (reason != null) return $"{Cap(aimedItem.title)} — {reason}";
                float m = aimedItem.Body.mass;
                if (aimedItem.Liftable) return $"F — взять: {aimedItem.title} ({FormatMass(m)})";
                if (aimedItem.Draggable) return $"F — тянуть: {aimedItem.title} ({m:0} кг, поднять нельзя)";
                return $"{Cap(aimedItem.title)} — {m:0} кг, не сдвинуть";
            }
            if (aimedUse != null)
            {
                string reason = aimedUse.BlockedReason;
                return reason != null ? $"{Cap(aimedUse.title)} — {reason}" : $"{Cap(aimedUse.title)}: E — {aimedUse.ActionText}";
            }
            return null;
        }

        static string FormatMass(float m) => m < 1f ? $"{m * 1000f:0} г" : $"{m:0.#} кг";
        static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1);

        void OnGUI()
        {
            if (!Active || PhotoMode.UiHidden) return;
            if (promptStyle == null)
            {
                promptStyle = UiStyle.Panel(15, TextAnchor.MiddleCenter);
                promptStyle.wordWrap = false;
                flashStyle = UiStyle.Panel(14, TextAnchor.MiddleCenter);
                flashStyle.wordWrap = false;
                flashStyle.normal.textColor = new Color(1f, 0.86f, 0.45f);
                crossStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
            }
            if (view != null && view.FirstPerson)
                GUI.Label(new Rect(Screen.width * 0.5f - 10f, Screen.height * 0.5f - 12f, 20f, 24f), "+", crossStyle);

            float y = Screen.height * 0.64f;
            if (!string.IsNullOrEmpty(prompt))
            {
                var size = promptStyle.CalcSize(new GUIContent(prompt));
                GUI.Label(new Rect((Screen.width - size.x) * 0.5f, y, size.x, size.y), prompt, promptStyle);
                y += size.y + 6f;
            }
            if (flash != null && Time.unscaledTime < flashUntil)
            {
                var size = flashStyle.CalcSize(new GUIContent(flash));
                GUI.Label(new Rect((Screen.width - size.x) * 0.5f, y, size.x, size.y), flash, flashStyle);
            }
        }
    }
}
