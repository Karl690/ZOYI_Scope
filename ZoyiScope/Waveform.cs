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
            return FormatTime(secondsPerDivision) + "/div";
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

        public static double ScreenSpan(ScopeTrace trace)
        {
            if (trace == null || trace.LowVolts == null || trace.LowVolts.Length < 2) return 0;
            if (trace.SecondsPerSample <= 0) return 0;
            return (trace.LowVolts.Length - 1) * trace.SecondsPerSample;
        }

        private static string MeasureLine(ScopeTrace trace)
        {
            string channelName = trace.Channel == 1 ? "CH2" : "CH1";
            if (trace.LowVolts == null || trace.HighVolts == null || trace.LowVolts.Length == 0) return channelName;
            float minimum = float.MaxValue;
            float maximum = float.MinValue;
            int sampleCount = trace.LowVolts.Length;
            for (int sample = 0; sample < sampleCount; sample++)
            {
                if (trace.LowVolts[sample] < minimum) minimum = trace.LowVolts[sample];
                if (trace.HighVolts[sample] > maximum) maximum = trace.HighVolts[sample];
            }
            float peakToPeak = maximum - minimum;
            string text = channelName + "  Vpp " + FormatVolts(peakToPeak) + "  Max " + FormatVolts(maximum) + "  Min " + FormatVolts(minimum);
            double frequency = EstimateFrequency(trace, minimum, maximum);
            if (frequency > 0) text += "  " + FormatFrequency(frequency);
            return text;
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

        private static string FormatFrequency(double frequency)
        {
            if (frequency >= 1000000.0) return (frequency / 1000000.0).ToString("0.###", CultureInfo.InvariantCulture) + " MHz";
            if (frequency >= 1000.0) return (frequency / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + " kHz";
            return frequency.ToString("0.###", CultureInfo.InvariantCulture) + " Hz";
        }

        private static ScopeTrace FindChannel(IList<ScopeTrace> traces, int channel)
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
