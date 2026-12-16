using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ZoyiScope
{
    internal sealed class DmmLogPoint
    {
        public DateTime Time;     /* start of the point's period */
        public double Average;
        public double Minimum;
        public double Maximum;
        public int Count;         /* meter readings in this point */
    }

    // Strip-chart log of DMM readings. Each point covers one period (0.25 s .. 5 min) and keeps the
    // average, minimum and maximum of the meter readings that arrived in it. A new meter reading is
    // counted once (SYST:DMM:RES? sequence field). The log restarts when the meter function changes.
    internal sealed class DmmLog
    {
        public static readonly double[] Periods = { 0.25, 0.5, 1, 2, 5, 10, 30, 60, 300 };
        public static readonly double[] Spans = { 10, 30, 60, 120, 300, 600, 1800, 3600, 7200, 21600, 43200, 86400 };
        public const int MaxPoints = 200000;

        private readonly List<DmmLogPoint> points = new List<DmmLogPoint>();
        private int function = -1;
        private double period = 0.5;
        private DateTime bucketStart;
        private double sum;
        private double minimum;
        private double maximum;
        private int count;
        private long lastSequence = long.MinValue;

        public IList<DmmLogPoint> Points
        {
            get { return points; }
        }

        public int Function
        {
            get { return function; }
        }

        public double Period
        {
            get { return period; }
        }

        // Returns true when the function changed and the log restarted.
        public bool Add(DmmReading reading, DateTime now)
        {
            if (reading == null) return false;
            bool restarted = false;
            if (reading.Function != function)
            {
                Clear();
                function = reading.Function;
                restarted = true;
            }
            if (reading.Sequence == lastSequence) return restarted; /* the meter has no new reading yet */
            lastSequence = reading.Sequence;
            if (reading.Health != 0 || double.IsNaN(reading.Value) || double.IsInfinity(reading.Value)) return restarted;

            if (count > 0 && (now - bucketStart).TotalSeconds >= period) Flush();
            if (count == 0)
            {
                bucketStart = now;
                minimum = double.MaxValue;
                maximum = double.MinValue;
                sum = 0;
            }
            sum += reading.Value;
            minimum = Math.Min(minimum, reading.Value);
            maximum = Math.Max(maximum, reading.Value);
            count++;
            if (period <= Periods[0]) Flush(); /* the shortest period: every reading is a point */
            return restarted;
        }

        public void SetPeriod(double seconds)
        {
            Flush();
            period = seconds;
        }

        public void Clear()
        {
            points.Clear();
            count = 0;
            lastSequence = long.MinValue;
        }

        private void Flush()
        {
            if (count == 0) return;
            DmmLogPoint point = new DmmLogPoint();
            point.Time = bucketStart;
            point.Average = sum / count;
            point.Minimum = minimum;
            point.Maximum = maximum;
            point.Count = count;
            points.Add(point);
            count = 0;
            if (points.Count > MaxPoints) points.RemoveRange(0, points.Count - MaxPoints);
        }

        // Index of the first point at or after time (binary search; points are in time order).
        public int FirstIndexAtOrAfter(DateTime time)
        {
            int low = 0;
            int high = points.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (points[middle].Time < time) low = middle + 1;
                else high = middle;
            }
            return low;
        }

        public void SaveCsv(string path, string identity)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("# ZoyiScope DMM log");
            text.AppendLine("# meter," + (identity ?? string.Empty));
            text.AppendLine("# function," + Dmm.FunctionLabel(function));
            text.AppendLine("# unit," + Dmm.BaseUnit(function));
            text.AppendLine("# point period s," + period.ToString("R", CultureInfo.InvariantCulture));
            text.AppendLine("time,seconds,average,minimum,maximum,readings");
            DateTime first = points.Count > 0 ? points[0].Time : DateTime.Now;
            foreach (DmmLogPoint point in points)
            {
                text.Append(point.Time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append(',');
                text.Append((point.Time - first).TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture)).Append(',');
                text.Append(point.Average.ToString("G9", CultureInfo.InvariantCulture)).Append(',');
                text.Append(point.Minimum.ToString("G9", CultureInfo.InvariantCulture)).Append(',');
                text.Append(point.Maximum.ToString("G9", CultureInfo.InvariantCulture)).Append(',');
                text.Append(point.Count.ToString(CultureInfo.InvariantCulture)).AppendLine();
            }
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));
        }

        public static string PeriodText(double seconds)
        {
            if (seconds < 1) return seconds.ToString("0.##", CultureInfo.InvariantCulture) + " s";
            if (seconds < 60) return seconds.ToString("0", CultureInfo.InvariantCulture) + " s";
            return (seconds / 60).ToString("0", CultureInfo.InvariantCulture) + " min";
        }

        public static string SpanText(double seconds)
        {
            if (seconds < 60) return seconds.ToString("0", CultureInfo.InvariantCulture) + " s";
            if (seconds < 3600) return (seconds / 60).ToString("0", CultureInfo.InvariantCulture) + " min";
            return (seconds / 3600).ToString("0", CultureInfo.InvariantCulture) + " h";
        }

        // Next value in a ladder, or the same value at either end.
        public static double Step(double[] ladder, double current, int direction)
        {
            int index = 0;
            for (int position = 0; position < ladder.Length; position++)
            {
                if (Math.Abs(ladder[position] - current) < current * 1e-6) index = position;
            }
            index = Math.Max(0, Math.Min(ladder.Length - 1, index + direction));
            return ladder[index];
        }
    }
}
