using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ZoyiScope
{
    internal static class ScreenImage
    {
        public const int Width = 320;
        public const int Height = 240;
        public const int HeaderBytes = 66;
        public const int FileBytes = HeaderBytes + Width * Height * 2;

        public static Bitmap ToBitmap(byte[] file)
        {
            if (file == null || file.Length < FileBytes) throw new InvalidOperationException("The screen reply was short.");
            if (file[0] != (byte)'B' || file[1] != (byte)'M') throw new InvalidOperationException("The screen reply was not a bitmap.");

            Bitmap bitmap = new Bitmap(Width, Height, PixelFormat.Format24bppRgb);
            BitmapData bits = bitmap.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                byte[] pixels = new byte[bits.Stride * Height];
                int source = HeaderBytes;
                for (int row = 0; row < Height; row++)
                {
                    int destination = row * bits.Stride;
                    for (int column = 0; column < Width; column++)
                    {
                        int pixel = file[source] | (file[source + 1] << 8);
                        source += 2;
                        pixels[destination] = (byte)((pixel & 0x1F) << 3);
                        pixels[destination + 1] = (byte)(((pixel >> 5) & 0x3F) << 2);
                        pixels[destination + 2] = (byte)(((pixel >> 11) & 0x1F) << 3);
                        destination += 3;
                    }
                }
                Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length);
            }
            finally
            {
                bitmap.UnlockBits(bits);
            }
            return bitmap;
        }
    }
}
