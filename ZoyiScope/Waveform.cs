using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ZoyiScope
{
    internal sealed class ScopeTrace
    {
        public int Channel;
        public float[] LowVolts;
        public float[] HighVolts;
        public double VoltsPerDivision;
        public double SecondsPerSample;
        public double TimeOrigin;
    }

    internal sealed class TraceStats
    {
        public float Minimum;
        public float Maximum;
        public double Mean;
        public double Rms;
        public double Frequency; /* 0 when no period was found */
        public double Duty; /* percent above the midpoint, -1 when there is no period */

        public float PeakToPeak
        {
            get { return Maximum - Minimum; }
        }
    }

    internal static class Waveform
    {
        // One ADC division on the ZT-703S, from the panel's WAV:PRE? note (37.5 mV/code at 1 V/div).
        private const double CodesPerDivision = 26.7;

        public static List<ScopeTrace> Parse(byte[] payload)
        {
            if (payload == null || payload.Length < 4) throw new InvalidOperationException("The waveform reply was short.");
            int offset = 0;
            string header = ReadLine(payload, ref offset);
            string[] headerParts = header.Split(',');
            int channelCount;
            if (headerParts.Length < 2 || !int.TryParse(headerParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out channelCount))
            {
                throw new InvalidOperationException("The waveform header was not a channel count.");
            }
            if (channelCount < 1 || channelCount > 2) throw new InvalidOperationException("The waveform channel count was unexpected.");

            var traces = new List<ScopeTrace>();
            var descriptions = new List<ChannelDescription>();
            for (int channelIndex = 0; channelIndex < channelCount; channelIndex++)
            {
                descriptions.Add(ParseDescription(ReadLine(payload, ref offset)));
            }

            foreach (ChannelDescription description in descriptions)
            {
                int byteCount = description.Points * (description.Peak ? 2 : 1);
                if (offset + byteCount > payload.Length) throw new InvalidOperationException("The waveform data was cut short.");
                traces.Add(ToTrace(description, payload, offset));
                offset += byteCount;
            }
            return traces;
        }

        private static ScopeTrace ToTrace(ChannelDescription description, byte[] payload, int offset)
        {
            float[] lowVolts = new float[description.Points];
            float[] highVolts = new float[description.Points];
            for (int sample = 0; sample < description.Points; sample++)
            {
                if (description.Peak)
                {
                    lowVolts[sample] = description.Volts(payload[offset + sample * 2]);
                    highVolts[sample] = description.Volts(payload[offset + sample * 2 + 1]);
                }
                else
                {
                    float volts = description.Volts(payload[offset + sample]);
                    lowVolts[sample] = volts;
                    highVolts[sample] = volts;
                }
            }
            return new ScopeTrace
            {
                Channel = description.Channel,
                LowVolts = lowVolts,
                HighVolts = highVolts,
                VoltsPerDivision = description.VoltsPerCode * CodesPerDivision,
                SecondsPerSample = description.SecondsPerSample,
                TimeOrigin = description.TimeOrigin
            };
        }

        public static string TimebaseText(IList<ScopeTrace> traces)
        {
            ScopeTrace trace = FirstTimed(traces);
            if (trace == null) return "—";
            double secondsPerDivision = ScreenSpan(trace) / 10.0;
            if (secondsPerDivision <= 0) return "—";
            return FormatTime(RoundSignificant(secondsPerDivision, 3)) + "/div";
        }

        public static string ChannelCard(IList<ScopeTrace> traces, int channel)
        {
            string channelName = channel == 1 ? "CH2" : "CH1";
            ScopeTrace trace = FindChannel(traces, channel);
            if (trace == null || trace.VoltsPerDivision <= 0) return channelName + "\r\n—";
            return channelName + "\r\n" + FormatVolts(trace.VoltsPerDivision) + "/div";
        }

        public static string MeasureBar(IList<ScopeTrace> traces)
        {
            if (traces == null || traces.Count == 0) return "Waiting for a frame.";
            var lines = new List<string>();
            foreach (ScopeTrace trace in traces)
            {
                lines.Add(MeasureLine(trace));
            }
            return string.Join("    ", lines);
        }

        public static string FormatVolts(double volts)
        {
            double magnitude = Math.Abs(volts);
            if (magnitude < 1e-9) return "0 V";
            if (magnitude >= 1.0) return volts.ToString("0.###", CultureInfo.InvariantCulture) + " V";
            if (magnitude >= 0.001) return (volts * 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + " mV";
            return (volts * 1000000.0).ToString("0.###", CultureInfo.InvariantCulture) + " µV";
        }

        public static string FormatTime(double seconds)
        {
            if (Math.Abs(seconds) < 1e-15) return "0";
            double magnitude = Math.Abs(seconds);
            if (magnitude >= 1.0) return seconds.ToString("0.###", CultureInfo.InvariantCulture) + " s";
            if (magnitude >= 0.001) return (seconds * 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + " ms";
            if (magnitude >= 0.000001) return (seconds * 1000000.0).ToString("0.###", CultureInfo.InvariantCulture) + " µs";
            return (seconds * 1000000000.0).ToString("0.###", CultureInfo.InvariantCulture) + " ns";
        }

        // Fixed-width readings for the readout boxes, so the numbers do not jump around between frames.
        // Volts: 2 decimals, number right-aligned in 7 characters, unit padded to 2 ("  1.13 V " / "533.14 mV").
        public static string ReadingVolts(double volts)
        {
            double magnitude = Math.Abs(volts);
            string number;
            string unit;
            if (magnitude >= 0.9995)
            {
                number = volts.ToString("0.00", CultureInfo.InvariantCulture);
                unit = "V";
            }
            else
            {
                number = (volts * 1000.0).ToString("0.00", CultureInfo.InvariantCulture);
                unit = "mV";
            }
            if (number == "-0.00") number = "0.00";
            return number.PadLeft(7) + " " + unit.PadRight(2);
        }

        // Frequency: 3 decimals, number right-aligned in 7 characters, unit padded to 3 (" 99.425 kHz").
        public static string ReadingFrequency(double frequency)
        {
            if (frequency <= 0) return "--".PadLeft(7) + "    ";
            string number;
            string unit;
            if (frequency >= 999999.5)
            {
                number = (frequency / 1000000.0).ToString("0.000", CultureInfo.InvariantCulture);
                unit = "MHz";
            }
            else if (frequency >= 999.9995)
            {
                number = (frequency / 1000.0).ToString("0.000", CultureInfo.InvariantCulture);
                unit = "kHz";
            }
            else
            {
                number = frequency.ToString("0.000", CultureInfo.InvariantCulture);
                unit = "Hz";
            }
            return number.PadLeft(7) + " " + unit.PadRight(3);
        }

        // Duty: 1 decimal, " 50.0 %".
        public static string ReadingDuty(double duty)
        {
            if (duty < 0) return "--".PadLeft(5) + "  ";
            return duty.ToString("0.0", CultureInfo.InvariantCulture).PadLeft(5) + " %";
        }

        // For labels only: 199.75 µs shows as 200 µs. Saved data keeps the full value.
        public static double RoundSignificant(double value, int digits)
        {
            if (value == 0 || double.IsNaN(value) || double.IsInfinity(value)) return value;
            double scale = Math.Pow(10, Math.Floor(Math.Log10(Math.Abs(value))) + 1 - digits);
            return Math.Round(value / scale) * scale;
        }

        public static double ScreenSpan(ScopeTrace trace)
        {
            if (trace == null || trace.LowVolts == null || trace.LowVolts.Length < 2) return 0;
            if (trace.SecondsPerSample <= 0) return 0;
            return (trace.LowVolts.Length - 1) * trace.SecondsPerSample;
        }

        private static string MeasureLine(ScopeTrace trace)
        {
            string channelName = trace.Channel == 1 ? "CH2" : "CH1";
            TraceStats stats = Measure(trace);
            if (stats == null) return channelName;
            string text = channelName + "  Vpp " + FormatVolts(stats.PeakToPeak) + "  Max " + FormatVolts(stats.Maximum) + "  Min " + FormatVolts(stats.Minimum);
            if (stats.Frequency > 0) text += "  " + FormatFrequency(stats.Frequency);
            return text;
        }

        // Readouts for one trace, from the on-screen points. Returns null when the trace has no points.
        public static TraceStats Measure(ScopeTrace trace)
        {
            if (trace == null || trace.LowVolts == null || trace.HighVolts == null) return null;
            int sampleCount = trace.LowVolts.Length;
            if (sampleCount == 0 || trace.HighVolts.Length != sampleCount) return null;
            float minimum = float.MaxValue;
            float maximum = float.MinValue;
            double sum = 0;
            double sumSquares = 0;
            for (int sample = 0; sample < sampleCount; sample++)
            {
                if (trace.LowVolts[sample] < minimum) minimum = trace.LowVolts[sample];
                if (trace.HighVolts[sample] > maximum) maximum = trace.HighVolts[sample];
                double center = (trace.LowVolts[sample] + trace.HighVolts[sample]) / 2.0;
                sum += center;
                sumSquares += center * center;
            }
            TraceStats stats = new TraceStats();
            stats.Minimum = minimum;
            stats.Maximum = maximum;
            stats.Mean = sum / sampleCount;
            stats.Rms = Math.Sqrt(sumSquares / sampleCount);
            stats.Frequency = EstimateFrequency(trace, minimum, maximum);
            stats.Duty = stats.Frequency > 0 ? EstimateDuty(trace, (minimum + maximum) / 2f) : -1;
            return stats;
        }

        public static string ScaleText(IList<ScopeTrace> traces, int channel)
        {
            ScopeTrace trace = FindChannel(traces, channel);
            if (trace == null || trace.VoltsPerDivision <= 0) return "—";
            return FormatVolts(ScaleLadder.SnapVolts(trace.VoltsPerDivision)) + "/div";
        }

        private static double EstimateDuty(ScopeTrace trace, float midpoint)
        {
            int above = 0;
            int sampleCount = trace.LowVolts.Length;
            for (int sample = 0; sample < sampleCount; sample++)
            {
                if ((trace.LowVolts[sample] + trace.HighVolts[sample]) / 2f > midpoint) above++;
            }
            return 100.0 * above / sampleCount;
        }

        private static double EstimateFrequency(ScopeTrace trace, float minimum, float maximum)
        {
            if (trace.SecondsPerSample <= 0) return 0;
            if (maximum - minimum < 0.001f) return 0; /* too small to call a period */
            float midpoint = (minimum + maximum) / 2f;
            int previousRise = -1;
            double periodSum = 0;
            int periodCount = 0;
            float previous = (trace.LowVolts[0] + trace.HighVolts[0]) / 2f;
            for (int sample = 1; sample < trace.LowVolts.Length; sample++)
            {
                float current = (trace.LowVolts[sample] + trace.HighVolts[sample]) / 2f;
                if (previous <= midpoint && current > midpoint)
                {
                    if (previousRise >= 0)
                    {
                        periodSum += (sample - previousRise) * trace.SecondsPerSample;
                        periodCount++;
                    }
                    previousRise = sample;
                }
                previous = current;
            }
            if (periodCount == 0 || periodSum <= 0) return 0;
            return periodCount / periodSum;
        }

        public static string FormatFrequency(double frequency)
        {
            if (frequency >= 1000000.0) return (frequency / 1000000.0).ToString("0.###", CultureInfo.InvariantCulture) + " MHz";
            if (frequency >= 1000.0) return (frequency / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + " kHz";
            return frequency.ToString("0.###", CultureInfo.InvariantCulture) + " Hz";
        }

        public static ScopeTrace FindChannel(IList<ScopeTrace> traces, int channel)
        {
            if (traces == null) return null;
            foreach (ScopeTrace trace in traces)
            {
                if (trace != null && trace.Channel == channel) return trace;
            }
            return null;
        }

        private static ScopeTrace FirstTimed(IList<ScopeTrace> traces)
        {
            if (traces == null) return null;
            foreach (ScopeTrace trace in traces)
            {
                if (trace != null && trace.SecondsPerSample > 0 && trace.LowVolts != null && trace.LowVolts.Length > 1) return trace;
            }
            return null;
        }

        private static ChannelDescription ParseDescription(string line)
        {
            int comma = line.IndexOf(',');
            if (comma < 0) throw new InvalidOperationException("A waveform channel line had no preamble.");
            int channel = line.StartsWith("CHAN2", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            string[] fields = line.Substring(comma + 1).Split(',');
            if (fields.Length < 9) throw new InvalidOperationException("A waveform preamble was short.");
            int type = ParseInt(fields[1]);
            int points = ParseInt(fields[2]);
            double secondsPerSample = ParseDouble(fields[4]);
            double timeOrigin = ParseDouble(fields[5]);
            double voltsPerCode = ParseDouble(fields[7]);
            double zeroCode = ParseDouble(fields[8]);
            double referenceCode = fields.Length > 9 ? ParseDouble(fields[9]) : 128;
            if (points <= 0 || points > 200000) throw new InvalidOperationException("A waveform point count was unexpected.");
            return new ChannelDescription(channel, type == 1, points, voltsPerCode, zeroCode, referenceCode, secondsPerSample, timeOrigin);
        }

        private static string ReadLine(byte[] payload, ref int offset)
        {
            int start = offset;
            while (offset < payload.Length && payload[offset] != (byte)'\n') offset++;
            if (offset >= payload.Length) throw new InvalidOperationException("The waveform header was cut short.");
            string line = Encoding.ASCII.GetString(payload, start, offset - start).Trim('\r');
            offset++;
            return line;
        }

        private static int ParseInt(string text)
        {
            int value;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                throw new InvalidOperationException("A waveform number was not an integer.");
            }
            return value;
        }

        private static double ParseDouble(string text)
        {
            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                throw new InvalidOperationException("A waveform number was not a value.");
            }
            return value;
        }

        private sealed class ChannelDescription
        {
            public readonly int Channel;
            public readonly bool Peak;
            public readonly int Points;
            public readonly double VoltsPerCode;
            public readonly double SecondsPerSample;
            public readonly double TimeOrigin;
            private readonly double zeroCode;
            private readonly double referenceCode;

            public ChannelDescription(int channel, bool peak, int points, double voltsPerCode, double zeroCode, double referenceCode, double secondsPerSample, double timeOrigin)
            {
                Channel = channel;
                Peak = peak;
                Points = points;
                VoltsPerCode = voltsPerCode;
                SecondsPerSample = secondsPerSample;
                TimeOrigin = timeOrigin;
                this.zeroCode = zeroCode;
                this.referenceCode = referenceCode;
            }

            public float Volts(byte code)
            {
                return (float)((code - referenceCode - zeroCode) * VoltsPerCode);
            }
        }
    }
}
