using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem;
using Village.Ambience;
using Village.CameraRig;
using Village.Construction;
using Village.Core;
using Village.Life;
using Village.Menu;
using Village.Transforms;

namespace Village.Characters
{
    /// <summary>
    /// Ввод в режиме обзора деревни (как в Sims):
    /// ЛКМ по жителю — выбрать; при выбранном жителе ЛКМ по умному объекту, корове или другому жителю —
    /// круговое меню действий (недоступные — серым с причиной); ЛКМ по земле — идти туда, Shift+ЛКМ — в очередь;
    /// ПКМ — закрыть меню / отменить последнюю команду; Tab — следующий член семьи; Space — пауза, +/- — скорость;
    /// V — прямое управление выбранным жителем; Esc — выйти из управления / закрыть меню / снять выбор,
    /// а если нечего закрывать — меню паузы (<see cref="PauseMenu"/>); F6 — следующая погода (демо).
    /// Пока открыта пауза, ввод мира не обрабатывается.
    /// </summary>
    public sealed class VillageControls : MonoBehaviour
    {
        static readonly ProfilerMarker Marker = new("Life.Controls");

        public VillagerController defaultVillager;

        /// <summary>Пункт кругового меню: подпись, причина недоступности (null — доступен) и что сделать.</summary>
        sealed class PieItem
        {
            public string label, reason;
            public System.Action run;
        }

        readonly List<PieItem> pie = new();
        bool pieOpen;
        Vector2 pieCenter;          // в координатах GUI (y вниз)
        string pieTitle = "";
        // NonSerialized: иначе перезагрузка домена при входе в Play Mode восстановит стиль пустым (не null),
        // ленивая инициализация его не пересоздаст — текст без фона и цвета.
        [System.NonSerialized] GUIStyle box, itemStyle, disabledStyle, titleStyle;

        void Start()
        {
            if (defaultVillager != null)
            {
                SimsCamera.Main?.LookAt(defaultVillager.transform.position, 30f);
                var v = defaultVillager.GetComponent<Villager>();
                if (v != null) Villager.Select(v);
                else SelectableObject.Select(defaultVillager.GetComponent<SelectableObject>());
            }
        }

        void Update()
        {
            using (Marker.Auto())
            {
                if (PauseMenu.IsOpen)
                {
                    pieOpen = false;
                    return;
                }
                var kb = Keyboard.current;
                var mouse = Mouse.current;
                var controlled = VillagerController.Controlled;
                var selected = Villager.Selected;

                if (kb != null) Keys(kb, controlled, selected);
                controlled = VillagerController.Controlled;
                selected = Villager.Selected;
                // За рулём машины стройки мышь — только обзор камеры (ПКМ): клики по жителям не обрабатываются.
                if (mouse == null || controlled != null || ConstructionMachine.Driven != null) return;

                bool overUi = UiInput.PointerOverUi();
                if (mouse.rightButton.wasPressedThisFrame && !overUi)
                {
                    if (pieOpen) pieOpen = false;
                    else if (selected != null)
                    {
                        if (selected.queue.Count > 0) selected.CancelQueued(selected.queue.Count - 1);
                        else if (selected.CurrentIsOrder) selected.CancelCurrent();
                    }
                }

                if (mouse.leftButton.wasPressedThisFrame && !overUi)
                {
                    if (pieOpen) { pieOpen = false; return; }        // клик мимо меню только закрывает его
                    if (SimsCamera.Main != null && SimsCamera.Main.RaycastMouse(out var hit))
                        Click(hit, selected, kb != null && kb.shiftKey.isPressed, mouse.position.ReadValue());
                }
            }
        }

        void Keys(Keyboard kb, VillagerController controlled, Villager selected)
        {
            if (kb.escapeKey.wasPressedThisFrame)
            {
                // Esc уже забран (выход из машины в ConstructionMachine.Update) или забирается здесь.
                if (SceneNav.EscapeConsumed) return;
                if (ConstructionMachine.Driven != null) { ConstructionMachine.Driven.ExitDriving(); SceneNav.ConsumeEscape(); }
                else if (pieOpen) { pieOpen = false; SceneNav.ConsumeEscape(); }
                else if (controlled != null) { controlled.Release(); SceneNav.ConsumeEscape(); }
                else if (selected != null) { Villager.Select(null); SceneNav.ConsumeEscape(); }
                // Иначе Esc не забираем: в LateUpdate его увидит PauseMenu и откроет паузу.
                return;
            }

            if (kb.f6Key.wasPressedThisFrame && Weather.Instance != null)
            {
                Weather.Instance.Cycle();
                PhotoMode.Toast("Погода: " + Weather.Name(Weather.Instance.Kind));
            }

            // За рулём машины стройки: WASD/Space/C/F — у машины; здесь остаются только скорость времени (+/-).
            if (ConstructionMachine.Driven != null)
            {
                SpeedKeys(kb);
                return;
            }

            if (kb.vKey.wasPressedThisFrame)
            {
                pieOpen = false;
                if (controlled != null) { controlled.Release(); return; }
                var villager = selected != null ? selected.GetComponent<VillagerController>() : null;
                if (villager == null && SelectableObject.Current != null) villager = SelectableObject.Current.GetComponent<VillagerController>();
                if (villager == null) villager = defaultVillager;
                if (villager != null) villager.TakeControl();
                return;
            }

            if (controlled != null) return;                     // WASD/Space/Shift заняты персонажем

            if (kb.tabKey.wasPressedThisFrame)
            {
                var next = Population.NextFamily(selected, kb.shiftKey.isPressed ? -1 : 1);
                if (next != null)
                {
                    Villager.Select(next);
                    SimsCamera.Main?.FlyTo(next.transform.position);
                }
            }
            if (kb.spaceKey.wasPressedThisFrame) GameClock.TogglePause();
            SpeedKeys(kb);
        }

        static void SpeedKeys(Keyboard kb)
        {
            if (kb.equalsKey.wasPressedThisFrame || kb.numpadPlusKey.wasPressedThisFrame)
                GameClock.SetSpeed(Mathf.Max(1, GameClock.SpeedIndex + 1));
            if (kb.minusKey.wasPressedThisFrame || kb.numpadMinusKey.wasPressedThisFrame)
                GameClock.SetSpeed(GameClock.SpeedIndex - 1);
        }

        void Click(RaycastHit hit, Villager selected, bool shift, Vector2 screen)
        {
            var villager = hit.collider.GetComponentInParent<Villager>();
            var smart = villager == null ? hit.collider.GetComponentInParent<SmartObject>() : null;

            if (villager != null)
            {
                if (selected == null || villager == selected) Villager.Select(villager);
                else OpenVillagerPie(selected, villager, screen);
                return;
            }

            if (smart != null)
            {
                if (selected == null) SelectableObject.Select(hit.collider.GetComponentInParent<SelectableObject>());
                OpenObjectPie(selected, smart, screen);
                return;
            }

            if (selected == null)
            {
                SelectableObject.Select(hit.collider.GetComponentInParent<SelectableObject>());
                return;
            }

            // Земля (или предмет без действий) — идти туда.
            if (!NavAreas.Snap(hit.point, out var point, 3f))
            {
                PhotoMode.Toast("Туда не пройти");
                return;
            }
            if (selected.CurrentState == Villager.State.Controlled) return;
            if (shift)
            {
                if (!selected.Enqueue(ActionCatalog.GoTo, null, point)) PhotoMode.Toast("Очередь полна (до 6 действий)");
            }
            else selected.OrderNow(ActionCatalog.GoTo, null, point);
        }

        // ---------- Круговое меню ----------

        void OpenObjectPie(Villager selected, SmartObject obj, Vector2 screen)
        {
            pie.Clear();
            foreach (var a in obj.Actions)
            {
                var action = a;
                string reason = selected == null ? "сначала выберите жителя" : selected.WhyNot(action, obj);
                pie.Add(new PieItem { label = action.name, reason = reason, run = () => Order(selected, action, obj, null) });
            }
            if (obj.kind == SmartKind.Hangar)
            {
                pie.Add(new PieItem
                {
                    label = "Вылет Ан-2",
                    reason = LifeOrders.An2Available ? null : "самолёт не готов",
                    run = () =>
                    {
                        LifeOrders.RequestAn2();
                        PhotoMode.Toast("Ан-2: приказ на вылет передан");
                    },
                });
            }
            if (pie.Count == 0) pie.Add(new PieItem { label = "Нет действий", reason = "", run = null });
            Open(obj.title, screen);
        }

        void OpenVillagerPie(Villager selected, Villager other, Vector2 screen)
        {
            pie.Clear();
            foreach (var a in ActionCatalog.Social)
            {
                var action = a;
                string reason = selected.WhyNot(action, null);
                if (reason == null && other.CurrentState == Villager.State.Controlled) reason = "под управлением";
                if (reason == null && other.Hidden) reason = "в доме";
                pie.Add(new PieItem { label = action.name, reason = reason, run = () => Order(selected, action, null, other) });
            }
            pie.Add(new PieItem { label = "Выбрать: " + other.displayName, reason = null, run = () => Villager.Select(other) });
            Open(other.displayName, screen);
        }

        static void Order(Villager v, ActionDef action, SmartObject obj, Villager with)
        {
            if (v == null) return;
            if (!v.Enqueue(action, obj, default, with)) PhotoMode.Toast("Очередь полна (до 6 действий)");
        }

        void Open(string title, Vector2 screen)
        {
            pieTitle = title;
            pieCenter = new Vector2(screen.x, Screen.height - screen.y);
            pieOpen = true;
        }

        /// <summary>
        /// Пункты по кругу: i-й на угле φ_i = −90° + 360°·i/n (первый — сверху), центр кнопки —
        /// c + R·(cos φ, sin φ). Радиус растёт с числом пунктов, чтобы кнопки не налезали.
        /// </summary>
        void DrawPie()
        {
            int n = pie.Count;
            const float w = 176f, h = 26f, hDisabled = 38f;
            float radius = Mathf.Clamp(50f + n * 14f, 80f, 170f);
            // Меню не вылезает за край экрана: сдвигаем центр.
            var c = new Vector2(
                Mathf.Clamp(pieCenter.x, radius + w * 0.5f + 4f, Screen.width - radius - w * 0.5f - 4f),
                Mathf.Clamp(pieCenter.y, radius + hDisabled + 4f, Screen.height - radius - hDisabled - 4f));

            var titleSize = titleStyle.CalcSize(new GUIContent(pieTitle));
            var titleRect = new Rect(c.x - titleSize.x * 0.5f, c.y - titleSize.y * 0.5f, titleSize.x, titleSize.y);
            GUI.Label(titleRect, pieTitle, titleStyle);
            if (Event.current.type == EventType.Repaint) UiInput.Block(titleRect);

            for (int i = 0; i < n; i++)
            {
                var item = pie[i];
                float phi = (-90f + 360f * i / n) * Mathf.Deg2Rad;
                bool enabled = item.reason == null && item.run != null;
                float ih = enabled ? h : hDisabled;
                var r = new Rect(c.x + Mathf.Cos(phi) * radius - w * 0.5f, c.y + Mathf.Sin(phi) * radius - ih * 0.5f, w, ih);
                if (Event.current.type == EventType.Repaint) UiInput.Block(r);
                if (enabled)
                {
                    if (GUI.Button(r, item.label, itemStyle))
                    {
                        pieOpen = false;
                        item.run();
                        return;
                    }
                }
                else
                {
                    string text = string.IsNullOrEmpty(item.reason) ? item.label : item.label + "\n(" + item.reason + ")";
                    GUI.Label(r, text, disabledStyle);
                }
            }
        }

        void OnGUI()
        {
            if (PhotoMode.UiHidden || PauseMenu.IsOpen) return;
            if (box == null)
            {
                box = UiStyle.Panel(13);
                itemStyle = new GUIStyle(GUI.skin.button) { fontSize = 13, wordWrap = true };
                disabledStyle = UiStyle.Panel(11, TextAnchor.MiddleCenter);
                disabledStyle.normal.textColor = new Color(0.62f, 0.62f, 0.6f);
                disabledStyle.padding = new RectOffset(4, 4, 2, 2);
                titleStyle = UiStyle.Panel(14, TextAnchor.MiddleCenter);
                titleStyle.wordWrap = false;
                titleStyle.fontStyle = FontStyle.Bold;
            }
            if (pieOpen && VillagerController.Controlled == null) DrawPie();
            // За рулём подсказку по клавишам машины рисует ConstructionSite (внизу по центру).
            if (ConstructionMachine.Driven != null) return;

            string text = VillagerController.Controlled != null
                ? "Прямое управление — WASD ходьба, Shift бег, Space прыжок, ПКМ обзор, колесо зум, V/Esc выход"
                : "ЛКМ — выбрать / идти / меню действий, Shift+ЛКМ — в очередь, ПКМ — отмена, Tab — семья, V — управлять, F — сесть в выбранную машину стройки\n" +
                  "WASD/края — панорама, Q/E — поворот, колесо — зум, СКМ — орбита, двойной клик — перелёт\n" +
                  "Space — стоп времени, +/- — скорость, F5/F8 — сохранить/загрузить, F6 — погода, F9 — коллайдеры, F10 — FPS (Shift+F10 — замер), F12 — фото, Esc — пауза";
            // Высота по тексту: длинная первая строка переносится, фиксированные 64 px обрезали последнюю строку.
            var rect = new Rect(10, 10, 640, 0);
            rect.height = box.CalcHeight(new GUIContent(text), rect.width);
            GUI.Box(rect, text, box);
            if (Event.current.type == EventType.Repaint) UiInput.Block(rect);
        }
    }
}
