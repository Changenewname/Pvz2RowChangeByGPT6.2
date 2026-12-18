using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace AssetEditor
{
    internal static class XflBitmap
    {
        internal static void Write(Bitmap image, string path)
        {
            using (var compressed = new MemoryStream())
            {
                compressed.WriteByte(0x78);
                compressed.WriteByte(0x9c);
                var adler = new Adler32();
                int stride = checked(image.Width * 4);
                var input = new byte[stride];
                var output = new byte[stride];
                var rectangle = new Rectangle(0, 0, image.Width, image.Height);
                BitmapData locked = image.LockBits(rectangle, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, true))
                    {
                        for (int y = 0; y < image.Height; y++)
                        {
                            Marshal.Copy(IntPtr.Add(locked.Scan0, y * locked.Stride), input, 0, stride);
                            for (int x = 0; x < stride; x += 4)
                            {
                                int alpha = input[x + 3];
                                output[x] = (byte)alpha;
                                output[x + 1] = (byte)((input[x + 2] * alpha + 127) / 255);
                                output[x + 2] = (byte)((input[x + 1] * alpha + 127) / 255);
                                output[x + 3] = (byte)((input[x] * alpha + 127) / 255);
                            }
                            deflate.Write(output, 0, stride);
                            adler.Add(output, stride);
                        }
                    }
                }
                finally { image.UnlockBits(locked); }
                adler.Write(compressed);
                compressed.Position = 0;
                using (var writer = new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write)))
                {
                    writer.Write((ushort)0x0503);
                    writer.Write(checked((ushort)stride));
                    writer.Write(checked((ushort)image.Width));
                    writer.Write(checked((ushort)image.Height));
                    writer.Write(0);
                    writer.Write(image.Width * 20);
                    writer.Write(0);
                    writer.Write(image.Height * 20);
                    writer.Write((byte)1);
                    writer.Write((byte)1);
                    var bytes = new byte[32768];
                    int count;
                    while ((count = compressed.Read(bytes, 0, bytes.Length)) > 0)
                    {
                        writer.Write((ushort)count);
                        writer.Write(bytes, 0, count);
                    }
                    writer.Write((ushort)0);
                }
            }
        }
    }
}
