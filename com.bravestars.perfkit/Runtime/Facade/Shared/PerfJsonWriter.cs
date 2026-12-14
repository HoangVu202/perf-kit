// Shared between the Unity package and the perfkit CLI (linked as source). No UnityEngine usage allowed here.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Bravestars.Perf
{
    /// <summary>
    /// Minimal forward-only JSON writer. JsonUtility cannot write dictionaries, nulls or heterogeneous payloads,
    /// and the package must not depend on a JSON library, so artifacts are written with this.
    /// </summary>
    public sealed class PerfJsonWriter
    {
        readonly StringBuilder sb;
        readonly bool indented;
        // One entry per open container: true once the container has at least one element.
        readonly Stack<bool> hasElements = new Stack<bool>();
        bool afterName;

        public PerfJsonWriter(bool indented = false, StringBuilder target = null)
        {
            this.indented = indented;
            sb = target ?? new StringBuilder(256);
        }

        public PerfJsonWriter BeginObject() { BeforeValue(); sb.Append('{'); hasElements.Push(false); return this; }
        public PerfJsonWriter EndObject() { EndContainer('}'); return this; }
        public PerfJsonWriter BeginArray() { BeforeValue(); sb.Append('['); hasElements.Push(false); return this; }
        public PerfJsonWriter EndArray() { EndContainer(']'); return this; }

        public PerfJsonWriter Name(string name)
        {
            BeforeElement();
            WriteString(name);
            sb.Append(indented ? ": " : ":");
            afterName = true;
            return this;
        }

        public PerfJsonWriter Null() { BeforeValue(); sb.Append("null"); return this; }
        public PerfJsonWriter Value(string value) { BeforeValue(); if (value == null) sb.Append("null"); else WriteString(value); return this; }
        public PerfJsonWriter Value(bool value) { BeforeValue(); sb.Append(value ? "true" : "false"); return this; }
        public PerfJsonWriter Value(long value) { BeforeValue(); sb.Append(value.ToString(CultureInfo.InvariantCulture)); return this; }

        public PerfJsonWriter Value(double value)
        {
            BeforeValue();
            if (double.IsNaN(value) || double.IsInfinity(value))
                sb.Append("null");
            else
                sb.Append(value.ToString("0.######", CultureInfo.InvariantCulture));
            return this;
        }

        /// <summary>Writes an arbitrary payload value: primitives as JSON primitives, everything else as a string.</summary>
        public PerfJsonWriter Value(object value)
        {
            switch (value)
            {
                case null: return Null();
                case string s: return Value(s);
                case bool b: return Value(b);
                case int i: return Value((long)i);
                case long l: return Value(l);
                case short sh: return Value((long)sh);
                case byte by: return Value((long)by);
                case uint ui: return Value((long)ui);
                case float f: return Value((double)f);
                case double d: return Value(d);
                case decimal m: return Value((double)m);
                case Enum e: return Value(e.ToString());
                case IFormattable fm: return Value(fm.ToString(null, CultureInfo.InvariantCulture));
                default: return Value(value.ToString());
            }
        }

        public PerfJsonWriter Prop(string name, string value) => Name(name).Value(value);
        public PerfJsonWriter Prop(string name, bool value) => Name(name).Value(value);
        public PerfJsonWriter Prop(string name, long value) => Name(name).Value(value);
        public PerfJsonWriter Prop(string name, double value) => Name(name).Value(value);
        public PerfJsonWriter PropObject(string name, object value) => Name(name).Value(value);

        /// <summary>Writes the number, or null when it is negative (the "metric not available" sentinel).</summary>
        public PerfJsonWriter PropOptional(string name, long value) => value < 0 ? Name(name).Null() : Name(name).Value(value);
        public PerfJsonWriter PropOptional(string name, double value) => value < 0 ? Name(name).Null() : Name(name).Value(value);

        public override string ToString() => sb.ToString();

        void BeforeValue()
        {
            if (afterName)
            {
                afterName = false;
                return;
            }

            BeforeElement();
        }

        void BeforeElement()
        {
            if (hasElements.Count == 0)
                return;

            if (hasElements.Peek())
                sb.Append(',');
            hasElements.Pop();
            hasElements.Push(true);
            NewLine(hasElements.Count);
        }

        void EndContainer(char close)
        {
            var had = hasElements.Pop();
            if (had)
                NewLine(hasElements.Count);
            sb.Append(close);
        }

        void NewLine(int depth)
        {
            if (!indented)
                return;
            sb.Append('\n');
            sb.Append(' ', depth * 2);
        }

        void WriteString(string value)
        {
            sb.Append('"');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
