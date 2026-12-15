using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace ZoyiScope
{
    internal sealed class ScopeScreen : Control
    {
        private string statusText = "Not connected";
        private List<ScopeTrace> traces = new List<ScopeTrace>();

        public ScopeScreen()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            BackColor = Color.FromArgb(11, 17, 32); /* same plot background as zoyi_gui */
            ForeColor = Color.FromArgb(148, 163, 184);
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string StatusText
        {
            get { return statusText; }
            set
            {
                statusText = value ?? string.Empty;
                Invalidate();
            }
        }

        public void ShowTraces(List<ScopeTrace> nextTraces)
        {
            traces = nextTraces ?? new List<ScopeTrace>();
            Invalidate();
        }

        public void ClearTraces()
        {
            ShowTraces(null);
        }

        protected override void OnPaint(PaintEventArgs paintArgs)
        {
            base.OnPaint(paintArgs);
            Graphics canvas = paintArgs.Graphics;
            Rectangle client = ClientRectangle;
            canvas.Clear(Color.FromArgb(11, 17, 32));
            Rectangle grid = PlotRectangle(client);
            if (grid.Width < 40 || grid.Height < 40) return;

            DrawGrid(canvas, grid);
            DrawTimeAxis(canvas, grid);
            DrawTriggerMarker(canvas, grid);
            if (traces == null || traces.Count == 0)
            {
                DrawWaiting(canvas, grid);
                return;
            }
            DrawTraces(canvas, grid);
            DrawGroundTags(canvas, grid);
        }

        private static Rectangle PlotRectangle(Rectangle client)
        {
            int left = 28;
            int top = 22;
            int rightMargin = 16;
            int bottomMargin = 8;
            return new Rectangle(client.Left + left, client.Top + top, Math.Max(1, client.Width - left - rightMargin), Math.Max(1, client.Height - top - bottomMargin));
        }

        private static void DrawGrid(Graphics canvas, Rectangle grid)
        {
            for (int column = 0; column <= 10; column++)
            {
                int columnX = grid.Left + (grid.Width * column) / 10;
                int alpha = column == 5 ? 255 : 204;
                using (Pen gridPen = new Pen(Color.FromArgb(alpha, 36, 52, 73)))
                {
                    canvas.DrawLine(gridPen, columnX, grid.Top, columnX, grid.Bottom);
                }
            }
            for (int row = 0; row <= 8; row++)
            {
                int rowY = grid.Top + (grid.Height * row) / 8;
                int alpha = row == 4 ? 255 : 204;
                using (Pen gridPen = new Pen(Color.FromArgb(alpha, 36, 52, 73)))
                {
                    canvas.DrawLine(gridPen, grid.Left, rowY, grid.Right, rowY);
                }
            }

            int midX = grid.Left + grid.Width / 2;
            int midY = grid.Top + grid.Height / 2;
            using (Pen tickPen = new Pen(Color.FromArgb(59, 80, 110)))
            {
                for (int tick = 0; tick <= 50; tick++)
                {
                    if (tick % 5 == 0) continue; /* division lines already mark these */
                    int tickX = grid.Left + (grid.Width * tick) / 50;
                    canvas.DrawLine(tickPen, tickX, midY - 3, tickX, midY + 3);
                }
                for (int tick = 0; tick <= 40; tick++)
                {
                    if (tick % 5 == 0) continue;
                    int tickY = grid.Top + (grid.Height * tick) / 40;
                    canvas.DrawLine(tickPen, midX - 3, tickY, midX + 3, tickY);
                }
            }
        }

        private void DrawTimeAxis(Graphics canvas, Rectangle grid)
        {
            ScopeTrace timed = FirstTimed();
            if (timed == null) return;
            double span = Waveform.ScreenSpan(timed);
            if (span <= 0) return;
            using (Font axisFont = new Font("Consolas", 8f))
            {
                int step = grid.Width < 780 ? 2 : 1;
                for (int division = 0; division <= 10; division += step)
                {
                    double time = timed.TimeOrigin + span * division / 10.0;
                    string label = Waveform.FormatTime(time);
                    int labelX = grid.Left + (grid.Width * division) / 10;
                    Size textSize = TextRenderer.MeasureText(label, axisFont);
                    int drawX = labelX - textSize.Width / 2;
                    if (division == 0) drawX = grid.Left;
                    if (division == 10) drawX = grid.Right - textSize.Width;
                    TextRenderer.DrawText(canvas, label, axisFont, new Point(drawX, 2), Color.FromArgb(148, 163, 184));
                }
            }
        }

        private void DrawTriggerMarker(Graphics canvas, Rectangle grid)
        {
            ScopeTrace timed = FirstTimed();
            if (timed == null) return;
            double span = Waveform.ScreenSpan(timed);
            if (span <= 0) return;
            double fraction = (0.0 - timed.TimeOrigin) / span; /* t = 0 is the trigger */
            if (fraction < 0 || fraction > 1) return;
            int triggerX = grid.Left + (int)Math.Round(grid.Width * fraction);
            using (Pen triggerPen = new Pen(Color.FromArgb(102, 251, 146, 60)))
            {
                triggerPen.DashPattern = new float[] { 2f, 5f };
                canvas.DrawLine(triggerPen, triggerX, grid.Top, triggerX, grid.Bottom);
            }
            Point[] triangle = new Point[]
            {
                new Point(triggerX, grid.Top - 1),
                new Point(triggerX - 6, grid.Top - 11),
                new Point(triggerX + 6, grid.Top - 11)
            };
            using (Brush triggerBrush = new SolidBrush(Color.FromArgb(251, 146, 60)))
            {
                canvas.FillPolygon(triggerBrush, triangle);
            }
        }

        private void DrawWaiting(Graphics canvas, Rectangle grid)
        {
            string message = string.IsNullOrEmpty(statusText) ? "waiting for frames..." : statusText;
            using (Font waitFont = new Font(Font.FontFamily, 12f))
            using (Brush waitBrush = new SolidBrush(ForeColor))
            {
                SizeF size = canvas.MeasureString(message, waitFont);
                float textX = grid.Left + (grid.Width - size.Width) / 2f;
                float textY = grid.Top + (grid.Height - size.Height) / 2f;
                canvas.DrawString(message, waitFont, waitBrush, textX, textY);
            }
        }

        private void DrawTraces(Graphics canvas, Rectangle grid)
        {
            System.Drawing.Drawing2D.SmoothingMode previousMode = canvas.SmoothingMode;
            canvas.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            canvas.SetClip(grid);
            foreach (ScopeTrace trace in traces)
            {
                Color traceColor = trace.Channel == 1 ? Color.FromArgb(56, 189, 248) : Color.FromArgb(250, 204, 21); /* CH2 blue, CH1 yellow */
                DrawTrace(canvas, grid, trace, traceColor);
            }
            canvas.ResetClip();
            canvas.SmoothingMode = previousMode;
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
            using (Pen glowPen = new Pen(Color.FromArgb(50, traceColor), 3.5f))
            using (Pen corePen = new Pen(traceColor, 1.6f))
            {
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

        private void DrawGroundTags(Graphics canvas, Rectangle grid)
        {
            int midY = grid.Top + grid.Height / 2;
            foreach (ScopeTrace trace in traces)
            {
                if (trace == null || trace.VoltsPerDivision <= 0) continue;
                Color traceColor = trace.Channel == 1 ? Color.FromArgb(56, 189, 248) : Color.FromArgb(250, 204, 21);
                Point[] tag = new Point[]
                {
                    new Point(grid.Left, midY),
                    new Point(grid.Left - 8, midY - 5),
                    new Point(grid.Left - 8, midY + 5)
                };
                using (Brush tagBrush = new SolidBrush(traceColor))
                {
                    canvas.FillPolygon(tagBrush, tag);
                }
                string channelNumber = trace.Channel == 1 ? "2" : "1";
                int labelY = trace.Channel == 1 ? midY + 2 : midY - 16; /* keep the two tags from sitting on each other */
                TextRenderer.DrawText(canvas, channelNumber, Font, new Point(2, labelY), traceColor);
            }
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
