// Shared between the Unity package and the perfkit CLI (linked as source). No UnityEngine usage allowed here.
#nullable disable
using System;

namespace Bravestars.Perf
{
    /// <summary>
    /// Allocation-free number formatting into a char buffer, invariant culture ('.' decimal point, no grouping).
    /// Used by the per-frame CSV writer, which must not allocate strings.
    /// </summary>
    public static class CsvNumberFormat
    {
        /// <summary>Appends <paramref name="value"/>; negative values mean "not available" and append nothing.</summary>
        public static void AppendOptional(char[] buffer, ref int pos, long value)
        {
            if (value >= 0)
                AppendLong(buffer, ref pos, value);
        }

        /// <summary>Appends with three decimals; negative values mean "not available" and append nothing.</summary>
        public static void AppendOptionalFixed3(char[] buffer, ref int pos, double value)
        {
            if (value >= 0)
                AppendFixed3(buffer, ref pos, value);
        }

        public static void AppendLong(char[] buffer, ref int pos, long value)
        {
            if (value == 0)
            {
                buffer[pos++] = '0';
                return;
            }

            ulong magnitude;
            if (value < 0)
            {
                buffer[pos++] = '-';
                magnitude = (ulong)(-(value + 1)) + 1; // safe for long.MinValue
            }
            else
            {
                magnitude = (ulong)value;
            }

            var start = pos;
            while (magnitude > 0)
            {
                buffer[pos++] = (char)('0' + (int)(magnitude % 10));
                magnitude /= 10;
            }
            Array.Reverse(buffer, start, pos - start);
        }

        /// <summary>Fixed three decimals, rounded half away from zero. NaN/Infinity append nothing.</summary>
        public static void AppendFixed3(char[] buffer, ref int pos, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return;

            var scaled = (long)Math.Round(value * 1000.0, MidpointRounding.AwayFromZero);
            if (scaled < 0)
            {
                buffer[pos++] = '-';
                scaled = -scaled;
            }

            AppendLong(buffer, ref pos, scaled / 1000);
            buffer[pos++] = '.';
            var frac = (int)(scaled % 1000);
            buffer[pos++] = (char)('0' + frac / 100);
            buffer[pos++] = (char)('0' + frac / 10 % 10);
            buffer[pos++] = (char)('0' + frac % 10);
        }
    }
}
