using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace ZoyiScope
{
    internal enum ScreenState
    {
        Offline,
        Waiting,
        Live,
        Hold
    }

    // The scope display, laid out like the OpenOSC screen:
    // status row (badge, timebase, fps), one readout box per channel, then the grid and traces.
    internal sealed class ScopeScreen : Control
    {
        private const int MarkerWidth = 30;

        private string statusText = "Not connected";
        private string portText = string.Empty;
        private ScreenState state = ScreenState.Offline;
        private List<ScopeTrace> traces = new List<ScopeTrace>();
        private DateTime lastFrame = DateTime.MinValue;
        private double framesPerSecond;
        private double secondsPerDivision;
        private Rectangle lastGrid = Rectangle.Empty; /* plot area of the last on-screen paint, for hit tests */
        private bool draggingTrigger;
        private bool hoverTrigger;
        private int dragX;
        private double pendingFraction = -1;
        private DateTime pendingUntil = DateTime.MinValue;

        // Raised when the user drops the trigger arrow. The argument is the new position, 0..100 % of the screen.
        public event EventHandler<double> TriggerPositionChanged;

        public ScopeScreen()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            BackColor = ScopeTheme.Background;
            ForeColor = ScopeTheme.TextDim;
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string StatusText
        {
            get { return statusText; }
            set { statusText = value ?? string.Empty; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string PortText
        {
            get { return portText; }
            set { portText = value ?? string.Empty; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public ScreenState State
        {
            get { return state; }
            set { state = value; Invalidate(); }
        }

        // The meter's own seconds/div from TIM:SCAL?; 0 until it has been read.
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public double SecondsPerDivision
        {
            get { return secondsPerDivision; }
            set { secondsPerDivision = value > 0 ? value : 0; Invalidate(); }
        }

        public string TimebaseLabel()
        {
            if (secondsPerDivision > 0) return Waveform.FormatTime(secondsPerDivision) + "/div";
            return Waveform.TimebaseText(traces);
        }

        public IList<ScopeTrace> Traces
        {
            get { return traces.AsReadOnly(); }
        }

        public DateTime LastFrame
        {
            get { return lastFrame; }
        }

        public void ShowTraces(List<ScopeTrace> nextTraces)
        {
            traces = nextTraces ?? new List<ScopeTrace>();
            DateTime now = DateTime.Now;
            if (traces.Count > 0)
            {
                if (lastFrame != DateTime.MinValue)
                {
                    double seconds = (now - lastFrame).TotalSeconds;
                    if (seconds > 0 && seconds < 10)
                    {
                        double instant = 1.0 / seconds;
                        framesPerSecond = framesPerSecond <= 0 ? instant : framesPerSecond * 0.8 + instant * 0.2; /* smooth the counter */
                    }
                }
                lastFrame = now;
            }
            Invalidate();
        }

        public void ClearTraces()
        {
            traces = new List<ScopeTrace>();
            lastFrame = DateTime.MinValue;
            framesPerSecond = 0;
            Invalidate();
        }

        // Draws the same picture as the window into a bitmap, for the Capture button.
        public Bitmap RenderBitmap(int width, int height)
        {
            Bitmap bitmap = new Bitmap(Math.Max(320, width), Math.Max(240, height));
            using (Graphics canvas = Graphics.FromImage(bitmap))
            {
                Render(canvas, new Rectangle(0, 0, bitmap.Width, bitmap.Height), true);
            }
            return bitmap;
        }

        protected override void OnPaint(PaintEventArgs paintArgs)
        {
            Render(paintArgs.Graphics, ClientRectangle, false);
        }

        private void Render(Graphics canvas, Rectangle client, bool forFile)
        {
            canvas.Clear(ScopeTheme.Background);
            int headerHeight;
            int readoutHeight;
            using (Font headerFont = new Font("Segoe UI", 10.5f))
            using (Font valueFont = new Font("Segoe UI Semibold", 11f))
            using (Font axisFont = new Font("Segoe UI", 8.5f))
            {
                headerHeight = headerFont.Height + S(6);
                readoutHeight = valueFont.Height + S(8);
                axisHeight = axisFont.Height + S(4);
            }
            Rectangle header = new Rectangle(client.Left + S(8), client.Top + S(6), client.Width - S(16), headerHeight);
            DrawHeader(canvas, header, forFile);
            Rectangle readouts = new Rectangle(client.Left + S(8), header.Bottom + S(4), client.Width - S(16), readoutHeight);
            DrawReadouts(canvas, readouts);

            int gridTop = readouts.Bottom + axisHeight + S(10);
            int gridLeft = client.Left + S(MarkerWidth) + S(8);
            Rectangle grid = new Rectangle(
                gridLeft,
                gridTop,
                Math.Max(1, client.Right - S(18) - gridLeft),
                Math.Max(1, client.Bottom - gridTop - S(10)));
            if (grid.Width < 60 || grid.Height < 60) return;
            if (!forFile) lastGrid = grid;

            DrawGrid(canvas, grid);
            DrawTimeAxis(canvas, grid);
            DrawTriggerMarker(canvas, grid);
            if (traces == null || traces.Count == 0)
            {
                DrawWaiting(canvas, grid);
                return;
            }
            DrawTraces(canvas, grid);
            DrawChannelMarkers(canvas, grid);
        }

        private int axisHeight = 18;

        private int S(int pixels)
        {
            return ScopeTheme.Scale(this, pixels);
        }

        private void DrawHeader(Graphics canvas, Rectangle header, bool forFile)
        {
            string badgeText;
            Color badgeColor;
            switch (state)
            {
                case ScreenState.Live: badgeText = "LIVE"; badgeColor = ScopeTheme.Live; break;
                case ScreenState.Hold: badgeText = "HOLD"; badgeColor = ScopeTheme.Hold; break;
                case ScreenState.Waiting: badgeText = "WAIT"; badgeColor = ScopeTheme.Wait; break;
                default: badgeText = "OFFLINE"; badgeColor = ScopeTheme.Offline; break;
            }

            canvas.SmoothingMode = SmoothingMode.AntiAlias;
            using (Font badgeFont = new Font("Segoe UI Semibold", 10f))
            using (Font headerFont = new Font("Segoe UI", 10.5f))
            {
                Size badgeSize = TextRenderer.MeasureText(badgeText, badgeFont);
                Rectangle badge = new Rectangle(header.Left, header.Top, badgeSize.Width + S(10), header.Height);
                using (GraphicsPath path = ScopeTheme.RoundedRect(badge, S(4)))
                using (Brush badgeBrush = new SolidBrush(badgeColor))
                {
                    canvas.FillPath(badgeBrush, path);
                }
                TextRenderer.DrawText(canvas, badgeText, badgeFont, badge, ScopeTheme.Ink, badgeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                int x = badge.Right + S(16);
                x = DrawHeaderText(canvas, headerFont, x, header, TimebaseLabel(), ScopeTheme.Text);
                x = DrawHeaderText(canvas, headerFont, x + S(14), header, "1  " + Waveform.ScaleText(traces, 0), ScopeTheme.Channel1);
                DrawHeaderText(canvas, headerFont, x + S(14), header, "2  " + Waveform.ScaleText(traces, 1), ScopeTheme.Channel2);

                string right;
                if (forFile)
                {
                    DateTime stamp = lastFrame == DateTime.MinValue ? DateTime.Now : lastFrame;
                    right = stamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                }
                else
                {
                    right = framesPerSecond > 0 && state == ScreenState.Live
                        ? framesPerSecond.ToString("0.0", CultureInfo.InvariantCulture) + " fps"
                        : string.Empty;
                }
                int points = PointCount();
                if (points > 0) right += (right.Length > 0 ? "     " : string.Empty) + points.ToString(CultureInfo.InvariantCulture) + " pts";
                if (portText.Length > 0) right += (right.Length > 0 ? "     " : string.Empty) + portText;
                TextRenderer.DrawText(canvas, right, headerFont, header, ScopeTheme.TextDim, ScopeTheme.Background,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        private static int DrawHeaderText(Graphics canvas, Font font, int x, Rectangle header, string text, Color color)
        {
            Size size = TextRenderer.MeasureText(canvas, text, font, Size.Empty, TextFormatFlags.NoPadding);
            Rectangle bounds = new Rectangle(x, header.Top, size.Width + 2, header.Height);
            TextRenderer.DrawText(canvas, text, font, bounds, color, ScopeTheme.Background,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return bounds.Right;
        }

        private void DrawReadouts(Graphics canvas, Rectangle area)
        {
            int gap = S(10);
            int boxWidth = (area.Width - gap) / 2;
            for (int channelIndex = 0; channelIndex < 2; channelIndex++)
            {
                Rectangle box = new Rectangle(area.Left + channelIndex * (boxWidth + gap), area.Top, boxWidth, area.Height);
                DrawReadoutBox(canvas, box, channelIndex);
            }
        }

        private void DrawReadoutBox(Graphics canvas, Rectangle box, int channelIndex)
        {
            Color accent = ScopeTheme.ChannelColor(channelIndex);
            Color fill = ScopeTheme.Blend(accent, ScopeTheme.Background, 0.12f);
            canvas.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = ScopeTheme.RoundedRect(box, 3))
            using (Brush fillBrush = new SolidBrush(fill))
            using (Pen borderPen = new Pen(ScopeTheme.Blend(accent, ScopeTheme.Background, 0.55f)))
            {
                canvas.FillPath(fillBrush, path);
                canvas.DrawPath(borderPen, path);
            }

            ScopeTrace trace = Waveform.FindChannel(traces, channelIndex);
            TraceStats stats = Waveform.Measure(trace);
            List<string[]> items = new List<string[]>();
            if (stats == null)
            {
                items.Add(new[] { ScopeTheme.ChannelName(channelIndex), "--" });
            }
            else
            {
                /* fixed-width strings in a monospace font: every slot keeps its place frame to frame */
                items.Add(new[] { "f", Waveform.ReadingFrequency(stats.Frequency) });
                items.Add(new[] { "Vpp", Waveform.ReadingVolts(stats.PeakToPeak) });
                items.Add(new[] { "RMS", Waveform.ReadingVolts(stats.Rms) });
                items.Add(new[] { "Mean", Waveform.ReadingVolts(stats.Mean) });
                items.Add(new[] { "Duty", Waveform.ReadingDuty(stats.Duty) });
            }

            Color labelColor = ScopeTheme.Blend(accent, fill, 0.6f);
            using (Font labelFont = new Font("Consolas", 10f))
            using (Font valueFont = new Font("Consolas", 11f, FontStyle.Bold))
            {
                int x = box.Left + S(10);
                int labelGap = S(4);
                int itemGap = S(12);
                foreach (string[] item in items)
                {
                    /* measure a run of zeros of the same length: MeasureText drops trailing spaces */
                    Size labelSize = TextRenderer.MeasureText(canvas, new string('0', item[0].Length), labelFont, Size.Empty, TextFormatFlags.NoPadding);
                    Size valueSize = TextRenderer.MeasureText(canvas, new string('0', item[1].Length), valueFont, Size.Empty, TextFormatFlags.NoPadding);
                    int needed = labelSize.Width + labelGap + valueSize.Width;
                    if (x + needed > box.Right - S(8)) break; /* drop readouts that do not fit */
                    Rectangle labelBounds = new Rectangle(x, box.Top, labelSize.Width + 2, box.Height);
                    TextRenderer.DrawText(canvas, item[0], labelFont, labelBounds, labelColor, fill,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    Rectangle valueBounds = new Rectangle(x + labelSize.Width + labelGap, box.Top, valueSize.Width + 2, box.Height);
                    TextRenderer.DrawText(canvas, item[1], valueFont, valueBounds, accent, fill,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    x += needed + itemGap;
                }
            }
        }

        // Width of one time division as a fraction of the plot. Uses the meter's TIM:SCAL? when known
        // (the OpenOSC screen is wider than 10 divisions), else 10 divisions across.
        private double DivisionFraction()
        {
            ScopeTrace timed = FirstTimed();
            double span = timed == null ? 0 : Waveform.ScreenSpan(timed);
            if (secondsPerDivision > 0 && span > 0)
            {
                double divisions = span / secondsPerDivision;
                if (divisions >= 4 && divisions <= 40) return 1.0 / divisions;
            }
            return 0.1;
        }

        private static int ColumnCount(double fraction)
        {
            return (int)Math.Floor(1.0 / fraction + 1e-6); /* whole divisions; a partial one may be left at the right */
        }

        private void DrawGrid(Graphics canvas, Rectangle grid)
        {
            double fraction = DivisionFraction();
            int columns = ColumnCount(fraction);
            canvas.SmoothingMode = SmoothingMode.None;
            using (Pen gridPen = new Pen(Color.FromArgb(40, 46, 58)))
            {
                for (int column = 1; column <= columns; column++)
                {
                    int columnX = grid.Left + (int)Math.Round(grid.Width * fraction * column);
                    if (columnX >= grid.Right - 1) break;
                    canvas.DrawLine(gridPen, columnX, grid.Top, columnX, grid.Bottom);
                }
                for (int row = 1; row < 8; row++)
                {
                    int rowY = grid.Top + (grid.Height * row) / 8;
                    canvas.DrawLine(gridPen, grid.Left, rowY, grid.Right, rowY);
                }
            }

            int midX = grid.Left + (int)Math.Round(grid.Width * fraction * Math.Round(columns / 2.0)); /* center axis sits on a division line */
            int midY = grid.Top + grid.Height / 2;
            using (Pen axisPen = new Pen(ScopeTheme.Grid))
            {
                axisPen.DashPattern = new float[] { 1f, 3f };
                canvas.DrawLine(axisPen, grid.Left, midY, grid.Right, midY);
                canvas.DrawLine(axisPen, midX, grid.Top, midX, grid.Bottom);
            }
            using (Pen tickPen = new Pen(ScopeTheme.Grid))
            {
                for (int tick = 1; tick < (columns + 1) * 5; tick++)
                {
                    if (tick % 5 == 0) continue; /* division lines already mark these */
                    int tickX = grid.Left + (int)Math.Round(grid.Width * fraction * tick / 5.0);
                    if (tickX >= grid.Right) break;
                    canvas.DrawLine(tickPen, tickX, midY - 3, tickX, midY + 3);
                }
                for (int tick = 1; tick < 40; tick++)
                {
                    if (tick % 5 == 0) continue;
                    int tickY = grid.Top + (grid.Height * tick) / 40;
                    canvas.DrawLine(tickPen, midX - 3, tickY, midX + 3, tickY);
                }
            }
            using (Pen framePen = new Pen(ScopeTheme.GridFrame))
            {
                canvas.DrawRectangle(framePen, grid);
            }
        }

        private void DrawTimeAxis(Graphics canvas, Rectangle grid)
        {
            ScopeTrace timed = FirstTimed();
            if (timed == null) return;
            double span = Waveform.ScreenSpan(timed);
            if (span <= 0) return;
            double fraction = DivisionFraction();
            int columns = ColumnCount(fraction);
            double divisionPixels = grid.Width * fraction;
            using (Font axisFont = new Font("Segoe UI", 8.5f))
            {
                int step = Math.Max(1, (int)Math.Ceiling(S(72) / Math.Max(1.0, divisionPixels))); /* keep labels apart */
                for (int division = 0; division <= columns; division += step)
                {
                    double time = timed.TimeOrigin + span * fraction * division;
                    if (Math.Abs(time) < span * 0.005) time = 0; /* the trigger column reads 0, not -1.25 µs */
                    string label = Waveform.FormatTime(Waveform.RoundSignificant(time, 3));
                    int labelX = grid.Left + (int)Math.Round(divisionPixels * division);
                    Size textSize = TextRenderer.MeasureText(label, axisFont);
                    int drawX = labelX - textSize.Width / 2;
                    if (division == 0) drawX = grid.Left;
                    if (drawX + textSize.Width > grid.Right) drawX = grid.Right - textSize.Width;
                    TextRenderer.DrawText(canvas, label, axisFont, new Point(drawX, grid.Top - axisHeight - S(8)), ScopeTheme.TextDim, ScopeTheme.Background);
                }
            }
        }

        // Where the trigger (t = 0) sits across the plot, 0..1, or -1 when unknown.
        // After a drag, the released spot is shown until the meter's new window arrives.
        private double TriggerFraction()
        {
            if (pendingFraction >= 0 && DateTime.UtcNow < pendingUntil) return pendingFraction;
            ScopeTrace timed = FirstTimed();
            if (timed == null) return -1;
            double span = Waveform.ScreenSpan(timed);
            if (span <= 0) return -1;
            return (0.0 - timed.TimeOrigin) / span; /* t = 0 is the trigger */
        }

        private void DrawTriggerMarker(Graphics canvas, Rectangle grid)
        {
            double fraction = draggingTrigger ? DragFraction(grid) : TriggerFraction();
            if (fraction < 0 || fraction > 1) return;
            int triggerX = grid.Left + (int)Math.Round(grid.Width * fraction);
            bool hot = draggingTrigger || hoverTrigger;
            canvas.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen triggerPen = new Pen(Color.FromArgb(hot ? 220 : 120, ScopeTheme.Trigger), hot ? 1.5f : 1f))
            {
                triggerPen.DashPattern = new float[] { 3f, 4f };
                canvas.DrawLine(triggerPen, triggerX, grid.Top, triggerX, grid.Bottom);
            }
            int half = hot ? S(8) : S(6);
            Point[] triangle = new Point[]
            {
                new Point(triggerX, grid.Top + 1),
                new Point(triggerX - half, grid.Top - S(10)),
                new Point(triggerX + half, grid.Top - S(10))
            };
            Color fill = hot ? ScopeTheme.Blend(Color.White, ScopeTheme.Trigger, 0.25f) : ScopeTheme.Trigger;
            using (Brush triggerBrush = new SolidBrush(fill))
            {
                canvas.FillPolygon(triggerBrush, triangle);
            }

            if (draggingTrigger)
            {
                string label = "Trigger " + (fraction * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + " %";
                using (Font labelFont = new Font("Consolas", 10f, FontStyle.Bold))
                {
                    Size size = TextRenderer.MeasureText(label, labelFont);
                    int labelX = Math.Max(grid.Left + S(4), Math.Min(grid.Right - size.Width - S(4), triggerX + S(10)));
                    Rectangle box = new Rectangle(labelX, grid.Top + S(6), size.Width + S(8), size.Height + S(4));
                    using (Brush boxBrush = new SolidBrush(ScopeTheme.Trigger))
                    {
                        canvas.FillRectangle(boxBrush, box);
                    }
                    TextRenderer.DrawText(canvas, label, labelFont, box, ScopeTheme.Ink, ScopeTheme.Trigger,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
        }

        // ---------- trigger drag ----------

        private double DragFraction(Rectangle grid)
        {
            if (grid.Width <= 0) return -1;
            double fraction = (dragX - grid.Left) / (double)grid.Width;
            return Math.Max(0, Math.Min(1, fraction));
        }

        private bool TriggerHit(Point point)
        {
            if (lastGrid.Width <= 0) return false;
            double fraction = TriggerFraction();
            if (fraction < 0 || fraction > 1) return false;
            int triggerX = lastGrid.Left + (int)Math.Round(lastGrid.Width * fraction);
            return Math.Abs(point.X - triggerX) <= S(10)
                && point.Y >= lastGrid.Top - S(18)
                && point.Y <= lastGrid.Top + S(6);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !TriggerHit(e.Location)) return;
            draggingTrigger = true;
            dragX = e.X;
            Capture = true;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (draggingTrigger)
            {
                dragX = e.X;
                Invalidate();
                return;
            }
            bool hit = TriggerHit(e.Location);
            Cursor = hit ? Cursors.SizeWE : Cursors.Default;
            if (hit != hoverTrigger)
            {
                hoverTrigger = hit;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!draggingTrigger || e.Button != MouseButtons.Left) return;
            dragX = e.X;
            double fraction = DragFraction(lastGrid);
            draggingTrigger = false;
            Capture = false;
            if (fraction < 0) return;
            pendingFraction = fraction;
            pendingUntil = DateTime.UtcNow.AddSeconds(2); /* hold the marker until the new window arrives */
            Invalidate();
            if (TriggerPositionChanged != null) TriggerPositionChanged(this, fraction * 100.0);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (draggingTrigger || !hoverTrigger) return;
            hoverTrigger = false;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!draggingTrigger || Capture) return;
            draggingTrigger = false; /* capture lost (Alt+Tab, Esc): drop the drag, send nothing */
            Invalidate();
        }

        private void DrawWaiting(Graphics canvas, Rectangle grid)
        {
            string message = string.IsNullOrEmpty(statusText) ? "waiting for frames..." : statusText;
            using (Font waitFont = new Font("Segoe UI", 14f))
            {
                TextRenderer.DrawText(canvas, message, waitFont, grid, ScopeTheme.TextDim, ScopeTheme.Background,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            }
        }

        private void DrawTraces(Graphics canvas, Rectangle grid)
        {
            canvas.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle clip = grid;
            clip.Inflate(-1, -1);
            canvas.SetClip(clip);
            foreach (ScopeTrace trace in traces)
            {
                DrawTrace(canvas, grid, trace, ScopeTheme.ChannelColor(trace.Channel));
            }
            canvas.ResetClip();
        }

        private static void DrawTrace(Graphics canvas, Rectangle grid, ScopeTrace trace, Color traceColor)
        {
            if (trace == null || trace.LowVolts == null || trace.HighVolts == null) return;
            int sampleCount = trace.LowVolts.Length;
            if (sampleCount < 2 || trace.HighVolts.Length != sampleCount) return;
            if (trace.VoltsPerDivision <= 0) return; /* no scale in the preamble */

            float pixelsPerVolt = (grid.Height / 8f) / (float)trace.VoltsPerDivision; /* eight vertical divisions, 0 V on the center line */
            int midY = grid.Top + grid.Height / 2;
            Point[] centers = new Point[sampleCount];
            for (int sample = 0; sample < sampleCount; sample++)
            {
                int sampleX = grid.Left + (int)((long)sample * (grid.Width - 1) / (sampleCount - 1));
                int lowY = VoltageToY(grid, midY, pixelsPerVolt, trace.LowVolts[sample]);
                int highY = VoltageToY(grid, midY, pixelsPerVolt, trace.HighVolts[sample]);
                centers[sample] = new Point(sampleX, (lowY + highY) / 2);
            }
            using (Pen glowPen = new Pen(Color.FromArgb(46, traceColor), 5f))
            using (Pen corePen = new Pen(traceColor, 1.7f))
            {
                glowPen.LineJoin = LineJoin.Round;
                corePen.LineJoin = LineJoin.Round;
                canvas.DrawLines(glowPen, centers);
                canvas.DrawLines(corePen, centers);
                for (int sample = 0; sample < sampleCount; sample++)
                {
                    int lowY = VoltageToY(grid, midY, pixelsPerVolt, trace.LowVolts[sample]);
                    int highY = VoltageToY(grid, midY, pixelsPerVolt, trace.HighVolts[sample]);
                    if (lowY != highY) canvas.DrawLine(corePen, centers[sample].X, lowY, centers[sample].X, highY); /* peak min/max */
                }
            }
        }

        // Numbered chips at the left edge, like OpenOSC. Both channels sit on 0 V, so CH1 goes above and CH2 below.
        private void DrawChannelMarkers(Graphics canvas, Rectangle grid)
        {
            int midY = grid.Top + grid.Height / 2;
            using (Font chipFont = new Font("Segoe UI Semibold", 9f))
            {
                foreach (ScopeTrace trace in traces)
                {
                    if (trace == null || trace.VoltsPerDivision <= 0) continue;
                    Color color = ScopeTheme.ChannelColor(trace.Channel);
                    int chipSize = S(16);
                    int chipTop = trace.Channel == 1 ? midY + 1 : midY - chipSize - 1;
                    Rectangle chip = new Rectangle(grid.Left - chipSize - S(6), chipTop, chipSize, chipSize);
                    using (Brush chipBrush = new SolidBrush(color))
                    {
                        canvas.FillRectangle(chipBrush, chip);
                        Point[] notch = new Point[]
                        {
                            new Point(chip.Right, chip.Top + S(3)),
                            new Point(chip.Right + S(5), chip.Top + chipSize / 2),
                            new Point(chip.Right, chip.Bottom - S(3))
                        };
                        canvas.FillPolygon(chipBrush, notch);
                    }
                    string number = trace.Channel == 1 ? "2" : "1";
                    TextRenderer.DrawText(canvas, number, chipFont, chip, ScopeTheme.Ink, color,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
        }

        private int PointCount()
        {
            int pointCount = 0;
            if (traces == null) return 0;
            foreach (ScopeTrace trace in traces)
            {
                if (trace != null && trace.LowVolts != null && trace.LowVolts.Length > pointCount) pointCount = trace.LowVolts.Length;
            }
            return pointCount;
        }

        private ScopeTrace FirstTimed()
        {
            if (traces == null) return null;
            foreach (ScopeTrace trace in traces)
            {
                if (trace != null && trace.SecondsPerSample > 0 && trace.LowVolts != null && trace.LowVolts.Length > 1) return trace;
            }
            return null;
        }

        private static int VoltageToY(Rectangle grid, int midY, float pixelsPerVolt, float volts)
        {
            int sampleY = midY - (int)Math.Round(volts * pixelsPerVolt);
            if (sampleY < grid.Top) return grid.Top;
            if (sampleY > grid.Bottom - 1) return grid.Bottom - 1;
            return sampleY;
        }
    }
}
