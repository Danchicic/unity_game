using System;
using System.Collections;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Village.Twin
{
    /// <summary>
    /// Потоковый писатель JSON поверх одного StringBuilder: телеметрия собирается раз в секунду без
    /// промежуточных объектов (JsonUtility не умеет словари и вложенные массивы вида [[x, z], …]).
    /// Запятые расставляет сам: для каждого уровня вложенности помнит, был ли уже элемент.
    /// </summary>
    public sealed class TwinJsonWriter
    {
        readonly StringBuilder sb = new(16 * 1024);
        readonly bool[] hasItem = new bool[48];
        int depth;
        bool afterKey;

        public void Clear()
        {
            sb.Clear();
            depth = 0;
            afterKey = false;
        }

        public override string ToString() => sb.ToString();

        void Separator()
        {
            if (afterKey) { afterKey = false; return; }
            if (depth > 0)
            {
                if (hasItem[depth]) sb.Append(',');
                hasItem[depth] = true;
            }
        }

        public TwinJsonWriter BeginObject() { Separator(); sb.Append('{'); hasItem[++depth] = false; return this; }
        public TwinJsonWriter EndObject() { sb.Append('}'); depth--; return this; }
        public TwinJsonWriter BeginArray() { Separator(); sb.Append('['); hasItem[++depth] = false; return this; }
        public TwinJsonWriter EndArray() { sb.Append(']'); depth--; return this; }

        public TwinJsonWriter Key(string name)
        {
            Separator();
            WriteString(name);
            sb.Append(':');
            afterKey = true;
            return this;
        }

        public TwinJsonWriter Null() { Separator(); sb.Append("null"); return this; }
        public TwinJsonWriter Value(bool v) { Separator(); sb.Append(v ? "true" : "false"); return this; }
        public TwinJsonWriter Value(int v) { Separator(); sb.Append(v); return this; }
        public TwinJsonWriter Value(long v) { Separator(); sb.Append(v); return this; }
        public TwinJsonWriter Value(string v) { Separator(); if (v == null) sb.Append("null"); else WriteString(v); return this; }

        /// <summary>Число с округлением до digits знаков; NaN и ∞ в JSON не бывает — пишем null.</summary>
        public TwinJsonWriter Value(double v, int digits = 2)
        {
            Separator();
            if (double.IsNaN(v) || double.IsInfinity(v)) sb.Append("null");
            else sb.Append(Math.Round(v, digits).ToString("0.######", CultureInfo.InvariantCulture));
            return this;
        }

        /// <summary>Точка карты [x, z] (мировые координаты, метры, 0,1 м точности хватает для панели).</summary>
        public TwinJsonWriter Point(float x, float z) => BeginArray().Value(x, 1).Value(z, 1).EndArray();

        // Короткие формы «ключ: значение».
        public TwinJsonWriter Prop(string k, bool v) => Key(k).Value(v);
        public TwinJsonWriter Prop(string k, int v) => Key(k).Value(v);
        public TwinJsonWriter Prop(string k, long v) => Key(k).Value(v);
        public TwinJsonWriter Prop(string k, string v) => Key(k).Value(v);
        public TwinJsonWriter Prop(string k, double v, int digits = 2) => Key(k).Value(v, digits);

        /// <summary>Уже готовый JSON-фрагмент (например, JsonUtility.ToJson сериализуемого объекта).</summary>
        public TwinJsonWriter Raw(string json) { Separator(); sb.Append(json); return this; }

        /// <summary>
        /// Значение произвольного типа из расширений <see cref="TwinTelemetry.Register"/>: примитивы, строки,
        /// Vector2/3, словари (ключ → ToString), перечисления; остальное — через JsonUtility ([Serializable]).
        /// </summary>
        public TwinJsonWriter Any(object v, int nesting = 0)
        {
            switch (v)
            {
                case null: return Null();
                case string s: return Value(s);
                case bool b: return Value(b);
                case int i: return Value(i);
                case long l: return Value(l);
                case float f: return Value(f, 3);
                case double d: return Value(d, 3);
                case Enum e: return Value(e.ToString());
                case Vector2 p: return BeginArray().Value(p.x, 2).Value(p.y, 2).EndArray();
                case Vector3 p: return BeginArray().Value(p.x, 2).Value(p.y, 2).Value(p.z, 2).EndArray();
            }
            if (v is IConvertible c && v.GetType().IsPrimitive)
                return Value(c.ToDouble(CultureInfo.InvariantCulture), 3);
            if (nesting > 6) return Value(v.ToString());
            if (v is IDictionary dict)
            {
                BeginObject();
                foreach (DictionaryEntry e in dict) { Key(e.Key.ToString()); Any(e.Value, nesting + 1); }
                return EndObject();
            }
            if (v is IEnumerable list)
            {
                BeginArray();
                foreach (var item in list) Any(item, nesting + 1);
                return EndArray();
            }
            string json = JsonUtility.ToJson(v);
            return string.IsNullOrEmpty(json) ? Value(v.ToString()) : Raw(json);
        }

        void WriteString(string s)
        {
            sb.Append('"');
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < ' ') sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
