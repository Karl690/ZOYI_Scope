using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace ZoyiScope
{
    // Multimeter display laid out like the OpenOSC DMM screen. Two modes:
    // Meter: function and status on top, a big fixed-width reading, a vertical range bar on the right,
    //        MIN / MAX / AVG / N from the meter's statistics at the bottom.
    // Chart: the reading on one line, then a strip chart of the DMM log (newest point at the right edge).
    internal sealed class DmmScreen : Control
    {
        public static readonly Color Digits = Color.FromArgb(255, 170, 40); /* OpenOSC multimeter amber */

        private DmmReading reading;
        private DmmStats stats;
        private double[] ranges = new double[0];
        private ScreenState state = ScreenState.Offline;
        private string statusText = "Not connected";
        private bool chartMode;
        private DmmLog log;
        private double chartSpan = 60;

        public DmmScreen()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            BackColor = ScopeTheme.Background;
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public ScreenState State
        {
            get { return state; }
            set { state = value; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string StatusText
        {
            get { return statusText; }
            set { statusText = value ?? string.Empty; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool ChartMode
        {
            get { return chartMode; }
            set { chartMode = value; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public DmmLog Log
        {
            get { return log; }
            set { log = value; Invalidate(); }
        }

        /// <summary>Seconds of the log shown across the chart.</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public double ChartSpan
        {
            get { return chartSpan; }
            set { chartSpan = value > 0 ? value : 60; Invalidate(); }
        }

        public DmmReading Reading
        {
            get { return reading; }
        }

        public double[] Ranges
        {
            get { return ranges; }
        }

        public void SetReading(DmmReading next)
        {
            reading = next;
            Invalidate();
        }

        public void SetStats(DmmStats next)
        {
            stats = next;
            Invalidate();
        }

        public void SetRanges(double[] next)
        {
            ranges = next ?? new double[0];
            Invalidate();
        }

        public void Clear()
        {
            reading = null;
            stats = null;
            ranges = new double[0];
            Invalidate();
        }

        // Full scale of the range in use, or 0 when unknown.
        public double FullScale()
        {
            if (reading == null || ranges.Length == 0) return 0;
            int index = reading.RangeIndex - 1; /* RES? range index is 1-based (zoyi_gui dmmpanel.cpp) */
            if (index >= 0 && index < ranges.Length) return ranges[index];
            return 0;
        }

        private int S(int pixels)
        {
            return ScopeTheme.Scale(this, pixels);
        }

        protected override void OnPaint(PaintEventArgs paintArgs)
        {
            Graphics canvas = paintArgs.Graphics;
            canvas.Clear(ScopeTheme.Background);
            canvas.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle area = Rectangle.Inflate(ClientRectangle, -S(18), -S(12));
            if (area.Width < 200 || area.Height < 160) return;

            int y = DrawHeader(canvas, area);
            if (reading == null && (!chartMode || log == null || log.Points.Count == 0))
            {
                Rectangle rest = new Rectangle(area.Left, y, area.Width, area.Bottom - y);
                using (Font waitFont = new Font("Segoe UI", 14f))
                {
                    TextRenderer.DrawText(canvas, statusText.Length > 0 ? statusText : "waiting for a reading...", waitFont, rest,
                        ScopeTheme.TextDim, ScopeTheme.Background, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                }
                return;
            }
            if (chartMode)
            {
                PaintChartMode(canvas, area, y);
                return;
            }

            int statsHeight = S(86);
            int rangeHeight = S(28);
            int barColumn = S(130);
            Rectangle left = new Rectangle(area.Left, y, area.Width - barColumn - S(12), area.Bottom - statsHeight - y);
            Rectangle big = new Rectangle(left.Left, left.Top + S(4), left.Width, Math.Max(S(60), left.Height - rangeHeight - S(14)));
            DrawBigReading(canvas, big);
            Rectangle rangeRow = new Rectangle(left.Left, big.Bottom + S(4), left.Width, rangeHeight);
            DrawRangeRow(canvas, rangeRow);
            Rectangle barBounds = new Rectangle(area.Right - barColumn, y + S(10), barColumn, area.Bottom - statsHeight - y - S(22));
            DrawVerticalBar(canvas, barBounds);
            Rectangle statsRow = new Rectangle(area.Left, area.Bottom - statsHeight, area.Width, statsHeight);
            DrawStats(canvas, statsRow);
        }

        private int DrawHeader(Graphics canvas, Rectangle area)
        {
            string badgeText;
            Color badgeColor;
            bool held = reading != null && reading.Hold;
            switch (state)
            {
                case ScreenState.Live: badgeText = held ? "HOLD" : "LIVE"; badgeColor = held ? ScopeTheme.Hold : ScopeTheme.Live; break;
                case ScreenState.Waiting: badgeText = "WAIT"; badgeColor = ScopeTheme.Wait; break;
                case ScreenState.Hold: badgeText = "HOLD"; badgeColor = ScopeTheme.Hold; break;
                default: badgeText = "OFFLINE"; badgeColor = ScopeTheme.Offline; break;
            }
            using (Font badgeFont = new Font("Segoe UI Semibold", 11f))
            using (Font functionFont = new Font("Segoe UI Semibold", 20f))
            using (Font flagFont = new Font("Segoe UI Semibold", 12f))
            {
                int rowHeight = functionFont.Height + S(4);
                Size badgeSize = TextRenderer.MeasureText(badgeText, badgeFont);
                Rectangle badge = new Rectangle(area.Left, area.Top + (rowHeight - badgeFont.Height - S(6)) / 2, badgeSize.Width + S(10), badgeFont.Height + S(6));
                using (GraphicsPath path = ScopeTheme.RoundedRect(badge, S(4)))
                using (Brush badgeBrush = new SolidBrush(badgeColor))
                {
                    canvas.FillPath(badgeBrush, path);
                }
                TextRenderer.DrawText(canvas, badgeText, badgeFont, badge, ScopeTheme.Ink, badgeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                int function = reading != null ? reading.Function : (log != null ? log.Function : -1);
                string functionText = function < 0 ? "Multimeter" : Dmm.FunctionLabel(function);
                Rectangle functionBounds = new Rectangle(badge.Right + S(16), area.Top, area.Width / 2, rowHeight);
                TextRenderer.DrawText(canvas, functionText, functionFont, functionBounds, ScopeTheme.Text, ScopeTheme.Background,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                if (reading != null)
                {
                    string flags = string.Empty;
                    if (reading.Relative) flags += "REL   ";
                    if (reading.AutoRange == 1) flags += "AUTO";
                    else if (reading.AutoRange == 0) flags += "MANUAL";
                    TextRenderer.DrawText(canvas, flags.Trim(), flagFont, new Rectangle(area.Left, area.Top, area.Width, rowHeight),
                        ScopeTheme.Channel2, ScopeTheme.Background, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                return area.Top + rowHeight;
            }
        }

        private void ReadingText(out string number, out string unit, out Color color)
        {
            Dmm.Format(reading.Value, reading.Function, FullScale(), out number, out unit);
            color = Digits;
            if (reading.Health == Dmm.HealthOverload)
            {
                number = " OL";
                color = ScopeTheme.Hold;
            }
            else if (reading.Health != 0 || double.IsNaN(reading.Value))
            {
                number = Dmm.Dashes("00.000");
            }
        }

        private void DrawBigReading(Graphics canvas, Rectangle bounds)
        {
            string number;
            string unit;
            Color digitColor;
            ReadingText(out number, out unit, out digitColor);

            /* size the digits to fill the area: measure at 100 pt, then scale */
            float size;
            using (Font probe = new Font("Consolas", 100f, FontStyle.Bold))
            {
                Size measured = TextRenderer.MeasureText(canvas, " 0000.0", probe, Size.Empty, TextFormatFlags.NoPadding); /* widest pattern */
                float byWidth = 100f * (bounds.Width * 0.78f) / Math.Max(1, measured.Width);
                float byHeight = 100f * bounds.Height / Math.Max(1, probe.Height);
                size = Math.Max(20f, Math.Min(byWidth, byHeight * 0.95f));
            }
            DrawNumberAndUnit(canvas, bounds, number, unit, digitColor, size, true);
        }

        private void DrawNumberAndUnit(Graphics canvas, Rectangle bounds, string number, string unit, Color digitColor, float size, bool centered)
        {
            using (Font digitFont = new Font("Consolas", size, FontStyle.Bold))
            using (Font unitFont = new Font("Segoe UI Semibold", Math.Max(12f, size * 0.36f)))
            {
                Size digitSize = TextRenderer.MeasureText(canvas, number, digitFont, Size.Empty, TextFormatFlags.NoPadding);
                Size unitSize = TextRenderer.MeasureText(canvas, unit, unitFont, Size.Empty, TextFormatFlags.NoPadding);
                int total = digitSize.Width + S(14) + unitSize.Width;
                int x = centered ? bounds.Left + Math.Max(0, (bounds.Width - total) / 2) : bounds.Left;
                int digitTop = bounds.Top + Math.Max(0, (bounds.Height - digitSize.Height) / 2);
                TextRenderer.DrawText(canvas, number, digitFont, new Point(x, digitTop), digitColor, ScopeTheme.Background, TextFormatFlags.NoPadding);
                int unitTop = digitTop + digitSize.Height - unitSize.Height - (int)(digitSize.Height * 0.08f); /* sit on the digit baseline */
                TextRenderer.DrawText(canvas, unit, unitFont, new Point(x + digitSize.Width + S(14), unitTop), Digits, ScopeTheme.Background, TextFormatFlags.NoPadding);
            }
        }

        private void DrawRangeRow(Graphics canvas, Rectangle row)
        {
            double fullScale = FullScale();
            string left = string.Empty;
            if (fullScale > 0)
            {
                string number;
                string unit;
                Dmm.Format(fullScale, reading.Function, fullScale, out number, out unit);
                left = "Range " + TrimNumber(number) + " " + unit;
            }
            string middle = string.Empty;
            if (reading.SecondaryQuantity == 5 && !double.IsNaN(reading.Secondary) && reading.Secondary > 0)
            {
                middle = "f " + Waveform.ReadingFrequency(reading.Secondary).Trim();
            }
            string right = reading.Health != 0 && reading.Health != Dmm.HealthOverload ? Dmm.HealthName(reading.Health) : string.Empty;
            using (Font rowFont = new Font("Consolas", 12f))
            {
                TextRenderer.DrawText(canvas, left, rowFont, row, ScopeTheme.TextDim, ScopeTheme.Background,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(canvas, middle, rowFont, row, ScopeTheme.Text, ScopeTheme.Background,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(canvas, right, rowFont, row, ScopeTheme.Wait, ScopeTheme.Background,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        // Segmented vertical bar on the right: |reading| as a share of the range full scale, filled from the bottom.
        private void DrawVerticalBar(Graphics canvas, Rectangle bounds)
        {
            double fullScale = FullScale();
            int trackWidth = S(26);
            Rectangle track = new Rectangle(bounds.Right - trackWidth, bounds.Top, trackWidth, bounds.Height);
            int segments = Math.Max(10, Math.Min(50, track.Height / S(9)));
            double share = 0;
            if (fullScale > 0 && reading.Health == 0 && !double.IsNaN(reading.Value)) share = Math.Min(1.0, Math.Abs(reading.Value) / fullScale);
            if (reading.Health == Dmm.HealthOverload) share = 1.0;
            int lit = (int)Math.Round(share * segments);
            float segmentHeight = track.Height / (float)segments;
            using (Brush litBrush = new SolidBrush(reading.Health == Dmm.HealthOverload ? ScopeTheme.Hold : Digits))
            using (Brush darkBrush = new SolidBrush(ScopeTheme.PanelRaised))
            {
                for (int segment = 0; segment < segments; segment++)
                {
                    float top = track.Bottom - (segment + 1) * segmentHeight;
                    RectangleF cell = new RectangleF(track.Left, top + S(1), track.Width, Math.Max(1f, segmentHeight - S(2)));
                    canvas.FillRectangle(segment < lit ? litBrush : darkBrush, cell);
                }
            }
            if (fullScale <= 0) return;
            string unitText;
            string ignored;
            Dmm.Format(fullScale, reading.Function, fullScale, out ignored, out unitText);
            using (Font tickFont = new Font("Segoe UI", 9f))
            using (Pen tickPen = new Pen(ScopeTheme.Grid))
            {
                for (int tick = 0; tick <= 5; tick++)
                {
                    int tickY = track.Bottom - (int)Math.Round(track.Height * tick / 5.0);
                    canvas.DrawLine(tickPen, track.Left - S(8), tickY, track.Left - S(3), tickY);
                    string number;
                    string unit;
                    Dmm.Format(fullScale * tick / 5.0, reading.Function, fullScale, out number, out unit);
                    string label = TrimNumber(number) + (tick == 5 ? " " + unitText : string.Empty);
                    Size size = TextRenderer.MeasureText(label, tickFont);
                    int labelY = Math.Max(track.Top - S(2), Math.Min(track.Bottom - size.Height + S(2), tickY - size.Height / 2));
                    TextRenderer.DrawText(canvas, label, tickFont, new Point(track.Left - S(10) - size.Width, labelY), ScopeTheme.TextDim, ScopeTheme.Background);
                }
            }
        }

        private string[] StatsValues(out string unit)
        {
            string[] values = new string[4];
            unit = string.Empty;
            if (stats != null && stats.Count > 0 && reading != null)
            {
                double fullScale = FullScale();
                string number;
                Dmm.Format(stats.Minimum, reading.Function, fullScale, out number, out unit);
                values[0] = number;
                Dmm.Format(stats.Maximum, reading.Function, fullScale, out number, out unit);
                values[1] = number;
                Dmm.Format(stats.Average, reading.Function, fullScale, out number, out unit);
                values[2] = number;
                values[3] = stats.Count.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                values[0] = values[1] = values[2] = " -----";
                values[3] = "0";
            }
            return values;
        }

        private void DrawStats(Graphics canvas, Rectangle row)
        {
            using (Pen linePen = new Pen(ScopeTheme.Border))
            {
                canvas.DrawLine(linePen, row.Left, row.Top, row.Right, row.Top);
            }
            string[] labels = { "MIN", "MAX", "AVG", "N" };
            string unit;
            string[] values = StatsValues(out unit);

            int columnWidth = row.Width / 4;
            using (Font labelFont = new Font("Segoe UI Semibold", 10f))
            using (Font valueFont = new Font("Consolas", 20f, FontStyle.Bold))
            using (Font unitFont = new Font("Segoe UI", 11f))
            {
                for (int column = 0; column < 4; column++)
                {
                    Rectangle cell = new Rectangle(row.Left + column * columnWidth, row.Top + S(10), columnWidth, row.Height - S(10));
                    TextRenderer.DrawText(canvas, labels[column], labelFont, new Point(cell.Left, cell.Top), ScopeTheme.TextDim, ScopeTheme.Background, TextFormatFlags.NoPadding);
                    int valueTop = cell.Top + labelFont.Height + S(4);
                    TextRenderer.DrawText(canvas, values[column], valueFont, new Point(cell.Left - S(4), valueTop), ScopeTheme.Text, ScopeTheme.Background, TextFormatFlags.NoPadding);
                    if (column < 3 && unit.Length > 0)
                    {
                        Size valueSize = TextRenderer.MeasureText(canvas, values[column], valueFont, Size.Empty, TextFormatFlags.NoPadding);
                        int unitTop = valueTop + valueFont.Height - unitFont.Height - S(3);
                        TextRenderer.DrawText(canvas, unit, unitFont, new Point(cell.Left - S(4) + valueSize.Width + S(6), unitTop), ScopeTheme.TextDim, ScopeTheme.Background, TextFormatFlags.NoPadding);
                    }
                }
            }
        }

        // ---------- strip chart ----------

        private void PaintChartMode(Graphics canvas, Rectangle area, int y)
        {
            int readingHeight = S(64);
            Rectangle readingRow = new Rectangle(area.Left, y + S(2), area.Width, readingHeight);
            if (reading != null)
            {
                string number;
                string unit;
                Color digitColor;
                ReadingText(out number, out unit, out digitColor);
                DrawNumberAndUnit(canvas, new Rectangle(readingRow.Left, readingRow.Top, readingRow.Width / 2, readingRow.Height), number, unit, digitColor, 34f, false);

                string statsUnit;
                string[] values = StatsValues(out statsUnit);
                string summary = "MIN " + values[0].Trim() + "   MAX " + values[1].Trim() + "   AVG " + values[2].Trim() + (statsUnit.Length > 0 ? " " + statsUnit : string.Empty) + "   N " + values[3];
                using (Font summaryFont = new Font("Consolas", 12f))
                {
                    TextRenderer.DrawText(canvas, summary, summaryFont, readingRow, ScopeTheme.TextDim, ScopeTheme.Background,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }

            int footerHeight = S(22);
            Rectangle chart = new Rectangle(area.Left, readingRow.Bottom + S(8), area.Width, area.Bottom - footerHeight - readingRow.Bottom - S(12));
            int pointCount = DrawStripChart(canvas, chart);

            string footer = "Point every " + DmmLog.PeriodText(log != null ? log.Period : 0.5)
                + "    Span " + DmmLog.SpanText(chartSpan)
                + "    " + pointCount.ToString(CultureInfo.InvariantCulture) + " of " + (log != null ? log.Points.Count : 0).ToString(CultureInfo.InvariantCulture) + " points shown"
                + "    Mouse wheel: zoom";
            using (Font footerFont = new Font("Segoe UI", 9.5f))
            {
                TextRenderer.DrawText(canvas, footer, footerFont, new Rectangle(area.Left, area.Bottom - footerHeight, area.Width, footerHeight),
                    ScopeTheme.TextDim, ScopeTheme.Background, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        // Returns the number of log points drawn.
        private int DrawStripChart(Graphics canvas, Rectangle chart)
        {
            int function = log != null ? log.Function : -1;
            string baseUnit = Dmm.BaseUnit(function);
            IList<DmmLogPoint> points = log != null ? log.Points : new List<DmmLogPoint>();

            DateTime end = state == ScreenState.Live || points.Count == 0 ? DateTime.Now : points[points.Count - 1].Time;
            DateTime start = end.AddSeconds(-chartSpan);
            int first = log != null ? log.FirstIndexAtOrAfter(start) : 0;
            int count = points.Count - first;

            /* value range of the visible points */
            double low = double.MaxValue;
            double high = double.MinValue;
            for (int index = first; index < points.Count; index++)
            {
                low = Math.Min(low, points[index].Minimum);
                high = Math.Max(high, points[index].Maximum);
            }
            if (count == 0)
            {
                low = 0;
                high = 1;
            }
            if (high - low < Math.Max(Math.Abs(high), Math.Abs(low)) * 1e-4 || high - low < 1e-12)
            {
                double pad = Math.Max(Math.Abs(high) * 0.01, 1e-6);
                low -= pad;
                high += pad;
            }
            double step = NiceStep((high - low) / 6.0);
            double axisLow = Math.Floor(low / step) * step;
            double axisHigh = Math.Ceiling(high / step) * step;
            if (axisHigh - axisLow < step) axisHigh = axisLow + step;

            double factor;
            string prefix;
            Dmm.ChoosePrefix(Math.Max(Math.Abs(axisLow), Math.Abs(axisHigh)), out factor, out prefix);
            int decimals = Math.Max(0, Math.Min(6, (int)Math.Ceiling(-Math.Log10(step / factor) - 1e-9)));
            string valuePattern = "0" + (decimals > 0 ? "." + new string('0', decimals) : string.Empty);

            using (Font axisFont = new Font("Segoe UI", 9f))
            {
                int labelWidth = 0;
                int gridLines = (int)Math.Round((axisHigh - axisLow) / step);
                for (int line = 0; line <= gridLines; line++)
                {
                    double value = axisLow + line * step;
                    labelWidth = Math.Max(labelWidth, TextRenderer.MeasureText(AxisLabel(value, factor, valuePattern), axisFont).Width);
                }
                Rectangle plot = new Rectangle(chart.Left + labelWidth + S(10), chart.Top + S(18), chart.Width - labelWidth - S(10), chart.Height - S(18) - axisFont.Height - S(8));
                if (plot.Width < 50 || plot.Height < 40) return 0;

                using (Brush plotBrush = new SolidBrush(ScopeTheme.Blend(ScopeTheme.Background, Color.White, 0.97f)))
                {
                    canvas.FillRectangle(plotBrush, plot);
                }
                TextRenderer.DrawText(canvas, prefix + baseUnit, axisFont, new Point(chart.Left, chart.Top), ScopeTheme.TextDim, ScopeTheme.Background);

                using (Pen gridPen = new Pen(ScopeTheme.Grid))
                {
                    gridPen.DashStyle = DashStyle.Dot;
                    for (int line = 0; line <= gridLines; line++)
                    {
                        double value = axisLow + line * step;
                        int gridY = ValueY(value, axisLow, axisHigh, plot);
                        canvas.DrawLine(gridPen, plot.Left, gridY, plot.Right, gridY);
                        string label = AxisLabel(value, factor, valuePattern);
                        Size size = TextRenderer.MeasureText(label, axisFont);
                        TextRenderer.DrawText(canvas, label, axisFont, new Point(plot.Left - S(6) - size.Width, gridY - size.Height / 2), ScopeTheme.TextDim, ScopeTheme.Background);
                    }

                    double timeStep = NiceTimeStep(chartSpan / 8.0);
                    long stepTicks = (long)(timeStep * TimeSpan.TicksPerSecond);
                    DateTime tick = new DateTime((start.Ticks + stepTicks - 1) / stepTicks * stepTicks, start.Kind);
                    string timeFormat = timeStep >= 60 ? "HH:mm" : "HH:mm:ss";
                    for (; tick <= end; tick = tick.AddTicks(stepTicks))
                    {
                        int tickX = TimeX(tick, start, plot);
                        canvas.DrawLine(gridPen, tickX, plot.Top, tickX, plot.Bottom);
                        string label = tick.ToString(timeFormat, CultureInfo.InvariantCulture);
                        Size size = TextRenderer.MeasureText(label, axisFont);
                        int labelX = Math.Max(plot.Left, Math.Min(plot.Right - size.Width, tickX - size.Width / 2));
                        TextRenderer.DrawText(canvas, label, axisFont, new Point(labelX, plot.Bottom + S(4)), ScopeTheme.TextDim, ScopeTheme.Background);
                    }
                }
                using (Pen framePen = new Pen(ScopeTheme.Border))
                {
                    canvas.DrawRectangle(framePen, plot);
                }

                if (count == 0)
                {
                    using (Font emptyFont = new Font("Segoe UI", 12f))
                    {
                        TextRenderer.DrawText(canvas, "no points in this span yet", emptyFont, plot, ScopeTheme.TextDim, ScopeTheme.Background,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    }
                    return 0;
                }

                Region oldClip = canvas.Clip;
                canvas.SetClip(plot);
                double gapSeconds = Math.Max(1.0, (log != null ? log.Period : 0.5) * 4);
                if (count > plot.Width)
                {
                    DrawColumns(canvas, points, first, start, plot, axisLow, axisHigh);
                }
                else
                {
                    DrawEnvelopeAndLine(canvas, points, first, start, plot, axisLow, axisHigh, gapSeconds);
                }
                canvas.Clip = oldClip;
            }
            return count;
        }

        private static string AxisLabel(double value, double factor, string pattern)
        {
            string label = (value / factor).ToString(pattern, CultureInfo.InvariantCulture);
            if (label.StartsWith("-", StringComparison.Ordinal) && label.Trim('-', '0', '.').Length == 0) label = label.Substring(1); /* no "-0.00" */
            return label;
        }

        // Many points per pixel: one min..max line per pixel column, then the column averages.
        private void DrawColumns(Graphics canvas, IList<DmmLogPoint> points, int first, DateTime start, Rectangle plot, double axisLow, double axisHigh)
        {
            int columns = plot.Width;
            double[] columnLow = new double[columns];
            double[] columnHigh = new double[columns];
            double[] columnSum = new double[columns];
            int[] columnCount = new int[columns];
            for (int index = first; index < points.Count; index++)
            {
                int column = TimeX(points[index].Time, start, plot) - plot.Left;
                if (column < 0 || column >= columns) continue;
                if (columnCount[column] == 0)
                {
                    columnLow[column] = points[index].Minimum;
                    columnHigh[column] = points[index].Maximum;
                }
                else
                {
                    columnLow[column] = Math.Min(columnLow[column], points[index].Minimum);
                    columnHigh[column] = Math.Max(columnHigh[column], points[index].Maximum);
                }
                columnSum[column] += points[index].Average;
                columnCount[column]++;
            }
            using (Pen bandPen = new Pen(Color.FromArgb(110, Digits)))
            using (Pen linePen = new Pen(Digits, S(2)))
            {
                Point previous = Point.Empty;
                bool havePrevious = false;
                for (int column = 0; column < columns; column++)
                {
                    if (columnCount[column] == 0) continue;
                    int x = plot.Left + column;
                    canvas.DrawLine(bandPen, x, ValueY(columnLow[column], axisLow, axisHigh, plot), x, ValueY(columnHigh[column], axisLow, axisHigh, plot));
                    Point here = new Point(x, ValueY(columnSum[column] / columnCount[column], axisLow, axisHigh, plot));
                    if (havePrevious && here.X - previous.X <= 3) canvas.DrawLine(linePen, previous, here);
                    previous = here;
                    havePrevious = true;
                }
            }
        }

        // Few points: min..max band where a point holds several readings, the average line, and dots when sparse.
        private void DrawEnvelopeAndLine(Graphics canvas, IList<DmmLogPoint> points, int first, DateTime start, Rectangle plot, double axisLow, double axisHigh, double gapSeconds)
        {
            List<PointF> line = new List<PointF>();
            using (Brush bandBrush = new SolidBrush(Color.FromArgb(60, Digits)))
            using (Pen linePen = new Pen(Digits, S(2)))
            using (Brush dotBrush = new SolidBrush(Digits))
            {
                linePen.LineJoin = LineJoin.Round;
                bool sparse = points.Count - first < plot.Width / 8;
                for (int index = first; index < points.Count; index++)
                {
                    DmmLogPoint point = points[index];
                    if (index > first && (point.Time - points[index - 1].Time).TotalSeconds > gapSeconds)
                    {
                        if (line.Count > 1) canvas.DrawLines(linePen, line.ToArray());
                        line.Clear(); /* no reading for a while: break the line */
                    }
                    int x = TimeX(point.Time, start, plot);
                    if (point.Maximum > point.Minimum)
                    {
                        int top = ValueY(point.Maximum, axisLow, axisHigh, plot);
                        int bottom = ValueY(point.Minimum, axisLow, axisHigh, plot);
                        canvas.FillRectangle(bandBrush, x - S(1), top, S(3), Math.Max(1, bottom - top));
                    }
                    PointF here = new PointF(x, ValueY(point.Average, axisLow, axisHigh, plot));
                    line.Add(here);
                    if (sparse) canvas.FillEllipse(dotBrush, here.X - S(3), here.Y - S(3), S(6), S(6));
                }
                if (line.Count > 1) canvas.DrawLines(linePen, line.ToArray());
            }
        }

        private int TimeX(DateTime time, DateTime start, Rectangle plot)
        {
            return plot.Left + (int)Math.Round((time - start).TotalSeconds / chartSpan * plot.Width);
        }

        private static int ValueY(double value, double axisLow, double axisHigh, Rectangle plot)
        {
            double share = (value - axisLow) / (axisHigh - axisLow);
            return plot.Bottom - (int)Math.Round(share * plot.Height);
        }

        private static double NiceStep(double rough)
        {
            if (!(rough > 0) || double.IsInfinity(rough)) return 1;
            double power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            double fraction = rough / power;
            double nice = fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10;
            return nice * power;
        }

        private static readonly double[] TimeSteps = { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 10800, 21600 };

        private static double NiceTimeStep(double rough)
        {
            foreach (double step in TimeSteps)
            {
                if (step >= rough) return step;
            }
            return TimeSteps[TimeSteps.Length - 1];
        }

        // " 025.00" -> "25" style label for ranges and ticks.
        private static string TrimNumber(string number)
        {
            string text = number.Trim();
            if (text.Contains("."))
            {
                text = text.TrimEnd('0').TrimEnd('.');
            }
            text = text.TrimStart('0');
            if (text.Length == 0 || text.StartsWith(".", StringComparison.Ordinal)) text = "0" + text;
            return text;
        }
    }
}
