using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ZoyiScope
{
    // One soft-key tile like the four along the bottom of the OpenOSC screen.
    // Clicking the body raises Activated; the two arrow buttons raise StepLower / StepUpper.
    internal sealed class SoftKey : Control
    {
        private const int ArrowWidth = 34;
        private const int ZoneNone = -1;
        private const int ZoneBody = 0;
        private const int ZoneLower = 1;
        private const int ZoneUpper = 2;

        private string title = string.Empty;
        private string valueText = string.Empty;
        private Color accent = ScopeTheme.Channel1;
        private bool selected;
        private bool showArrows;
        private string lowerGlyph = "▼";
        private string upperGlyph = "▲";
        private int hoverZone = ZoneNone;
        private int pressedZone = ZoneNone;

        public event EventHandler Activated;
        public event EventHandler StepLower;
        public event EventHandler StepUpper;

        public SoftKey()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor,
                true);
            SetStyle(ControlStyles.Selectable, false); /* arrow keys stay with the scope, not the tile */
            BackColor = ScopeTheme.Panel;
            Cursor = Cursors.Hand;
            Margin = new Padding(4);
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Title
        {
            get { return title; }
            set { title = value ?? string.Empty; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ValueText
        {
            get { return valueText; }
            set { valueText = value ?? string.Empty; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color Accent
        {
            get { return accent; }
            set { accent = value; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Selected
        {
            get { return selected; }
            set { selected = value; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool ShowArrows
        {
            get { return showArrows; }
            set { showArrows = value; Invalidate(); }
        }

        public void SetGlyphs(string lower, string upper)
        {
            lowerGlyph = lower ?? string.Empty;
            upperGlyph = upper ?? string.Empty;
            Invalidate();
        }

        private Rectangle LowerRect
        {
            get
            {
                if (!showArrows) return Rectangle.Empty;
                int arrow = S(ArrowWidth);
                return new Rectangle(Width - arrow * 2 - S(12), S(8), arrow, Height - S(16));
            }
        }

        private int S(int pixels)
        {
            return ScopeTheme.Scale(this, pixels);
        }

        private Rectangle UpperRect
        {
            get
            {
                if (!showArrows) return Rectangle.Empty;
                return new Rectangle(Width - S(ArrowWidth) - S(8), S(8), S(ArrowWidth), Height - S(16));
            }
        }

        private int ZoneAt(Point point)
        {
            if (!ClientRectangle.Contains(point)) return ZoneNone;
            if (LowerRect.Contains(point)) return ZoneLower;
            if (UpperRect.Contains(point)) return ZoneUpper;
            return ZoneBody;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int zone = ZoneAt(e.Location);
            if (zone == hoverZone) return;
            hoverZone = zone;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hoverZone = ZoneNone;
            pressedZone = ZoneNone;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            pressedZone = ZoneAt(e.Location);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int zone = ZoneAt(e.Location);
            bool sameZone = zone == pressedZone;
            pressedZone = ZoneNone;
            Invalidate();
            if (!Enabled || !sameZone || e.Button != MouseButtons.Left) return;
            if (zone == ZoneLower && StepLower != null) StepLower(this, EventArgs.Empty);
            else if (zone == ZoneUpper && StepUpper != null) StepUpper(this, EventArgs.Empty);
            else if (zone == ZoneBody && Activated != null) Activated(this, EventArgs.Empty);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs paintArgs)
        {
            Graphics canvas = paintArgs.Graphics;
            canvas.Clear(BackColor);
            canvas.SmoothingMode = SmoothingMode.AntiAlias;

            Rectangle tile = new Rectangle(0, 0, Width - 1, Height - 1);
            bool active = Enabled;
            Color fill;
            if (selected && active) fill = accent;
            else if (active && hoverZone == ZoneBody) fill = ScopeTheme.PanelHover;
            else fill = ScopeTheme.PanelRaised;
            if (active && pressedZone == ZoneBody) fill = ScopeTheme.Blend(fill, Color.Black, 0.8f);

            using (GraphicsPath path = ScopeTheme.RoundedRect(tile, S(6)))
            using (Brush fillBrush = new SolidBrush(fill))
            {
                canvas.FillPath(fillBrush, path);
            }

            Color titleColor;
            Color valueColor;
            if (!active)
            {
                titleColor = ScopeTheme.Blend(ScopeTheme.TextDim, ScopeTheme.PanelRaised, 0.6f);
                valueColor = titleColor;
            }
            else if (selected)
            {
                titleColor = ScopeTheme.Blend(ScopeTheme.Ink, accent, 0.75f);
                valueColor = ScopeTheme.Ink;
            }
            else
            {
                titleColor = ScopeTheme.TextDim; /* OpenOSC: grey title, white value on an unselected key */
                valueColor = ScopeTheme.Text;
            }

            int textLeft = S(14);
            int textRight = showArrows ? LowerRect.Left - S(6) : Width - S(10);
            using (Font titleFont = new Font("Segoe UI", 8.5f))
            using (Font valueFont = new Font("Segoe UI Semibold", 12.5f))
            {
                int titleHeight = titleFont.Height;
                int valueHeight = valueFont.Height;
                int top = Math.Max(S(2), (Height - titleHeight - valueHeight) / 2);
                Rectangle titleBounds = new Rectangle(textLeft, top, Math.Max(10, textRight - textLeft), titleHeight);
                Rectangle valueBounds = new Rectangle(textLeft, top + titleHeight, Math.Max(10, textRight - textLeft), valueHeight);
                TextRenderer.DrawText(canvas, title, titleFont, titleBounds, titleColor, fill,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(canvas, valueText, valueFont, valueBounds, valueColor, fill,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }

            if (showArrows)
            {
                DrawArrow(canvas, LowerRect, lowerGlyph, ZoneLower, fill, active);
                DrawArrow(canvas, UpperRect, upperGlyph, ZoneUpper, fill, active);
            }
        }

        private void DrawArrow(Graphics canvas, Rectangle bounds, string glyph, int zone, Color tileFill, bool active)
        {
            Color buttonFill;
            if (selected && active) buttonFill = ScopeTheme.Blend(Color.Black, tileFill, 0.18f);
            else buttonFill = ScopeTheme.Panel;
            if (active && hoverZone == zone) buttonFill = selected ? ScopeTheme.Blend(Color.Black, tileFill, 0.32f) : ScopeTheme.PanelHover;
            if (active && pressedZone == zone) buttonFill = ScopeTheme.Blend(accent, buttonFill, 0.45f);

            using (GraphicsPath path = ScopeTheme.RoundedRect(bounds, 5))
            using (Brush buttonBrush = new SolidBrush(buttonFill))
            {
                canvas.FillPath(buttonBrush, path);
            }

            Color glyphColor;
            if (!active) glyphColor = ScopeTheme.Blend(ScopeTheme.TextDim, ScopeTheme.PanelRaised, 0.5f);
            else if (selected) glyphColor = ScopeTheme.Ink;
            else glyphColor = ScopeTheme.Text;
            using (Font glyphFont = new Font("Segoe UI Symbol", 10f))
            {
                TextRenderer.DrawText(canvas, glyph, glyphFont, bounds, glyphColor, buttonFill,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
    }
}
