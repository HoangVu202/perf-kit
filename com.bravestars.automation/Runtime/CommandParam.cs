using System;
using System.Collections.Generic;
using System.Globalization;

namespace Bravestars.Automation
{
    public enum CommandParamType
    {
        Int,
        Float,
        String,
        Bool,
    }

    /// <summary>
    /// A command parameter. Only int, float, string and bool exist, so the overlay can build an input for it and a
    /// scenario or a launch argument can describe it as text.
    /// </summary>
    public sealed class CommandParam
    {
        CommandParam(string name, CommandParamType type, string description, object defaultValue, bool required)
        {
            Name = name;
            Type = type;
            Description = description ?? "";
            DefaultValue = defaultValue;
            Required = required;
        }

        public string Name { get; }
        public CommandParamType Type { get; }
        public string Description { get; }
        /// <summary>Used when the argument is missing. Null for required parameters.</summary>
        public object DefaultValue { get; }
        public bool Required { get; }

        public static CommandParam Int(string name, string description) => new CommandParam(name, CommandParamType.Int, description, null, true);
        public static CommandParam Int(string name, string description, int defaultValue) => new CommandParam(name, CommandParamType.Int, description, defaultValue, false);
        public static CommandParam Float(string name, string description) => new CommandParam(name, CommandParamType.Float, description, null, true);
        public static CommandParam Float(string name, string description, float defaultValue) => new CommandParam(name, CommandParamType.Float, description, defaultValue, false);
        public static CommandParam String(string name, string description) => new CommandParam(name, CommandParamType.String, description, null, true);
        public static CommandParam String(string name, string description, string defaultValue) => new CommandParam(name, CommandParamType.String, description, defaultValue, false);
        public static CommandParam Bool(string name, string description) => new CommandParam(name, CommandParamType.Bool, description, null, true);
        public static CommandParam Bool(string name, string description, bool defaultValue) => new CommandParam(name, CommandParamType.Bool, description, defaultValue, false);

        /// <summary>Parses text (overlay input, launch argument, remote command) into this parameter's type.</summary>
        public bool TryParse(string text, out object value)
        {
            value = null;
            text = text?.Trim();
            switch (Type)
            {
                case CommandParamType.Int:
                    if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return false;
                    value = i;
                    return true;
                case CommandParamType.Float:
                    if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) return false;
                    value = f;
                    return true;
                case CommandParamType.Bool:
                    if (text == "1" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase)) { value = true; return true; }
                    if (text == "0" || string.Equals(text, "false", StringComparison.OrdinalIgnoreCase)) { value = false; return true; }
                    return false;
                default:
                    value = text ?? "";
                    return true;
            }
        }

        public string TypeName => Type.ToString().ToLowerInvariant();
    }

    /// <summary>Converts loosely typed argument values (boxed numbers, strings) to the requested type.</summary>
    public static class CommandArgConvert
    {
        public static bool TryConvert<T>(object value, out T result)
        {
            result = default;
            if (value == null)
                return false;
            if (value is T direct)
            {
                result = direct;
                return true;
            }

            try
            {
                var target = typeof(T);
                if (value is string text)
                {
                    if (target == typeof(int)) { result = (T)(object)int.Parse(text, CultureInfo.InvariantCulture); return true; }
                    if (target == typeof(float)) { result = (T)(object)float.Parse(text, CultureInfo.InvariantCulture); return true; }
                    if (target == typeof(double)) { result = (T)(object)double.Parse(text, CultureInfo.InvariantCulture); return true; }
                    if (target == typeof(bool)) { result = (T)(object)(text == "1" || bool.Parse(text)); return true; }
                    return false;
                }

                if (target == typeof(string))
                {
                    result = (T)(object)Convert.ToString(value, CultureInfo.InvariantCulture);
                    return true;
                }

                result = (T)Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static Dictionary<string, object> ToDictionary((string key, object value)[] args)
        {
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            if (args == null)
                return dict;
            foreach (var (key, value) in args)
            {
                if (!string.IsNullOrEmpty(key))
                    dict[key] = value;
            }
            return dict;
        }
    }
}
