// Shared between the Unity package and the perfkit CLI (linked as source). No UnityEngine usage allowed here.
#nullable disable
using System.Text;

namespace Bravestars.Perf
{
    public static class PerfEventIdRules
    {
        /// <summary>
        /// ShopOpenedEvent → "shop.opened", UIOpenedEvent → "ui.opened", Level3ClearedEvent → "level3.cleared".
        /// Drops the "Event" suffix, splits PascalCase on word boundaries, joins with '.', lower case.
        /// </summary>
        public static string FromTypeName(string typeName)
        {
            if (string.IsNullOrEmpty(typeName))
                return typeName;

            var tick = typeName.IndexOf('`');
            if (tick >= 0)
                typeName = typeName.Substring(0, tick);

            const string suffix = "Event";
            if (typeName.Length > suffix.Length && typeName.EndsWith(suffix))
                typeName = typeName.Substring(0, typeName.Length - suffix.Length);

            var sb = new StringBuilder(typeName.Length + 4);
            for (var i = 0; i < typeName.Length; i++)
            {
                var c = typeName[i];
                if (c == '_')
                {
                    AppendDot(sb);
                    continue;
                }

                if (char.IsUpper(c) && i > 0)
                {
                    var prev = typeName[i - 1];
                    var nextIsLower = i + 1 < typeName.Length && char.IsLower(typeName[i + 1]);
                    if (char.IsLower(prev) || char.IsDigit(prev) || (char.IsUpper(prev) && nextIsLower))
                        AppendDot(sb);
                }

                sb.Append(char.ToLowerInvariant(c));
            }

            return sb.ToString().Trim('.');
        }

        static void AppendDot(StringBuilder sb)
        {
            if (sb.Length > 0 && sb[sb.Length - 1] != '.')
                sb.Append('.');
        }
    }
}
