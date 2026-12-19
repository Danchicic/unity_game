using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;

namespace Village.Life
{
    public enum Need { Hunger, Energy, Hygiene, Social, Fun, Duty }

    public enum Role
    {
        Adult, Pensioner, Child, Milkmaid, Herder, Mechanic, PoultryKeeper, Builder,
        Shopkeeper, Postman, Medic, TrainDriver, Pilot,
    }

    public enum SmartKind
    {
        House, Well, Woodpile, Garden, Coop, Banya, Bench, Shop, Club, Fap, Post, NoticeBoard, Pump, BusStop,
        MilkingBlock, CalfShed, Cowshed, Manure, HayBarn, Pasture, Pigsty, Sheepfold, Stable, PoultryHouse,
        Workshop, FuelStation, GrainFloor, WeighHouse, Construction, Fishing, Hangar, Playground, Cow, Gate,
    }

    public enum ActionEffect { None, Sleep, Eat, ChopWood, FeedChickens, CollectEggs, Milk, Excavate, Fish, Mail, Chat, Pet }

    /// <summary>Действие «умного объекта»: что закрывает (прибавка к потребностям за всё действие), кто и когда может.</summary>
    public sealed class ActionDef
    {
        public string name, bubble;
        public float minutes;
        public readonly float[] gains = new float[6];
        public Role[] roles;            // null — кто угодно
        public float from = 0f, to = 24f;
        public float from2 = -1f, to2 = -1f;
        public bool indoors, ownerOnly, sleep, job;
        public ActionEffect effect;

        public bool AllowedFor(Role role)
        {
            if (roles == null) return true;
            foreach (var r in roles) if (r == role) return true;
            return false;
        }

        public bool InWindow() =>
            GameClock.InWindow(from, to) || (from2 >= 0f && GameClock.InWindow(from2, to2));
    }

    /// <summary>Каталог действий по видам объектов (PRD, «Круговое меню взаимодействий»). Неизменяемые данные — сброс статики не нужен.</summary>
    [NoAutoStaticsCleanup]
    public static partial class ActionCatalog
    {
        static readonly Dictionary<SmartKind, ActionDef[]> table = new();
        static readonly ActionDef[] none = new ActionDef[0];

        public static readonly ActionDef GoTo = A("Идти сюда", "Иду", 0);
        public static readonly ActionDef Chat = A("Поболтать", "Болтает", 15, social: 45, fun: 10, effect: ActionEffect.Chat);
        public static readonly ActionDef Greet = A("Поздороваться", "Здоровается", 3, social: 12, effect: ActionEffect.Chat);
        public static readonly ActionDef Gossip = A("Посплетничать", "Сплетничает", 25, social: 55, fun: 15, effect: ActionEffect.Chat);
        public static readonly ActionDef DeliverMail = A("Принести письмо", "Почта!", 3, duty: 12, social: 6);
        public static readonly ActionDef Stroll = A("Прогуляться", "Гуляет", 10, fun: 8);
        public static readonly ActionDef Invite = A("Позвать в гости", "Зовёт в гости", 20, social: 35, fun: 15, effect: ActionEffect.Chat);
        public static readonly ActionDef AskHelp = A("Попросить помочь", "Просит помочь", 10, social: 15, duty: 15, effect: ActionEffect.Chat);
        public static readonly ActionDef BorrowTool = A("Одолжить инструмент", "Просит инструмент", 5, social: 8, duty: 8, effect: ActionEffect.Chat);
        public static readonly ActionDef Quarrel = A("Поругаться", "Ругается!", 8, social: -15, fun: 10, effect: ActionEffect.Chat);
        public static readonly ActionDef MakeUp = A("Помириться", "Мирится", 10, social: 30, fun: 5, effect: ActionEffect.Chat);

        /// <summary>Пункты кругового меню над другим жителем (PRD, «Круговое меню взаимодействий»).</summary>
        public static readonly ActionDef[] Social = { Greet, Chat, Gossip, Invite, AskHelp, BorrowTool, Quarrel, MakeUp };

        static readonly Role[] Adults = { Role.Adult, Role.Pensioner, Role.Milkmaid, Role.Herder, Role.Mechanic, Role.PoultryKeeper, Role.Builder, Role.Shopkeeper, Role.Postman, Role.Medic, Role.TrainDriver, Role.Pilot };
        static readonly Role[] Kids = { Role.Child };

        public static ActionDef[] For(SmartKind kind) => table.TryGetValue(kind, out var list) ? list : none;

        static ActionCatalog()
        {
            table[SmartKind.House] = new[]
            {
                A("Поесть", "Обедает", 30, hunger: 70, fun: 5, indoors: true, owner: true, effect: ActionEffect.Eat),
                A("Поспать", "Спит", 420, energy: 100, indoors: true, owner: true, sleep: true, effect: ActionEffect.Sleep),
                A("Посмотреть телевизор", "Смотрит ТВ", 60, fun: 45, energy: 6, indoors: true, owner: true, from: 16f, to: 23.5f),
                A("Умыться", "Умывается", 10, hygiene: 40, indoors: true, owner: true),
                A("Позвонить по телефону", "Звонит", 15, social: 30, indoors: true, owner: true),
                A("Сделать уроки", "Учит уроки", 45, duty: 30, fun: -5, indoors: true, owner: true, roles: Kids, from: 14f, to: 20f),
            };
            table[SmartKind.Well] = new[]
            {
                A("Набрать воды", "Набирает воду", 10, duty: 18, roles: Adults, owner: true, job: true),
                A("Умыться у колодца", "Умывается", 8, hygiene: 30, owner: true),
            };
            table[SmartKind.Woodpile] = new[] { A("Наколоть дров", "Колет дрова", 40, duty: 40, energy: -10, fun: 5, roles: Adults, owner: true, job: true, effect: ActionEffect.ChopWood) };
            table[SmartKind.Garden] = new[]
            {
                A("Вскопать грядку", "Копает", 45, duty: 40, energy: -10, roles: Adults, owner: true, job: true),
                A("Полить огород", "Поливает", 25, duty: 28, roles: Adults, owner: true, job: true, from: 6f, to: 11f, from2: 17f, to2: 21.5f),
                A("Прополоть", "Полет грядки", 40, duty: 32, roles: Adults, owner: true, job: true),
                A("Собрать урожай", "Собирает урожай", 30, duty: 22, fun: 10, owner: true, job: true),
            };
            table[SmartKind.Coop] = new[]
            {
                A("Насыпать зерно курам", "Кормит кур", 10, duty: 26, owner: true, job: true, from: 6f, to: 20f, effect: ActionEffect.FeedChickens),
                A("Собрать яйца", "Собирает яйца", 10, duty: 20, fun: 5, owner: true, job: true, from: 9f, to: 20.5f, effect: ActionEffect.CollectEggs),
            };
            table[SmartKind.Banya] = new[] { A("Попариться в бане", "Парится", 90, hygiene: 100, fun: 25, energy: 10, indoors: true, owner: true, roles: Adults, from: 16f, to: 22.5f) };
            table[SmartKind.Bench] = new[] { A("Посидеть на лавочке", "Отдыхает", 40, energy: 15, social: 18, fun: 12, effect: ActionEffect.Chat) };
            table[SmartKind.Shop] = new[]
            {
                A("Купить хлеб и продукты", "В магазине", 15, hunger: 25, social: 15, duty: 10, from: 8f, to: 20f),
                A("Работать в магазине", "Торгует", 240, duty: 80, social: 25, roles: new[] { Role.Shopkeeper }, job: true, from: 7.5f, to: 20f),
                A("Домино у магазина", "Играет в домино", 60, fun: 45, social: 30, roles: new[] { Role.Pensioner, Role.Adult }, from: 11f, to: 20f),
            };
            table[SmartKind.Club] = new[]
            {
                A("Сходить в клуб", "В клубе", 90, fun: 55, social: 45, indoors: true, from: 18f, to: 23.5f),
                A("Кружок в клубе", "В кружке", 60, fun: 45, social: 25, indoors: true, roles: Kids, from: 13f, to: 18f),
            };
            table[SmartKind.Fap] = new[]
            {
                A("Сходить к фельдшеру", "У фельдшера", 20, hygiene: 15, social: 10, indoors: true, roles: new[] { Role.Pensioner, Role.Adult }, from: 9f, to: 16f),
                A("Приём в ФАП", "Принимает", 240, duty: 80, social: 15, indoors: true, roles: new[] { Role.Medic }, job: true, from: 8f, to: 17f),
            };
            table[SmartKind.Post] = new[]
            {
                A("Зайти на почту", "На почте", 15, social: 18, indoors: true, from: 9f, to: 17f),
                A("Разнести почту", "Берёт почту", 20, duty: 30, indoors: true, roles: new[] { Role.Postman }, job: true, from: 9f, to: 16f, effect: ActionEffect.Mail),
            };
            table[SmartKind.NoticeBoard] = new[] { A("Почитать объявления", "Читает", 5, fun: 10, social: 6) };
            table[SmartKind.Pump] = new[] { A("Набрать воды на колонке", "Набирает воду", 10, duty: 12, social: 6, roles: Adults) };
            table[SmartKind.BusStop] = new[] { A("Подождать автобус", "Ждёт автобус", 20, social: 15, roles: Kids, from: 7f, to: 9f) };
            table[SmartKind.MilkingBlock] = new[]
            {
                A("Подоить коров", "Доит коров", 75, duty: 75, roles: new[] { Role.Milkmaid }, job: true, from: 4.5f, to: 6.5f, from2: 18.5f, to2: 20.5f, effect: ActionEffect.Milk),
            };
            table[SmartKind.CalfShed] = new[] { A("Покормить телят", "Кормит телят", 60, duty: 45, roles: new[] { Role.Milkmaid }, job: true, from: 7f, to: 18f) };
            table[SmartKind.Cowshed] = new[] { A("Убрать в коровнике", "Убирает", 60, duty: 45, energy: -8, roles: new[] { Role.Milkmaid, Role.Herder }, job: true, from: 7f, to: 18f) };
            table[SmartKind.Manure] = new[] { A("Убрать навоз", "Чистит навоз", 60, duty: 45, energy: -10, hygiene: -15, roles: new[] { Role.Herder }, job: true, from: 7f, to: 18f) };
            table[SmartKind.HayBarn] = new[] { A("Раздать сено", "Носит сено", 45, duty: 38, roles: new[] { Role.Herder, Role.Milkmaid }, job: true, from: 7f, to: 19f) };
            table[SmartKind.Pasture] = new[] { A("Пасти стадо", "Пасёт стадо", 180, duty: 75, fun: 10, roles: new[] { Role.Herder }, job: true, from: 8f, to: 15f) };
            table[SmartKind.Pigsty] = new[] { A("Покормить свиней", "Кормит свиней", 30, duty: 32, roles: new[] { Role.Herder, Role.PoultryKeeper }, job: true, from: 7f, to: 19f) };
            table[SmartKind.Sheepfold] = new[] { A("Покормить овец", "Кормит овец", 30, duty: 32, roles: new[] { Role.Herder }, job: true, from: 7f, to: 19f) };
            table[SmartKind.Stable] = new[] { A("Почистить лошадей", "Чистит лошадей", 40, duty: 28, fun: 15, roles: new[] { Role.Herder, Role.Adult }, job: true, from: 8f, to: 19f) };
            table[SmartKind.PoultryHouse] = new[]
            {
                A("Покормить птицу", "Кормит птицу", 45, duty: 48, roles: new[] { Role.PoultryKeeper }, job: true, from: 6f, to: 19f),
                A("Собрать яйца в птичнике", "Собирает яйца", 40, duty: 40, roles: new[] { Role.PoultryKeeper }, job: true, from: 9f, to: 17f, effect: ActionEffect.CollectEggs),
            };
            table[SmartKind.Workshop] = new[] { A("Ремонт техники", "Чинит технику", 180, duty: 75, roles: new[] { Role.Mechanic }, job: true, from: 8f, to: 17f) };
            table[SmartKind.FuelStation] = new[] { A("Заправить технику", "Заправляет", 30, duty: 25, roles: new[] { Role.Mechanic }, job: true, from: 8f, to: 17f) };
            table[SmartKind.GrainFloor] = new[] { A("Ворошить зерно", "Ворошит зерно", 90, duty: 55, energy: -8, roles: new[] { Role.Mechanic, Role.Adult }, job: true, from: 8f, to: 18f) };
            table[SmartKind.WeighHouse] = new[] { A("Дежурство на весовой", "На весовой", 180, duty: 70, roles: new[] { Role.TrainDriver }, job: true, from: 8f, to: 18f) };
            table[SmartKind.Construction] = new[]
            {
                A("Копать котлован", "Копает котлован", 120, duty: 75, energy: -15, roles: new[] { Role.Builder }, job: true, from: 8f, to: 17f, effect: ActionEffect.Excavate),
                A("Носить кирпич", "Носит кирпич", 90, duty: 60, energy: -10, roles: new[] { Role.Builder }, job: true, from: 8f, to: 17f),
            };
            table[SmartKind.Fishing] = new[] { A("Порыбачить", "Рыбачит", 120, fun: 65, energy: 10, social: 5, from: 5f, to: 10.5f, from2: 16.5f, to2: 22f, effect: ActionEffect.Fish) };
            table[SmartKind.Hangar] = new[] { A("Подготовить Ан-2", "Готовит самолёт", 120, duty: 65, roles: new[] { Role.Pilot }, job: true, from: 8f, to: 17f) };
            table[SmartKind.Playground] = new[] { A("Играть с друзьями", "Играет", 60, fun: 65, social: 40, energy: -8, roles: Kids, from: 9f, to: 20.5f) };
            table[SmartKind.Cow] = new[]
            {
                A("Погладить", "Гладит корову", 5, fun: 15),
                A("Подоить", "Доит", 20, duty: 30, roles: Adults, effect: ActionEffect.Milk),
                A("Осмотреть", "Осматривает", 10, duty: 10, roles: new[] { Role.Medic, Role.Herder, Role.Milkmaid }),
            };
        }

        static ActionDef A(string name, string bubble, float minutes, float hunger = 0, float energy = 0, float hygiene = 0,
            float social = 0, float fun = 0, float duty = 0, Role[] roles = null, bool indoors = false, bool owner = false,
            bool sleep = false, bool job = false, float from = 0f, float to = 24f, float from2 = -1f, float to2 = -1f,
            ActionEffect effect = ActionEffect.None)
        {
            var a = new ActionDef
            {
                name = name, bubble = bubble, minutes = minutes, roles = roles, indoors = indoors, ownerOnly = owner,
                sleep = sleep, job = job, from = from, to = to, from2 = from2, to2 = to2, effect = effect,
            };
            a.gains[(int)Need.Hunger] = hunger;
            a.gains[(int)Need.Energy] = energy;
            a.gains[(int)Need.Hygiene] = hygiene;
            a.gains[(int)Need.Social] = social;
            a.gains[(int)Need.Fun] = fun;
            a.gains[(int)Need.Duty] = duty;
            return a;
        }

        public static string RoleName(Role role) => role switch
        {
            Role.Adult => "Взрослый",
            Role.Pensioner => "Пенсионер",
            Role.Child => "Ребёнок",
            Role.Milkmaid => "Доярка",
            Role.Herder => "Скотник",
            Role.Mechanic => "Механизатор",
            Role.PoultryKeeper => "Птичница",
            Role.Builder => "Строитель",
            Role.Shopkeeper => "Продавщица",
            Role.Postman => "Почтальон",
            Role.Medic => "Фельдшер",
            Role.TrainDriver => "Весовщик-машинист",
            Role.Pilot => "Пилот",
            _ => role.ToString(),
        };

        public static readonly string[] NeedNames = { "Голод", "Энергия", "Гигиена", "Общение", "Досуг", "Долг" };
    }
}
