using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Village.CameraRig;
using Village.Core;
using Village.Debugging;
using Village.Life;

namespace Village.Menu
{
    /// <summary>Пункт экрана «Практики»: требование методички, что и где его показывает, как показать.</summary>
    public sealed class Practice
    {
        public string id;               // «2.3», «6–7.4» — уникальный
        public string number;           // номер практики для группировки: «2», «6–7»
        public string requirement;      // что требует методичка
        public string shows;            // чем это сделано в «Деревне»
        public string where;            // сцена / место
        public string how;              // клавиши и что нажать
        public string scene;            // сцена для кнопки «Показать» (null — без загрузки)
        public bool hasFocus;           // перелететь камерой (SimsCamera) к focus
        public Vector3 focus;           // мировые координаты
        public float distance = 60f;
        public string demoId;           // демо другой системы, см. PracticeCatalog.RegisterDemo
        public Action demo;             // встроенное демо (вызывается после загрузки и перелёта)

        public bool CanShow => scene != null || hasFocus || demo != null || demoId != null;
    }

    /// <summary>
    /// Экран «Практики» для защиты: все требования практик 1–16 (по трассировке PRD) с кнопкой «Показать» —
    /// она загружает нужную сцену, переносит камеру к месту и включает демо.
    /// <para>Расширение (интегратор и агенты этапов 4–7): демо подключается по строке-идентификатору, без правки
    /// этого файла — <c>PracticeCatalog.RegisterDemo("interior.fan", () => ...)</c> из любой системы
    /// (например, в Awake компонента сцены 02_House или в [RuntimeInitializeOnLoadMethod]). Если демо не
    /// зарегистрировано, «Показать» всё равно загрузит сцену и перенесёт камеру. Изменить пункт целиком —
    /// <c>PracticeCatalog.Edit("12–16.1", p => p.focus = ...)</c>, добавить — <c>PracticeCatalog.Add(new Practice{...})</c>.</para>
    /// Мировые координаты деревни = локальные карты + 768 по x и z (высоту подставляет камера).
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class PracticeCatalog
    {
        const float Map = 768f;
        static readonly Dictionary<string, Action> demos = new();
        static List<Practice> all;

        public static IReadOnlyList<Practice> All => all ??= Build();

        /// <summary>Подключить демо по идентификатору (повторная регистрация заменяет прежнюю).</summary>
        public static void RegisterDemo(string demoId, Action action) => demos[demoId] = action;
        public static void UnregisterDemo(string demoId) => demos.Remove(demoId);
        public static bool HasDemo(string demoId) => demoId != null && demos.ContainsKey(demoId);

        public static void Add(Practice p)
        {
            all ??= Build();
            all.Add(p);
        }

        public static bool Edit(string id, Action<Practice> edit)
        {
            foreach (var p in All)
                if (p.id == id) { edit(p); return true; }
            return false;
        }

        /// <summary>Кнопка «Показать»: сцена → перелёт камеры → демо.</summary>
        public static void Show(Practice p)
        {
            string scene = p.scene ?? UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            SceneActions.LoadThen(scene, () => Run(p));
        }

        static void Run(Practice p) => PracticeHighlight.Run(RunRoutine(p));

        static System.Collections.IEnumerator RunRoutine(Practice p)
        {
            PracticeHighlight.Clear();
            // Игрок в горнице, а показать надо место в деревне: сначала выйти на крыльцо (иначе выход
            // из горницы вернёт камеру к жителю уже после перелёта).
            if (p.hasFocus && Village.Interior.InteriorLink.PlayerInside)
            {
                Village.Characters.VillagerController.Controlled?.Release();
                float t0 = Time.unscaledTime;
                while ((Village.Interior.InteriorLink.PlayerInside ||
                        (Village.Interior.InteriorLink.Active != null && Village.Interior.InteriorLink.Active.Busy)) &&
                       Time.unscaledTime - t0 < 3f)
                    yield return null;
            }
            if (p.hasFocus && SimsCamera.Main != null)
            {
                if (SimsCamera.Main.FollowTarget != null) SimsCamera.Main.EndFollow();
                SimsCamera.Main.LookAt(p.focus, p.distance);
            }
            p.demo?.Invoke();
            if (p.demoId != null)
            {
                if (demos.TryGetValue(p.demoId, out var action)) action?.Invoke();
                else PhotoMode.Toast($"Практика {p.id}: демо «{p.demoId}» ещё не подключено — место показано");
            }
        }

        static Vector3 Local(float x, float z) => new(x + Map, 20f, z + Map);

        static Practice P(string id, string number, string requirement, string shows, string where, string how,
            string scene = null, Vector3? focus = null, float distance = 60f, string demoId = null, Action demo = null) => new()
        {
            id = id, number = number, requirement = requirement, shows = shows, where = where, how = how, scene = scene,
            hasFocus = focus.HasValue, focus = focus ?? default, distance = distance, demoId = demoId, demo = demo,
        };

        static List<Practice> Build()
        {
            // Горница (практики 8–11) показывается из деревни: 02_House догружается аддитивно, житель входит через портал.
            string lab = SceneNav.Lab, village = SceneNav.Village, house = SceneNav.Village;
            return new List<Practice>
            {
                P("1", "1", "Установить и настроить Unity, создать первый проект",
                    "Проект на Unity 6.7 LTS, шаблон URP 3D, аналитика выключена",
                    "Скриншоты Unity Hub и редактора — папка Screenshots/", "«Показать» открывает папку Screenshots",
                    demo: () => Application.OpenURL("file://" + Screenshots.Folder)),

                P("2.1", "2", "Куб → параллелепипед, сфера → эллипсоид, растянуть цилиндр и капсулу",
                    "Тюк сена (параллелепипед), кочан (эллипсоид), бочка (цилиндр), столб забора (капсула); в деревне те же примитивы — прокси-коллайдеры",
                    "Сцена 00_Lab", "Tab / ЛКМ — выбрать объект, видно его масштаб", lab),
                P("2.2", "2", "Площадка с видимыми тенями",
                    "Площадка лаборатории; в деревне — тени солнца на Terrain", "00_Lab, деревня", "Тени видны сразу", lab),
                P("2.3", "2", "Три типа света: Directional, Spot, Point — цвет, интенсивность, угол, дальность",
                    "Солнце, прожектор и фонарь с видимыми светильниками; в деревне — солнце/луна и фонари",
                    "00_Lab, панель света", "P — панель: цвет, интенсивность, угол, дальность", lab),
                P("2.4", "2", "≥ 3 камеры, каждая показывает свой источник света на своём дисплее; 4+ скриншота",
                    "Камеры «Солнце», «Прожектор», «Фонарь» на Display 1–3; без второго монитора — F1–F3 и сетка",
                    "00_Lab", "F1–F3 — камера на весь экран, F4 — общий вид, G — сетка 2×2, F5 — Display 1–3, F12 — снимок", lab),

                P("3.1", "3", "Скрипты Move, Scale, Rotate на C#; перемещение по вертикали; масштаб по осям; три скрипта на одном шаре",
                    "Шар игрока 1 с компонентами Move + Scale + Rotate",
                    "00_Lab", "WASD — двигать, PgUp/PgDn — вверх/вниз, 1/2, 3/4, 5/6 — масштаб X/Y/Z, X/Y/Z — вращение", lab),
                P("3.2", "3", "Управление WASD и стрелками, режим для двух игроков",
                    "Шар игрока 1 — WASD, шар игрока 2 — стрелки, оба двигаются одновременно", "00_Lab", "WASD и стрелки вместе", lab),

                P("4–5.1", "4–5", "Сцена города из бесплатных ассетов",
                    "Деревня 1,5 × 1,5 км: 35 дворов, ферма, ток, элеватор, железная дорога, взлётка; текстуры Poly Haven (CC0)",
                    "01_Village", "WASD/края — панорама, колесо — зум, Q/E — поворот", village, Local(110f, 0f), 150f),
                P("4–5.2", "4–5", "Коллайдеры Box, Sphere, Capsule, Mesh; Rigidbody Static/Dynamic/Kinematic; сквозь стены не пройти",
                    "Все постройки и ограды с коллайдерами, Mesh — только на упрощённых мешах; таблица типов в оверлее",
                    "01_Village, ферма", "F9 — оверлей коллайдеров; V — пройти жителем к стене", village, Local(-200f, 160f), 45f,
                    demo: () =>
                    {
                        var overlay = UnityEngine.Object.FindAnyObjectByType<ColliderOverlay>();
                        if (overlay != null) overlay.visible = true;
                    }),

                P("6–7.1", "6–7", "Динамические объекты (машины, люди) с реалистичным движением из кода",
                    "60 жителей с потребностями, NavMesh и анимацией; тракторы и грузовик по дорогам; скот и куры",
                    "01_Village, центр", "ЛКМ — выбрать жителя, ЛКМ по земле — идти, V — управлять", village, Local(100f, 0f), 35f),
                P("6–7.2", "6–7", "Префабы, Instantiate, Destroy, коллизии, Terrain.SetHeights, пул объектов, LOD",
                    "Пулы кур, яиц, зерна; LOD на всех моделях; котлован стройки — SetHeights (откат при выходе)",
                    "01_Village, северное поле", "F10 — счётчики; трактор начинает смену", village, Local(-35f, 300f), 70f,
                    demo: () => Village.Field.FieldTelemetry.FindMachine("k700-1")?.StartShiftNow()),
                P("6–7.3", "6–7", "Большой объект: поезд приходит, стоит, уходит",
                    "Грузовой поезд встаёт под трубу элеватора (±0,3 м), грузится зерном и уходит",
                    "01_Village, элеватор", "Поезд вызывается сразу (по расписанию — в 10:00)", village, Local(246f, 262f), 70f,
                    demo: () => TrainService.Instance?.ArriveNow()),
                P("6–7.4", "6–7", "Большой объект: самолёт взлетает и садится",
                    "Ан-2 взлетает с грунтовки, опрыскивает поле по ветру, садится и заруливает под навес",
                    "01_Village, взлётка", "Вылет по приказу (или меню у навеса)", village, Local(60f, -395f), 80f,
                    demo: LifeOrders.RequestAn2),
                P("6–7.5", "6–7", "Животные с реалистичным движением",
                    "Стадо по расписанию (дойка, луг, загон), стаи кур, гусей, овец (Burst + instancing)",
                    "01_Village, луг и ферма", "Днём стадо на лугу, утром и вечером — у коровника", village, Local(-150f, -200f), 70f),

                P("8–9.1", "8–9", "Портал в комнату; мебель, мелкие предметы — двигать, брать и носить",
                    "Портал в сенях дома игрока ведёт в горницу; мебель физическая, предметы берутся и переносятся",
                    "Горница (02_House) — вход через портал на крыльце дома игрока", "WASD — ходить, F — взять/тянуть, ЛКМ — бросить, E — действие, C — вид, H — шпаргалка", house, demoId: "interior.portal"),
                P("8–9.2", "8–9", "Выключатель на стене меняет освещение; портал обратно",
                    "Выключатель: люстра вкл/выкл, тёплый/холодный свет; портал из горницы во двор",
                    "Горница (02_House) — вход через портал на крыльце дома игрока", "E у выключателя", house, demoId: "interior.switch"),
                P("10–11.1", "10–11", "Вентилятор, двери шкафов, входные двери, жалюзи",
                    "Напольный вентилятор, шкаф и буфет с дверцами, входная дверь, жалюзи на окне",
                    "Горница (02_House) — вход через портал на крыльце дома игрока", "E — открыть/закрыть, G — вентилятор, J — жалюзи", house, demoId: "interior.doors"),
                P("10–11.2", "10–11", "Двери открываются клавишей; предметы из шкафа — только при открытой дверце",
                    "Закрытая дверца — физический барьер и подсказка «Сначала откройте шкаф»",
                    "Горница (02_House) — вход через портал на крыльце дома игрока", "E у шкафа, F — взять предмет", house, demoId: "interior.cabinet"),
                P("10–11.3", "10–11", "Вентилятор сдувает мелкие предметы со стола; жалюзи открываются клавишей",
                    "Зона ветра (триггер + сила по конусу) сдувает бумаги, нитки, стаканчики; J — жалюзи",
                    "Горница (02_House) — вход через портал на крыльце дома игрока", "G — скорость вентилятора, Shift+G — поворот, J — жалюзи", house, demoId: "interior.fan"),

                P("12–16.1", "12–16", "Стройплощадка: бульдозер, экскаватор, кран, грузовик с управлением с клавиатуры",
                    "Стройка нового коровника: бульдозер, экскаватор, автокран, самосвал — все управляемые",
                    "01_Village, зона «Стройка»", "ЛКМ по машине, F — сесть / выйти (Esc), Space — тормоз, C — вид из кабины", village, Local(-280f, -57f), 45f,
                    demoId: "construction.machines"),
                P("12–16.2", "12–16", "Сыпучие объекты (песок, камни, кирпичи); экскаватор насыпает грунт в кузов, бульдозер толкает",
                    "Песок и грунт — пул гранул; камни и кирпичи — отдельные Rigidbody; на ферме то же для зерна",
                    "01_Village, «Стройка», ток", "Ковш в кучу → в кузов самосвала; отвал бульдозера", village, Local(-275f, -70f), 35f,
                    demoId: "construction.bulk"),
                P("12–16.3", "12–16", "Сельхозтехника с орудиями, цикл поля",
                    "Тракторы с плугом, сеялкой, опрыскивателем; поле: вспахано → засеяно → всходы → созрело",
                    "01_Village, северное поле и машинный двор", "Тракторы сами сдают задом к орудию и цепляют его; демо — все стадии поля при ×10", village, Local(-35f, 390f), 120f,
                    demoId: "field.cycle"),
                P("13–16", "13–16", "Цифровой двойник с облачными вычислениями",
                    "Датчики сцены → облако → веб-панель и обратные команды (маршрут трактору из облака)",
                    "Веб-панель + 01_Village", "Открыть панель, отправить команду", village, Local(105f, 185f), 70f,
                    demoId: "twin.panel"),
            };
        }
    }
}
