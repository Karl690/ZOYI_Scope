using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ZoyiScope
{
    // Signal generator display in the OpenOSC style: output badge, SET FREQUENCY in big digits, the wave and duty,
    // and a preview of two cycles of the waveform.
    internal sealed class GenScreen : Control
    {
        private GenState settings = new GenState();
        private ScreenState state = ScreenState.Offline;
        private string statusText = "Not connected";

        public GenScreen()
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
        public GenState Settings
        {
            get { return settings; }
            set { settings = value ?? new GenState(); Invalidate(); }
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

            bool on = settings.Output == 1;
            string badgeText = state == ScreenState.Offline ? "OFFLINE" : (settings.Output < 0 ? "OUTPUT ?" : (on ? "OUTPUT ON" : "OUTPUT OFF"));
            Color badgeColor = state == ScreenState.Offline ? ScopeTheme.Offline : (on ? ScopeTheme.Live : ScopeTheme.PanelHover);
            int rowHeight;
            using (Font badgeFont = new Font("Segoe UI Semibold", 11f))
            using (Font titleFont = new Font("Segoe UI Semibold", 20f))
            {
                rowHeight = titleFont.Height + S(4);
                Size badgeSize = TextRenderer.MeasureText(badgeText, badgeFont);
                Rectangle badge = new Rectangle(area.Left, area.Top + (rowHeight - badgeFont.Height - S(6)) / 2, badgeSize.Width + S(10), badgeFont.Height + S(6));
                using (GraphicsPath path = ScopeTheme.RoundedRect(badge, S(4)))
                using (Brush badgeBrush = new SolidBrush(badgeColor))
                {
                    canvas.FillPath(badgeBrush, path);
                }
                TextRenderer.DrawText(canvas, badgeText, badgeFont, badge, on ? ScopeTheme.Ink : ScopeTheme.Text, badgeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(canvas, "Signal generator", titleFont, new Rectangle(badge.Right + S(16), area.Top, area.Width / 2, rowHeight),
                    ScopeTheme.Text, ScopeTheme.Background, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                string wave = Gen.WaveLabel(settings.Wave);
                if (settings.Wave == Gen.Square && !double.IsNaN(settings.Duty)) wave += "   duty " + settings.Duty.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " %";
                TextRenderer.DrawText(canvas, wave, titleFont, new Rectangle(area.Left, area.Top, area.Width, rowHeight),
                    ScopeTheme.Channel2, ScopeTheme.Background, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            int y = area.Top + rowHeight + S(10);

            if (state == ScreenState.Offline || state == ScreenState.Waiting)
            {
                if (statusText.Length > 0)
                {
                    using (Font waitFont = new Font("Segoe UI", 14f))
                    {
                        TextRenderer.DrawText(canvas, statusText, waitFont, new Rectangle(area.Left, y, area.Width, area.Bottom - y),
                            ScopeTheme.TextDim, ScopeTheme.Background, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                    }
                    return;
                }
            }

            using (Font labelFont = new Font("Segoe UI Semibold", 12f))
            {
                TextRenderer.DrawText(canvas, "SET FREQUENCY", labelFont, new Point(area.Left, y), ScopeTheme.TextDim, ScopeTheme.Background, TextFormatFlags.NoPadding);
                y += labelFont.Height + S(4);
            }

            int previewHeight = Math.Max(S(90), (area.Bottom - y) * 2 / 5);
            Rectangle big = new Rectangle(area.Left, y, area.Width, area.Bottom - y - previewHeight - S(16));
            string number;
            string unit;
            Gen.FormatFrequency(settings.Frequency, out number, out unit);
            float size;
            using (Font probe = new Font("Consolas", 100f))
            {
                Size measured = TextRenderer.MeasureText(canvas, "000.000", probe, Size.Empty, TextFormatFlags.NoPadding);
                float byWidth = 100f * (big.Width * 0.72f) / Math.Max(1, measured.Width);
                float byHeight = 100f * big.Height / Math.Max(1, probe.Height);
                size = Math.Max(20f, Math.Min(byWidth, byHeight * 0.95f));
            }
            using (Font digitFont = new Font("Consolas", size))
            using (Font unitFont = new Font("Segoe UI Semibold", Math.Max(12f, size * 0.42f)))
            {
                Size digitSize = TextRenderer.MeasureText(canvas, number, digitFont, Size.Empty, TextFormatFlags.NoPadding);
                Size unitSize = TextRenderer.MeasureText(canvas, unit, unitFont, Size.Empty, TextFormatFlags.NoPadding);
                int digitTop = big.Top + Math.Max(0, (big.Height - digitSize.Height) / 2);
                TextRenderer.DrawText(canvas, number, digitFont, new Point(big.Left, digitTop), ScopeTheme.Text, ScopeTheme.Background, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(canvas, unit, unitFont, new Point(big.Right - unitSize.Width - S(20), digitTop + (digitSize.Height - unitSize.Height) / 2),
                    DmmScreen.Digits, ScopeTheme.Background, TextFormatFlags.NoPadding);
            }

            Rectangle preview = new Rectangle(area.Left, area.Bottom - previewHeight, area.Width, previewHeight);
            using (Font labelFont = new Font("Segoe UI Semibold", 12f))
            {
                TextRenderer.DrawText(canvas, "PREVIEW", labelFont, new Point(preview.Left, preview.Top), DmmScreen.Digits, ScopeTheme.Background, TextFormatFlags.NoPadding);
                preview = new Rectangle(preview.Left, preview.Top + labelFont.Height + S(8), preview.Width, preview.Height - labelFont.Height - S(8));
            }
            DrawPreview(canvas, preview);
        }

        // Two cycles of the selected wave, -1..1 scaled into the box.
        private void DrawPreview(Graphics canvas, Rectangle box)
        {
            using (Pen axisPen = new Pen(ScopeTheme.Grid))
            {
                axisPen.DashStyle = DashStyle.Dot;
                canvas.DrawLine(axisPen, box.Left, box.Top + box.Height / 2, box.Right, box.Top + box.Height / 2);
            }
            if (settings.Wave < 0 || settings.Wave == 6) /* unknown or arbitrary: no fixed shape */
            {
                using (Font noteFont = new Font("Segoe UI", 11f))
                {
                    TextRenderer.DrawText(canvas, settings.Wave == 6 ? "arbitrary waveform loaded on the meter" : "wave not known yet", noteFont, box,
                        ScopeTheme.TextDim, ScopeTheme.Background, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                return;
            }
            double duty = double.IsNaN(settings.Duty) ? 50 : Math.Max(1, Math.Min(99, settings.Duty));
            int steps = Math.Max(2, box.Width);
            PointF[] line = new PointF[steps + 1];
            for (int step = 0; step <= steps; step++)
            {
                double phase = 2.0 * step / steps; /* cycles */
                double fraction = phase - Math.Floor(phase);
                double value;
                switch (settings.Wave)
                {
                    case 1: value = fraction < duty / 100.0 ? 1 : -1; break;
                    case 2: value = fraction < 0.5 ? -1 + 4 * fraction : 3 - 4 * fraction; break;
                    case 3: value = Math.Max(0, Math.Sin(2 * Math.PI * fraction)) * 2 - 1; break;
                    case 4: value = Math.Abs(Math.Sin(2 * Math.PI * fraction)) * 2 - 1; break;
                    case 5: value = -1 + 2 * fraction; break;
                    default: value = Math.Sin(2 * Math.PI * fraction); break;
                }
                line[step] = new PointF(box.Left + step, (float)(box.Top + box.Height / 2.0 - value * box.Height * 0.42));
            }
            using (Pen wavePen = new Pen(settings.Output == 1 ? DmmScreen.Digits : ScopeTheme.Blend(DmmScreen.Digits, ScopeTheme.Background, 0.55f), S(2)))
            {
                wavePen.LineJoin = LineJoin.Round;
                canvas.DrawLines(wavePen, line);
            }
        }
    }
}
