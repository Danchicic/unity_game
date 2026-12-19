using System;
using UnityEngine;

namespace Village.Twin
{
    /// <summary>Прямоугольная зона карты двойника (поле, луг, взлётка…). rect — мировые x (x) и z (y), метры.</summary>
    [Serializable]
    public sealed class TwinArea
    {
        public string id;
        public string name;
        public string kind;
        public Rect rect;
    }

    /// <summary>Полилиния карты (дорога шириной width, ж/д путь, река). points — мировые (x, z).</summary>
    [Serializable]
    public sealed class TwinPolyline
    {
        public float width;
        public Vector2[] points = Array.Empty<Vector2>();
    }

    /// <summary>
    /// Схема фермы для веб-панели и облачного планировщика маршрутов: границы полей нужны, чтобы считать
    /// «змейку» обработки. Runtime не видит VillageLayout, поэтому всё заполняет сборщик (TwinBuilder) мировыми
    /// координатами, а TwinClient один раз отправляет на сервер (POST /api/map, когда тот просит needMap).
    /// </summary>
    [Serializable]
    public sealed class TwinMap
    {
        public Rect bounds = new(0f, 0f, 1536f, 1536f);
        public TwinArea[] fields = Array.Empty<TwinArea>();
        public TwinArea[] areas = Array.Empty<TwinArea>();
        public TwinPolyline[] roads = Array.Empty<TwinPolyline>();
        public TwinPolyline rail = new();
        public TwinPolyline river = new();
        /// <summary>Пруд: x — мировой x центра, y — мировой z центра, z — радиус, м.</summary>
        public Vector3 pond;

        public void Write(TwinJsonWriter w)
        {
            w.BeginObject();
            w.Prop("schema", TwinTelemetry.Schema);
            w.Key("bounds").BeginObject()
                .Prop("x0", bounds.xMin, 1).Prop("z0", bounds.yMin, 1).Prop("x1", bounds.xMax, 1).Prop("z1", bounds.yMax, 1)
                .EndObject();
            WriteAreas(w, "fields", fields);
            WriteAreas(w, "areas", areas);
            w.Key("roads").BeginArray();
            foreach (var r in roads)
            {
                w.BeginObject().Prop("width", r.width, 1);
                WritePoints(w.Key("points"), r.points);
                w.EndObject();
            }
            w.EndArray();
            WritePoints(w.Key("rail"), rail.points);
            WritePoints(w.Key("river"), river.points);
            w.Key("pond").BeginObject().Prop("x", pond.x, 1).Prop("z", pond.y, 1).Prop("r", pond.z, 1).EndObject();
            w.EndObject();
        }

        static void WriteAreas(TwinJsonWriter w, string key, TwinArea[] list)
        {
            w.Key(key).BeginArray();
            foreach (var a in list)
                w.BeginObject().Prop("id", a.id).Prop("name", a.name).Prop("kind", a.kind)
                    .Prop("x0", a.rect.xMin, 1).Prop("z0", a.rect.yMin, 1).Prop("x1", a.rect.xMax, 1).Prop("z1", a.rect.yMax, 1)
                    .EndObject();
            w.EndArray();
        }

        static void WritePoints(TwinJsonWriter w, Vector2[] pts)
        {
            w.BeginArray();
            if (pts != null) foreach (var p in pts) w.Point(p.x, p.y);
            w.EndArray();
        }
    }
}
