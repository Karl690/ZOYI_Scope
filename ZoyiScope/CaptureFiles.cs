using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ZoyiScope
{
    // Writes what is on the PC screen to files on the PC. Nothing here talks to the meter.
    internal static class CaptureFiles
    {
        public static string DefaultFolder()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ZoyiScope");
        }

        // meterSecondsPerDivision: the meter's TIM:SCAL? value, or 0 when it was not read (then span / 10 is written).
        public static void SaveCsv(string path, IList<ScopeTrace> traces, string identity, DateTime when, double meterSecondsPerDivision)
        {
            CultureInfo invariant = CultureInfo.InvariantCulture;
            StringBuilder text = new StringBuilder();
            text.AppendLine("# ZOYI ZT-703S waveform");
            text.AppendLine("# Saved," + when.ToString("yyyy-MM-dd HH:mm:ss", invariant));
            if (!string.IsNullOrEmpty(identity)) text.AppendLine("# Meter," + identity.Replace(',', ' '));

            int rowCount = 0;
            StringBuilder header = new StringBuilder("Sample");
            foreach (ScopeTrace trace in traces)
            {
                string name = ScopeTheme.ChannelName(trace.Channel);
                int points = trace.LowVolts == null ? 0 : trace.LowVolts.Length;
                if (points > rowCount) rowCount = points;
                text.AppendLine("# " + name
                    + ",volts/div," + trace.VoltsPerDivision.ToString("G6", invariant)
                    + ",seconds/div," + (meterSecondsPerDivision > 0 ? meterSecondsPerDivision : Waveform.ScreenSpan(trace) / 10.0).ToString("G6", invariant)
                    + ",seconds/sample," + trace.SecondsPerSample.ToString("G6", invariant)
                    + ",points," + points.ToString(invariant));
                header.Append("," + name + " Time (s)," + name + " Min (V)," + name + " Max (V)");
            }
            text.AppendLine(header.ToString());

            for (int sample = 0; sample < rowCount; sample++)
            {
                text.Append(sample.ToString(invariant));
                foreach (ScopeTrace trace in traces)
                {
                    if (trace.LowVolts == null || sample >= trace.LowVolts.Length)
                    {
                        text.Append(",,,");
                        continue;
                    }
                    double time = trace.TimeOrigin + sample * trace.SecondsPerSample;
                    text.Append(',').Append(time.ToString("G7", invariant));
                    text.Append(',').Append(trace.LowVolts[sample].ToString("G6", invariant));
                    text.Append(',').Append(trace.HighVolts[sample].ToString("G6", invariant));
                }
                text.AppendLine();
            }
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
        }
    }
}
