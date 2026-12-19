using System.Collections;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.CameraRig;
using Village.Characters;
using Village.Construction;
using Village.Core;
using Village.Field;
using Village.Interior;
using Village.Twin;

namespace Village.Menu
{
    /// <summary>
    /// Демо практик 8–16 для кнопки «Показать» (экран «Практики»): регистрируются в <see cref="PracticeCatalog"/>
    /// по строковым id при каждом входе в игру.
    /// • interior.* — житель игрока входит в горницу через портал (горница догружается аддитивно — ждём её),
    ///   встаёт перед нужным предметом лицом к нему, предмет подсвечивается рамкой, демо включает его действие;
    /// • construction.* — машины стройки: всё сразу (экскаватор → самосвал, бульдозер, кран) или погрузка грунта;
    /// • field.cycle — все стадии северного поля при ×10;
    /// • twin.panel — статус двойника и адрес веб-панели (если сервер на связи — панель открывается в браузере).
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class PracticeDemos
    {
        /// <summary>Открывать веб-панель в браузере по «Показать» практики 13–16 (выключают автотесты).</summary>
        public static bool OpenPanelInBrowser = true;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Register()
        {
            PracticeCatalog.RegisterDemo("interior.portal", () => PracticeHighlight.Run(Interior("portal")));
            PracticeCatalog.RegisterDemo("interior.switch", () => PracticeHighlight.Run(Interior("switch")));
            PracticeCatalog.RegisterDemo("interior.doors", () => PracticeHighlight.Run(Interior("doors")));
            PracticeCatalog.RegisterDemo("interior.cabinet", () => PracticeHighlight.Run(Interior("cabinet")));
            PracticeCatalog.RegisterDemo("interior.fan", () => PracticeHighlight.Run(Interior("fan")));
            PracticeCatalog.RegisterDemo("construction.machines", () => ConstructionDemo(false));
            PracticeCatalog.RegisterDemo("construction.bulk", () => ConstructionDemo(true));
            PracticeCatalog.RegisterDemo("field.cycle", FieldDemo);
            PracticeCatalog.RegisterDemo("twin.panel", TwinDemo);
        }

        // ---------- Горница (8–11) ----------

        static IEnumerator Interior(string what)
        {
            float t0 = Time.unscaledTime;
            while ((InteriorLink.Active == null || !InteriorLink.Active.Ready) && Time.unscaledTime - t0 < 20f) yield return null;
            var link = InteriorLink.Active;
            if (link == null || !link.Ready)
            {
                PhotoMode.Toast("Горница не загружена: соберите 02_House (меню «Деревня/5») и деревню", 6f);
                yield break;
            }
            if (!InteriorLink.PlayerInside)
            {
                t0 = Time.unscaledTime;
                while (!link.EnterNow() && Time.unscaledTime - t0 < 5f) yield return null;
            }
            t0 = Time.unscaledTime;
            while ((!InteriorLink.PlayerInside || link.Busy) && Time.unscaledTime - t0 < 10f) yield return null;
            var v = link.Inside;
            var room = link.Room;
            if (!InteriorLink.PlayerInside || v == null || room == null)
            {
                PhotoMode.Toast("Не удалось войти в горницу — шагните в резную раму на крыльце (V — управлять жителем)", 6f);
                yield break;
            }
            var scene = room.gameObject.scene;

            Transform target = null;
            string label = null, hint = null;
            float distance = 1.6f;
            switch (what)
            {
                case "portal":
                {
                    var item = Pick(Find<Grabbable>(scene), g => g.container == null && g.Body != null && g.Body.mass <= Grabbable.MaxLiftMass);
                    target = item != null ? item.transform : room.exitPortal.transform;
                    label = item != null ? $"{item.title}: F — взять, ЛКМ — бросить" : "Портал во двор";
                    hint = "Практика 8–9: вошли в горницу через портал на крыльце. F — взять / тянуть мебель, ЛКМ — бросить; " +
                           "портал в сенях ведёт обратно во двор. H — шпаргалка";
                    distance = 1.1f;
                    break;
                }
                case "switch":
                {
                    var sw = Pick(Find<LightSwitch>(scene));
                    if (sw != null)
                    {
                        target = sw.transform;
                        sw.Interact();
                        label = $"Выключатель: E — дальше ({LightSwitch.ModeNames[sw.Mode]})";
                    }
                    hint = "Практика 8–9: выключатель у двери — E по кругу: выкл → тёплый → холодный → + лампа. Портал в сенях — обратно во двор";
                    distance = 1.2f;
                    break;
                }
                case "doors":
                {
                    var cabinetDoors = new HashSet<HingedDoor>();
                    foreach (var c in Find<Cabinet>(scene))
                        if (c.doors != null) foreach (var d in c.doors) if (d != null) cabinetDoors.Add(d);
                    var door = Pick(Find<HingedDoor>(scene), d => !cabinetDoors.Contains(d));
                    if (door != null)
                    {
                        target = door.transform;
                        if (!door.open) door.Interact();
                        label = "Дверь в сени: E — открыть/закрыть";
                    }
                    var blinds = Pick(Find<Blinds>(scene));
                    if (blinds != null) blinds.Interact();
                    hint = "Практика 10–11: двери (E), дверцы шкафа и буфета (E), жалюзи (J), вентилятор (G) — всё на клавишах";
                    distance = 1.8f;
                    break;
                }
                case "cabinet":
                {
                    var cab = Pick(Find<Cabinet>(scene));
                    if (cab != null)
                    {
                        target = cab.body != null ? cab.body : cab.transform;
                        label = cab.IsOpen ? $"{cab.title}: F — взять предмет" : $"{cab.title}: E — открыть, F по предмету — «Сначала откройте шкаф»";
                    }
                    hint = "Практика 10–11: закрытая дверца — физический барьер; предмет берётся только при открытой дверце";
                    distance = 1.5f;
                    break;
                }
                case "fan":
                {
                    var fan = Pick(Find<FloorFan>(scene));
                    if (fan != null)
                    {
                        target = fan.transform;
                        fan.SetSpeed(3);
                        label = "Вентилятор: G — скорость, Shift+G — поворот";
                    }
                    hint = "Практика 10–11: зона ветра (триггер + сила по конусу) сдувает бумаги и стаканчики со стола; J — жалюзи";
                    distance = 1.7f;
                    break;
                }
            }
            if (target != null)
            {
                StandFacing(v, target, room, distance);
                PracticeHighlight.Show(target, label, 12f);
            }
            if (hint != null) PhotoMode.Toast(hint, 8f);
        }

        static List<T> Find<T>(UnityEngine.SceneManagement.Scene scene) where T : Component
        {
            var list = new List<T>();
            foreach (var c in Object.FindObjectsByType<T>())
                if (c.gameObject.scene == scene) list.Add(c);
            list.Sort((a, b) => string.CompareOrdinal(a.name, b.name));       // одинаковый выбор от запуска к запуску
            return list;
        }

        static T Pick<T>(List<T> list, System.Predicate<T> ok = null) where T : Component
        {
            foreach (var x in list) if (ok == null || ok(x)) return x;
            return null;
        }

        static Vector3 Center(Transform t)
        {
            var rs = t.GetComponentsInChildren<Renderer>();
            if (rs.Length == 0) return t.position;
            var b = rs[0].bounds;
            for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
            return b.center;
        }

        /// <summary>
        /// Поставить жителя в distance м от предмета со стороны комнаты и на 1,1 м вбок, лицом к стене с предметом:
        /// n = norm(o − c) в плоскости XZ (c — центр предмета, o — центр горницы), p = c + d·n + 1,1·(up × n),
        /// взгляд — −n. Камера от 3-го лица стоит за спиной и видит предмет сбоку от жителя, а не за ним.
        /// </summary>
        static void StandFacing(VillagerController v, Transform target, HouseRoom room, float distance)
        {
            var cc = v.GetComponent<CharacterController>();
            if (cc == null) return;
            room.view?.SetFirstPerson(false);
            Vector3 c = Center(target);
            Vector3 n = room.bounds.center - c;
            n.y = 0f;
            if (n.sqrMagnitude < 1e-4f) n = -target.forward;
            n.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, n);
            Vector3 p = c + n * distance + side * 1.1f;
            var b = room.bounds;
            p.x = Mathf.Clamp(p.x, b.min.x + 0.5f, b.max.x - 0.5f);
            p.z = Mathf.Clamp(p.z, b.min.z + 0.5f, b.max.z - 0.5f);
            p.y = v.transform.position.y;
            bool was = cc.enabled;
            cc.enabled = false;
            v.transform.SetPositionAndRotation(p, Quaternion.LookRotation(-n, Vector3.up));
            cc.enabled = was;
            Physics.SyncTransforms();
            SimsCamera.Main?.BeginFollow(v.transform);
        }

        // ---------- Стройка (12–16) ----------

        static void ConstructionDemo(bool bulk)
        {
            var site = ConstructionSite.Instance;
            if (site == null) { PhotoMode.Toast("На сцене нет стройки"); return; }
            if (ConstructionMachine.Driven != null) ConstructionMachine.Driven.ExitDriving();
            if (bulk)
            {
                site.DemoExcavatorLoad();
                if (site.excavator != null)
                {
                    SimsCamera.Main?.LookAt(site.excavator.transform.position, 28f);
                    PracticeHighlight.Show(site.excavator.transform, "Экскаватор: ковш грунта → кузов самосвала", 10f);
                }
                PhotoMode.Toast("Практика 12–16: грунт — пул гранул (≤150 тел), кирпичи — отдельные Rigidbody; ЛКМ по машине, F — сесть", 8f);
            }
            else
            {
                site.RunAllDemo();
                PhotoMode.Toast("Практика 12–16: экскаватор грузит самосвал, бульдозер двигает кучу, кран переносит поддон. ЛКМ по машине, F — сесть, C — вид из кабины", 8f);
            }
        }

        // ---------- Поле ----------

        static void FieldDemo()
        {
            var field = FieldCycle.Find("north");
            if (field == null) { PhotoMode.Toast("На сцене нет северного поля"); return; }
            field.RunAllStagesDemo();
            PhotoMode.Toast("Практика 12–16: поле проходит все стадии при ×10 — вспашка → посев → всходы → созрело → уборка", 8f);
        }

        // ---------- Цифровой двойник ----------

        static void TwinDemo()
        {
            var client = TwinClient.Instance;
            if (client == null) { PhotoMode.Toast("На сцене нет клиента двойника"); return; }
            string url = client.ServerUrl + "/";
            if (client.Online)
            {
                if (OpenPanelInBrowser) Application.OpenURL(url);
                PhotoMode.Toast($"Двойник на связи: веб-панель {url} — команды (×3, поезд, маршрут трактору) приходят в сцену < 2 с", 10f);
            }
            else
            {
                PhotoMode.Toast($"Двойник офлайн (демо без сервера). Запустите: python3 DigitalTwin/demo_server.py --port 8780, " +
                                $"панель {url} (адрес — twin.json)", 10f);
            }
        }
    }
}
