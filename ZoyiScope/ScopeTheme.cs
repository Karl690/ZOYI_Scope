using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ZoyiScope
{
    // Colors follow the OpenOSC meter screen: black field, yellow CH1, cyan CH2, green LIVE badge.
    internal static class ScopeTheme
    {
        public static readonly Color Background = Color.FromArgb(6, 8, 12);
        public static readonly Color Panel = Color.FromArgb(16, 20, 28);
        public static readonly Color PanelRaised = Color.FromArgb(30, 36, 48);
        public static readonly Color PanelHover = Color.FromArgb(44, 52, 68);
        public static readonly Color Border = Color.FromArgb(52, 60, 76);
        public static readonly Color Text = Color.FromArgb(232, 236, 242);
        public static readonly Color TextDim = Color.FromArgb(138, 148, 164);
        public static readonly Color Grid = Color.FromArgb(78, 84, 96);
        public static readonly Color GridFrame = Color.FromArgb(104, 110, 124);
        public static readonly Color Channel1 = Color.FromArgb(250, 204, 21);
        public static readonly Color Channel2 = Color.FromArgb(34, 211, 238);
        public static readonly Color Trigger = Color.FromArgb(251, 146, 60);
        public static readonly Color Live = Color.FromArgb(34, 197, 94);
        public static readonly Color Hold = Color.FromArgb(239, 68, 68);
        public static readonly Color Wait = Color.FromArgb(234, 179, 8);
        public static readonly Color Offline = Color.FromArgb(100, 110, 126);
        public static readonly Color Ink = Color.FromArgb(10, 12, 16); /* text on a filled accent */

        // trace.Channel is the index from the waveform reply: 0 is CH1, 1 is CH2.
        public static Color ChannelColor(int channelIndex)
        {
            return channelIndex == 1 ? Channel2 : Channel1;
        }

        public static string ChannelName(int channelIndex)
        {
            return channelIndex == 1 ? "CH2" : "CH1";
        }

        // Pixel sizes are written for 100 % (96 DPI). Fonts grow with Windows scaling, so pixels must too.
        public static int Scale(Control control, int pixels)
        {
            int dpi = control == null ? 96 : control.DeviceDpi;
            return (int)Math.Round(pixels * dpi / 96.0);
        }

        public static Color Blend(Color front, Color back, float amount)
        {
            int red = (int)(back.R + (front.R - back.R) * amount);
            int green = (int)(back.G + (front.G - back.G) * amount);
            int blue = (int)(back.B + (front.B - back.B) * amount);
            return Color.FromArgb(red, green, blue);
        }

        public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = radius * 2;
            if (diameter <= 0 || bounds.Width < diameter || bounds.Height < diameter)
            {
                path.AddRectangle(bounds);
                return path;
            }
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
