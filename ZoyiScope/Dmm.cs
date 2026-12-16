using System;
using System.Collections.Generic;
using System.Globalization;

namespace ZoyiScope
{
    // One SYST:DMM:RES? reply: fn,primary,health,secondary,qty2,rangeIdx,auto,hold,rel,seq,ts
    // (field order from the OpenOSC SCPI reference and zoyi_gui dmmpanel.cpp).
    internal sealed class DmmReading
    {
        public int Function;      /* index into Dmm.Functions, 13 unknown, 14 current loop */
        public double Value;      /* base units: V, A, ohm, F, °C */
        public int Health;        /* 0 OK, 6 overload, 14 the meter showed no number */
        public double Secondary;
        public int SecondaryQuantity; /* 5 = frequency in Hz */
        public int RangeIndex;
        public int AutoRange;     /* 1 auto, 0 manual, -1 unknown */
        public bool Hold;
        public bool Relative;
        public long Sequence;

        public static DmmReading Parse(string reply)
        {
            if (string.IsNullOrEmpty(reply)) return null;
            string[] fields = reply.Trim().Split(',');
            if (fields.Length < 10) return null;
            DmmReading reading = new DmmReading();
            if (!int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out reading.Function)) return null;
            reading.Value = Dmm.ParseDouble(fields[1]);
            int.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out reading.Health);
            reading.Secondary = Dmm.ParseDouble(fields[3]);
            int.TryParse(fields[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out reading.SecondaryQuantity);
            int.TryParse(fields[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out reading.RangeIndex);
            int.TryParse(fields[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out reading.AutoRange);
            reading.Hold = fields[7].Trim() == "1";
            reading.Relative = fields[8].Trim() == "1";
            long.TryParse(fields[9], NumberStyles.Integer, CultureInfo.InvariantCulture, out reading.Sequence);
            return reading;
        }
    }

    // One SYST:DMM:STAT? reply: count,min,max,avg,qty,seq. These are the meter's own statistics.
    internal sealed class DmmStats
    {
        public long Count;
        public double Minimum;
        public double Maximum;
        public double Average;

        public static DmmStats Parse(string reply)
        {
            if (string.IsNullOrEmpty(reply)) return null;
            string[] fields = reply.Trim().Split(',');
            if (fields.Length < 4) return null;
            DmmStats stats = new DmmStats();
            if (!long.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out stats.Count)) return null;
            stats.Minimum = Dmm.ParseDouble(fields[1]);
            stats.Maximum = Dmm.ParseDouble(fields[2]);
            stats.Average = Dmm.ParseDouble(fields[3]);
            return stats;
        }
    }

    internal sealed class DmmFunction
    {
        public readonly string Label;
        public readonly string Command;
        public readonly string Unit;

        public DmmFunction(string label, string command, string unit)
        {
            Label = label;
            Command = command;
            Unit = unit;
        }
    }

    internal static class Dmm
    {
        public const int TemperatureFunction = 12;
        public const int HealthOverload = 6;
        public const int HealthNoNumber = 14;

        // dmm::Function order on the meter (zoyi_gui dmmpanel.cpp kFns).
        public static readonly DmmFunction[] Functions =
        {
            new DmmFunction("V DC", "CONF:VOLT:DC", "V"),
            new DmmFunction("V AC", "CONF:VOLT:AC", "V"),
            new DmmFunction("Ohm", "CONF:RES", "Ω"),
            new DmmFunction("Continuity", "CONF:CONT", "Ω"),
            new DmmFunction("Diode", "CONF:DIOD", "V"),
            new DmmFunction("Capacitance", "CONF:CAP", "F"),
            new DmmFunction("A DC", "CONF:CURR:DC", "A"),
            new DmmFunction("A AC", "CONF:CURR:AC", "A"),
            new DmmFunction("mV DC", "CONF:MVOL:DC", "V"),
            new DmmFunction("mV AC", "CONF:MVOL:AC", "V"),
            new DmmFunction("mA DC", "CONF:MCUR:DC", "A"),
            new DmmFunction("mA AC", "CONF:MCUR:AC", "A"),
            new DmmFunction("Temperature", "CONF:TEMP", "°C"),
        };

        private static readonly string[] HealthNames =
        {
            "OK", "NO DATA", "BUSY", "BAD ARG", "UNSUPPORTED", "BAD PACKET", "OVERLOAD", "STALE", "IO ERROR"
        };

        public static string FunctionLabel(int function)
        {
            if (function >= 0 && function < Functions.Length) return Functions[function].Label;
            if (function == 14) return "4-20 mA loop";
            return "Unknown function";
        }

        public static string BaseUnit(int function)
        {
            if (function >= 0 && function < Functions.Length) return Functions[function].Unit;
            if (function == 14) return "A";
            return string.Empty;
        }

        public static string HealthName(int health)
        {
            if (health >= 0 && health < HealthNames.Length) return HealthNames[health];
            if (health == HealthNoNumber) return "NO READING";
            return "STATUS " + health.ToString(CultureInfo.InvariantCulture);
        }

        // SYST:DMM:RANG:LIST? = count,max1,max2,...  Full scales in base units.
        public static double[] ParseRanges(string reply)
        {
            List<double> ranges = new List<double>();
            if (string.IsNullOrEmpty(reply)) return ranges.ToArray();
            string[] fields = reply.Trim().Split(',');
            for (int index = 1; index < fields.Length; index++)
            {
                double fullScale = ParseDouble(fields[index]);
                if (fullScale > 0 && !double.IsInfinity(fullScale)) ranges.Add(fullScale);
            }
            return ranges.ToArray();
        }

        public static double ParseDouble(string text)
        {
            double value;
            if (double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return value;
            return double.NaN;
        }

        private static readonly double[] PrefixFactors = { 1e9, 1e6, 1e3, 1.0, 1e-3, 1e-6, 1e-9, 1e-12 };
        private static readonly string[] PrefixSymbols = { "G", "M", "k", "", "m", "µ", "n", "p" };

        // Fixed-width reading like the meter's own digits: the unit prefix and the number of decimals come from
        // the range full scale (25 mA -> "00.000 mA"), so the digits do not shift between readings.
        // Without a full scale the value itself picks the prefix (5 significant digits).
        public static void Format(double value, int function, double fullScale, out string number, out string unit)
        {
            string baseUnit = BaseUnit(function);
            if (function == TemperatureFunction)
            {
                number = double.IsNaN(value) ? "-----" : FormatSigned(value, "000.0");
                unit = baseUnit;
                return;
            }
            double reference = fullScale > 0 ? fullScale : Math.Abs(value);
            int prefix = 3; /* no prefix */
            if (reference > 0 && !double.IsNaN(reference))
            {
                prefix = PrefixFactors.Length - 1;
                for (int index = 0; index < PrefixFactors.Length; index++)
                {
                    if (reference >= PrefixFactors[index] * 0.9999)
                    {
                        prefix = index;
                        break;
                    }
                }
            }
            double factor = PrefixFactors[prefix];
            double scaledReference = reference / factor;
            int integerDigits = scaledReference >= 1 ? (int)Math.Floor(Math.Log10(scaledReference * 1.0001)) + 1 : 1;
            integerDigits = Math.Max(1, Math.Min(4, integerDigits));
            int decimals = Math.Max(0, 5 - integerDigits); /* 5 digits, like 25000-count meters */
            string pattern = new string('0', integerDigits) + (decimals > 0 ? "." + new string('0', decimals) : string.Empty);
            number = double.IsNaN(value) ? Dashes(pattern) : FormatSigned(value / factor, pattern);
            unit = PrefixSymbols[prefix] + baseUnit;
        }

        // SI prefix for a reference magnitude: 0.0123 -> factor 1e-3, "m".
        public static void ChoosePrefix(double reference, out double factor, out string symbol)
        {
            int prefix = 3;
            reference = Math.Abs(reference);
            if (reference > 0 && !double.IsNaN(reference) && !double.IsInfinity(reference))
            {
                prefix = PrefixFactors.Length - 1;
                for (int index = 0; index < PrefixFactors.Length; index++)
                {
                    if (reference >= PrefixFactors[index] * 0.9999)
                    {
                        prefix = index;
                        break;
                    }
                }
            }
            factor = PrefixFactors[prefix];
            symbol = PrefixSymbols[prefix];
        }

        private static string FormatSigned(double value, string pattern)
        {
            string digits = Math.Abs(value).ToString(pattern, CultureInfo.InvariantCulture);
            bool zero = digits.Trim('0', '.').Length == 0; /* -0.0001 shows as " 0.000", not "-0.000" */
            return (value < 0 && !zero ? "-" : " ") + digits; /* a space keeps the width when positive */
        }

        public static string Dashes(string pattern)
        {
            return " " + new string('-', pattern.Length);
        }
    }
}
