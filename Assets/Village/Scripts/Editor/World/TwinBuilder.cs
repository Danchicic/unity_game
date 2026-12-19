using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Village.Twin;
using L = Village.EditorTools.World.VillageLayout;
using M = Village.EditorTools.World.VillageAssets;

namespace Village.EditorTools.World
{
    /// <summary>
    /// Цифровой двойник (практики 13–16): объект «Цифровой двойник» с <see cref="TwinClient"/> — телеметрия в
    /// облако/демо-сервер и команды обратно. Runtime не знает VillageLayout, поэтому схему фермы (поля, зоны,
    /// дороги, ж/д, река, пруд) сборщик переводит в мировые координаты и кладёт в сериализованное поле map:
    /// панель рисует по ней карту, облачный планировщик считает «змейку» по границам полей.
    /// </summary>
    public static partial class TwinBuilder
    {
        public static void Build(LifeContext ctx)
        {
            var existing = ctx.life.transform.Find("Цифровой двойник");
            if (existing != null) Object.DestroyImmediate(existing.gameObject);

            var go = new GameObject("Цифровой двойник");
            go.transform.SetParent(ctx.life.transform, false);
            var client = go.AddComponent<TwinClient>();
            client.routeMaterial = M.Plain("Twin_Route", new Color(1f, 0.55f, 0.1f), 0.1f, 0f, new Color(1f, 0.45f, 0.05f) * 1.5f);
            client.map = BuildMap();
            Debug.Log($"[Village] Двойник: TwinClient → {client.serverUrl}, полей на карте {client.map.fields.Length}");
        }

        static Vector2 W(Vector2 local) => new(local.x + L.Half, local.y + L.Half);

        static Rect WorldRect(Rect local) => Rect.MinMaxRect(local.xMin + L.Half, local.yMin + L.Half, local.xMax + L.Half, local.yMax + L.Half);

        static TwinArea Area(string id, string name, string kind, Rect local) =>
            new() { id = id, name = name, kind = kind, rect = WorldRect(local) };

        static TwinMap BuildMap()
        {
            // Река: z = RiverZ(x), шаг 24 м по всей карте.
            var river = new List<Vector2>();
            for (float x = -L.Half; x <= L.Half + 0.1f; x += 24f) river.Add(W(new Vector2(x, L.RiverZ(x))));

            return new TwinMap
            {
                bounds = new Rect(0f, 0f, L.Size, L.Size),
                fields = new[]
                {
                    // id полей — те же, что в DigitalTwin/twin_core.py (DEFAULT_MAP) и в запросах панели.
                    Area("west", "Западное поле", "field", L.FieldWest),
                    Area("north", "Северное поле", "field", L.FieldNorth),
                    Area("northeast", "Северо-восточное поле", "field", L.FieldNorthEast),
                    Area("south", "Южное поле", "field", L.FieldSouth),
                },
                areas = new[]
                {
                    Area("meadow", "Луг", "meadow", L.Meadow),
                    Area("airstrip", "Взлётка", "airstrip", L.Airstrip),
                    Area("construction", "Стройка", "construction", L.Construction),
                    Area("center", "Центр", "center", L.Center),
                    Area("dairy", "Молочная ферма", "farm", L.DairyPad),
                    Area("livestock", "Скотный двор", "farm", L.LivestockPad),
                    Area("machine", "Машинный двор", "farm", L.MachinePad),
                    Area("grain", "Ток и элеватор", "farm", L.GrainPad),
                },
                roads = L.Roads.Select(r => new TwinPolyline { width = r.width, points = r.points.Select(W).ToArray() }).ToArray(),
                rail = new TwinPolyline { width = 1.52f, points = new[] { W(new Vector2(L.RailStartX, L.RailZ)), W(new Vector2(L.Half, L.RailZ)) } },
                river = new TwinPolyline { width = 12f, points = river.ToArray() },
                pond = new Vector3(L.Pond.x + L.Half, L.Pond.y + L.Half, 22f),
            };
        }
    }
}
