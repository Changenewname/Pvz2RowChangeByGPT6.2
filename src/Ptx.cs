using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using RtonTool;

namespace AssetEditor
{
    internal sealed class Ptx
    {
        internal readonly int Width, Height, Format, Pitch, Scale;
        internal readonly string AlphaLayout;

        internal static Ptx ReadMetadata(string path)
        {
            JsonObject settings = JsonText.Parse(File.ReadAllBytes(path));
            int format = settings.Int("format", -1);
            string layout = settings.Text("alpha_layout");
            if (layout == null && format == 147 && settings.Int("additional_byte_count") > 0) layout = "palette";
            return new Ptx(settings.Int("width"), settings.Int("height"), format, settings.Int("pitch"), settings.Int("scale", 100), layout);
        }
        private int BlockSize
        {
            get
            {
                if (Format == 160) return 4;
                if (Format == 161) return 5;
                return 6;
            }
        }

        internal Ptx(int width, int height, int format, int pitch, int scale, string alphaLayout = null)
        {
            if (width < 1 || height < 1 || width > 8192 || height > 8192 || (long)width * height > 33554432)
                throw new InvalidDataException("PTX 的宽和高或像素总量超出支持范围。");
            if (format != 0 && format != 147 && format != 160 && format != 161 && format != 162)
                throw new InvalidDataException("支持 PTX 格式 0、147、160、161 和 162。");
            Width = width;
            Height = height;
            Format = format;
            int block = BlockSize;
            Pitch = pitch != 0 ? pitch : (format >= 160 ? width * 16 / (block * block) : width * 4);
            Scale = scale;
            if (alphaLayout != null && alphaLayout != "a8" && alphaLayout != "palette")
                throw new InvalidDataException("PTX 的 alpha_layout 须为 a8 或 palette。");
            AlphaLayout = alphaLayout;
            if (format == 0 && (Pitch < width * 4 || (long)Pitch * height > Int32.MaxValue))
                throw new InvalidDataException("PTX 行距不足或超出范围。");
        }

        internal byte[] Decode(byte[] source)
        {
            if (Format >= 160)
                return ReadPng(ConvertAstc(source, false));
            if (Format == 147)
            {
                int colorSize = Etc1.Size(Width, Height);
                if (source.Length <= colorSize)
                    throw new InvalidDataException("PTX 缺少格式 147 的 alpha 部分。");
                byte[] pixels = Etc1.Decode(source, Width, Height);
                if (UsesA8(source.Length))
                {
                    if (source.Length != colorSize + Width * Height)
                        throw new InvalidDataException("PTX 的 A8 长度与纹理尺寸不符。");
                    for (int index = 0; index < Width * Height; index++)
                        pixels[index * 4 + 3] = source[colorSize + index];
                }
                else ReadAlpha(source, colorSize, pixels);
                return pixels;
            }
            if (source.Length != Pitch * Height)
                throw new InvalidDataException("PTX 大小与输入的宽高或行距不符。");
            var rgba = new byte[Width * Height * 4];
            for (int y = 0; y < Height; y++)
                Buffer.BlockCopy(source, y * Pitch, rgba, y * Width * 4, Width * 4);
            return rgba;
        }

        internal byte[] Replace(byte[] original, byte[] png)
        {
            byte[] pixels = ReadPng(png);
            byte[] previous = Decode(original);
            if (pixels.SequenceEqual(previous))
                return original;
            if (Format >= 160)
                return ConvertAstc(png, true);
            if (Format == 147)
                return ReplaceEtc(original, previous, pixels);
            byte[] result = (byte[])original.Clone();
            for (int y = 0; y < Height; y++)
                Buffer.BlockCopy(pixels, y * Width * 4, result, y * Pitch, Width * 4);
            return result;
        }

        internal byte[] Encode(byte[] png)
        {
            byte[] rgba = ReadPng(png);
            if (Format >= 160) return ConvertAstc(png, true);
            if (Format == 147)
            {
                byte[] color = Etc1.Encode(rgba, Width, Height);
                byte[] alpha = AlphaLayout == "palette" ? WriteAlpha(rgba, HasBinaryAlpha(rgba)) : WriteA8(rgba);
                var texture = new byte[checked(color.Length + alpha.Length)];
                Buffer.BlockCopy(color, 0, texture, 0, color.Length);
                Buffer.BlockCopy(alpha, 0, texture, color.Length, alpha.Length);
                return texture;
            }
            var result = new byte[checked(Pitch * Height)];
            for (int y = 0; y < Height; y++)
                Buffer.BlockCopy(rgba, y * Width * 4, result, y * Pitch, Width * 4);
            return result;
        }

        private static bool HasBinaryAlpha(byte[] rgba)
        {
            for (int index = 3; index < rgba.Length; index += 4)
                if (rgba[index] != 0 && rgba[index] != 255) return false;
            return true;
        }

        internal int AdditionalBytes(byte[] payload)
        {
            return Format == 147 && !UsesA8(payload.Length) ? payload.Length - Etc1.Size(Width, Height) : 0;
        }

        private bool UsesA8(int length)
        {
            return AlphaLayout == "a8" || (AlphaLayout == null && length == Etc1.Size(Width, Height) + Width * Height);
        }

        internal byte[] Metadata(byte[] payload) { return Metadata(payload.Length); }

        internal byte[] Metadata(int length)
        {
            string alpha = Format == 147 ? ",\n  \"alpha_layout\": \"" + (UsesA8(length) ? "a8" : "palette") + "\"" : "";
            int additional = Format == 147 && !UsesA8(length) ? length - Etc1.Size(Width, Height) : 0;
            return Encoding.UTF8.GetBytes(String.Format(CultureInfo.InvariantCulture,
                "{{\n  \"width\": {0},\n  \"height\": {1},\n  \"format\": {2},\n  \"pitch\": {3},\n  \"additional_byte_count\": {4},\n  \"scale\": {5},\n  \"data_length\": {6}{7}\n}}\n",
                Width, Height, Format, Pitch, additional, Scale, length, alpha));
        }

        private byte[] ReplaceEtc(byte[] original, byte[] previous, byte[] pixels)
        {
            bool sameColor = true, sameAlpha = true, binary = true;
            for (int index = 0; index < pixels.Length; index += 4)
            {
                sameColor &= pixels[index] == previous[index] && pixels[index + 1] == previous[index + 1] &&
                    pixels[index + 2] == previous[index + 2];
                int alpha = pixels[index + 3];
                sameAlpha &= alpha == previous[index + 3];
                binary &= alpha == 0 || alpha == 255;
            }
            int colorSize = Etc1.Size(Width, Height);
            byte[] color = sameColor ? original : Etc1.Encode(pixels, Width, Height);
            byte[] alphaBytes = sameAlpha ? original : UsesA8(original.Length) ? WriteA8(pixels) : WriteAlpha(pixels, binary);
            int alphaStart = sameAlpha ? colorSize : 0;
            int alphaSize = alphaBytes.Length - alphaStart;
            var result = new byte[colorSize + alphaSize];
            Buffer.BlockCopy(color, 0, result, 0, colorSize);
            Buffer.BlockCopy(alphaBytes, alphaStart, result, colorSize, alphaSize);
            return result;
        }

        private static byte[] WriteA8(byte[] rgba)
        {
            var alpha = new byte[rgba.Length / 4];
            for (int index = 0; index < alpha.Length; index++)
                alpha[index] = rgba[index * 4 + 3];
            return alpha;
        }

        private static int AlphaValue(int entry)
        {
            return entry == 0 ? 0 : entry * 16 + 1;
        }

        private static void ReadAlpha(byte[] source, int offset, byte[] rgba)
        {
            int count = source[offset];
            if (count > 16 || offset + 1 + count > source.Length)
                throw new InvalidDataException("PTX alpha 调色板无效。");
            int bits = 1;
            while ((1 << bits) < count)
                bits++;
            int dimensions = rgba.Length / 4;
            int data = offset + 1 + count;
            if (source.Length - data != ((long)dimensions * bits + 7) / 8)
                throw new InvalidDataException("PTX alpha 长度与纹理尺寸不符。");
            for (int index = 0; index < dimensions; index++)
            {
                int paletteIndex = 0;
                for (int bit = 0; bit < bits; bit++)
                {
                    int position = index * bits + bit;
                    paletteIndex = (paletteIndex << 1) | ((source[data + position / 8] >> (7 - position % 8)) & 1);
                }
                if (count == 0)
                {
                    rgba[index * 4 + 3] = (byte)(paletteIndex * 255);
                    continue;
                }
                if (paletteIndex >= count || source[offset + 1 + paletteIndex] > 15)
                    throw new InvalidDataException("PTX alpha 索引或调色板值无效。");
                rgba[index * 4 + 3] = (byte)AlphaValue(source[offset + 1 + paletteIndex]);
            }
        }

        private static byte[] WriteAlpha(byte[] rgba, bool binary)
        {
            int count = binary ? 0 : 16;
            int bits = binary ? 1 : 4;
            int dimensions = rgba.Length / 4;
            var alpha = new byte[1 + count + (dimensions * bits + 7) / 8];
            alpha[0] = (byte)count;
            for (int index = 0; index < count; index++)
                alpha[1 + index] = (byte)index;
            for (int index = 0; index < dimensions; index++)
            {
                int value = rgba[index * 4 + 3];
                int code = binary ? value / 255 : Math.Min(15, (value + 7) / 16);
                int position = index * bits;
                alpha[1 + count + position / 8] |= (byte)(code << (8 - bits - position % 8));
            }
            return alpha;
        }

        internal byte[] ReadPng(byte[] bytes)
        {
            if (bytes.Length < 8 || !bytes.Take(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                throw new InvalidDataException("请选择有效的 PNG 文件。");
            using (var stream = new MemoryStream(bytes, false))
            using (var bitmap = new Bitmap(stream))
            {
                if (bitmap.Width != Width || bitmap.Height != Height)
                    throw new InvalidDataException("替换 PNG 必须与原纹理宽高相同。");
                var rgba = new byte[Width * Height * 4];
                CopyPixels(bitmap, rgba, false);
                return rgba;
            }
        }

        internal byte[] WritePng(byte[] rgba)
        {
            using (var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb))
            using (var stream = new MemoryStream())
            {
                CopyPixels(bitmap, rgba, true);
                bitmap.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }
        }

        private void CopyPixels(Bitmap bitmap, byte[] rgba, bool toBitmap)
        {
            var area = new Rectangle(0, 0, Width, Height);
            BitmapData data = bitmap.LockBits(area, toBitmap ? ImageLockMode.WriteOnly : ImageLockMode.ReadOnly,
                PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[Width * 4];
                for (int y = 0; y < Height; y++)
                {
                    IntPtr address = IntPtr.Add(data.Scan0, y * data.Stride);
                    int position = y * row.Length;
                    if (toBitmap)
                    {
                        Buffer.BlockCopy(rgba, position, row, 0, row.Length);
                        SwapColors(row);
                        Marshal.Copy(row, 0, address, row.Length);
                    }
                    else
                    {
                        Marshal.Copy(address, row, 0, row.Length);
                        SwapColors(row);
                        Buffer.BlockCopy(row, 0, rgba, position, row.Length);
                    }
                }
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        private static void SwapColors(byte[] row)
        {
            for (int index = 0; index < row.Length; index += 4)
            {
                byte blue = row[index];
                row[index] = row[index + 2];
                row[index + 2] = blue;
            }
        }

        private int AstcSize()
        {
            int block = BlockSize;
            return ((Width + block - 1) / block) * ((Height + block - 1) / block) * 16;
        }

        private byte[] AstcHeader()
        {
            return new byte[] { 0x13, 0xab, 0xa1, 0x5c, (byte)BlockSize, (byte)BlockSize, 1,
                (byte)Width, (byte)(Width >> 8), 0, (byte)Height, (byte)(Height >> 8), 0, 1, 0, 0 };
        }

        private byte[] ConvertAstc(byte[] source, bool encode)
        {
            string executable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "astcenc-sse2.exe");
            if (!File.Exists(executable))
                throw new FileNotFoundException("请把附带的 astcenc-sse2.exe 放在修改器同一目录。");
            string temporary = Path.Combine(Path.GetTempPath(), "PvzAssetEditor-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporary);
            try
            {
                string png = Path.Combine(temporary, "image.png");
                string astc = Path.Combine(temporary, "image.astc");
                byte[] header = AstcHeader();
                if (encode)
                    File.WriteAllBytes(png, source);
                else
                {
                    if (source.Length != AstcSize())
                        throw new InvalidDataException("PTX 字节数与 ASTC 块尺寸不符。");
                    using (var stream = File.Create(astc))
                    {
                        stream.Write(header, 0, header.Length);
                        stream.Write(source, 0, source.Length);
                    }
                }
                string block = BlockSize.ToString(CultureInfo.InvariantCulture);
                string args = encode
                    ? "-cl \"" + png + "\" \"" + astc + "\" " + block + "x" + block + " -medium -silent"
                    : "-dl \"" + astc + "\" \"" + png + "\" -silent";
                using (var process = Process.Start(new ProcessStartInfo(executable, args) {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
                }))
                {
                    Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                    Task<string> stderr = process.StandardError.ReadToEndAsync();
                    process.WaitForExit();
                    Task.WaitAll(stdout, stderr);
                    if (process.ExitCode != 0)
                        throw new InvalidDataException("ASTC 编解码失败。\n" + stderr.Result + stdout.Result);
                }
                if (!encode)
                    return File.ReadAllBytes(png);
                byte[] file = File.ReadAllBytes(astc);
                if (file.Length != header.Length + AstcSize() || !file.Take(header.Length).SequenceEqual(header))
                    throw new InvalidDataException("ASTC 编码器输出的尺寸或格式不符。");
                byte[] payload = new byte[AstcSize()];
                Buffer.BlockCopy(file, header.Length, payload, 0, payload.Length);
                return payload;
            }
            finally
            {
                File.Delete(Path.Combine(temporary, "image.png"));
                File.Delete(Path.Combine(temporary, "image.astc"));
                Directory.Delete(temporary);
            }
        }
    }
}
