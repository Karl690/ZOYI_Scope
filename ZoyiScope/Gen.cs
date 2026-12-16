using System;
using System.Globalization;

namespace ZoyiScope
{
    // Generator settings as the PC last knew them (from SOUR:...? readback, or from what the PC sent).
    internal sealed class GenState
    {
        public int Wave = -1;              /* index into Gen.Waves, -1 unknown */
        public double Frequency = double.NaN;
        public double Duty = double.NaN;   /* percent, square only */
        public int Output = -1;            /* 1 on, 0 off, -1 unknown */

        public GenState Copy()
        {
            return (GenState)MemberwiseClone();
        }
    }

    internal sealed class GenWave
    {
        public readonly string Code;
        public readonly string Label;

        public GenWave(string code, string label)
        {
            Code = code;
            Label = label;
        }
    }

    // OpenOSC generator commands (SCPI reference, "Signal generator"): SOUR:FUNC, SOUR:FREQ, SOUR:PULS:DCYC, OUTP.
    // They work from either USB profile; SYST:MODE GEN only changes the meter's screen while parallel mode is on.
    internal static class Gen
    {
        public static readonly GenWave[] Waves =
        {
            new GenWave("SIN", "Sine"),
            new GenWave("SQU", "Square"),
            new GenWave("TRI", "Triangle"),
            new GenWave("HALF", "Half sine"),
            new GenWave("POS", "Positive"),
            new GenWave("RAMP", "Ramp"),
            new GenWave("ARB", "Arbitrary"),
        };

        public const int Square = 1;

        public static int WaveIndex(string reply)
        {
            string text = (reply ?? string.Empty).Trim().Trim('"').ToUpperInvariant();
            if (text.Length == 0) return -1;
            for (int index = 0; index < Waves.Length; index++)
            {
                if (text.StartsWith(Waves[index].Code, StringComparison.Ordinal)) return index; /* SINusoid, SQUare ... */
            }
            return -1;
        }

        public static string WaveLabel(int wave)
        {
            return wave >= 0 && wave < Waves.Length ? Waves[wave].Label : "—";
        }

        // 6 significant digits like the meter's SET FREQUENCY: 1000 -> "1.00000", "kHz".
        public static void FormatFrequency(double hertz, out string number, out string unit)
        {
            if (double.IsNaN(hertz) || hertz <= 0)
            {
                number = "-.-----";
                unit = "Hz";
                return;
            }
            double scaled = hertz;
            unit = "Hz";
            if (hertz >= 1e6 * 0.999995) { scaled = hertz / 1e6; unit = "MHz"; }
            else if (hertz >= 1e3 * 0.999995) { scaled = hertz / 1e3; unit = "kHz"; }
            int integerDigits = scaled >= 1 ? (int)Math.Floor(Math.Log10(scaled * 1.000001)) + 1 : 1;
            integerDigits = Math.Max(1, Math.Min(3, integerDigits));
            int decimals = 6 - integerDigits;
            number = scaled.ToString("0." + new string('0', decimals), CultureInfo.InvariantCulture);
        }

        public static string ShortFrequency(double hertz)
        {
            if (double.IsNaN(hertz) || hertz <= 0) return "—";
            if (hertz >= 1e6) return (hertz / 1e6).ToString("0.#####", CultureInfo.InvariantCulture) + " MHz";
            if (hertz >= 1e3) return (hertz / 1e3).ToString("0.#####", CultureInfo.InvariantCulture) + " kHz";
            return hertz.ToString("0.#####", CultureInfo.InvariantCulture) + " Hz";
        }

        // "1k", "2.5 kHz", "100", "1M", "500 mHz" -> hertz.
        public static bool TryParseFrequency(string text, out double hertz)
        {
            hertz = 0;
            string value = (text ?? string.Empty).Trim().Replace(" ", string.Empty);
            if (value.EndsWith("hz", StringComparison.OrdinalIgnoreCase)) value = value.Substring(0, value.Length - 2);
            double multiplier = 1;
            if (value.Length > 0)
            {
                char last = value[value.Length - 1];
                if (last == 'k' || last == 'K') multiplier = 1e3;
                else if (last == 'M') multiplier = 1e6;
                else if (last == 'm') multiplier = 1e-3;
                if (multiplier != 1) value = value.Substring(0, value.Length - 1);
            }
            double number;
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)) return false;
            hertz = number * multiplier;
            return hertz > 0 && !double.IsInfinity(hertz);
        }

        // 1-2-5 ladder step from the present frequency.
        public static double StepFrequency(double hertz, int direction)
        {
            if (double.IsNaN(hertz) || hertz <= 0) hertz = 1000;
            double power = Math.Pow(10, Math.Floor(Math.Log10(hertz)));
            double[] mantissas = { 1, 2, 5, 10 };
            if (direction > 0)
            {
                foreach (double mantissa in mantissas)
                {
                    double candidate = mantissa * power;
                    if (candidate > hertz * 1.0001) return candidate;
                }
                return 20 * power;
            }
            for (int index = mantissas.Length - 1; index >= 0; index--)
            {
                double candidate = mantissas[index] * power;
                if (candidate < hertz * 0.9999) return candidate;
            }
            return 0.5 * power;
        }

        public static string Number(double value)
        {
            return value.ToString("G9", CultureInfo.InvariantCulture);
        }
    }
}
