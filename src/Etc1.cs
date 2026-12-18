using System;
using System.IO;
using System.Threading.Tasks;

namespace AssetEditor
{
    // ETC1 uses two RGB base colors and modifier tables per 4x4 block.
    internal static class Etc1
    {
        private static readonly int[] Modifiers = {
            2, 8, -2, -8, 5, 17, -5, -17, 9, 29, -9, -29, 13, 42, -13, -42,
            18, 60, -18, -60, 24, 80, -24, -80, 33, 106, -33, -106, 47, 183, -47, -183
        };

        internal static int Size(int width, int height)
        {
            return ((width + 3) / 4) * ((height + 3) / 4) * 8;
        }

        internal static byte[] Decode(byte[] data, int width, int height)
        {
            var pixels = new byte[checked(width * height * 4)];
            int offset = 0;
            var colors = new int[6];
            for (int top = 0; top < height; top += 4)
            for (int left = 0; left < width; left += 4, offset += 8)
            {
                uint indices = 0;
                for (int index = 0; index < 4; index++)
                    indices = indices << 8 | data[offset + 4 + index];
                int control = data[offset + 3];
                for (int channel = 0; channel < 3; channel++)
                {
                    int encoded = data[offset + channel];
                    if ((control & 2) == 0)
                    {
                        colors[channel] = (encoded >> 4) * 17;
                        colors[channel + 3] = (encoded & 15) * 17;
                    }
                    else
                    {
                        int first = encoded >> 3;
                        int second = first + ((encoded & 4) == 0 ? (encoded & 7) : (encoded & 7) - 8);
                        if (second < 0 || second > 31)
                            throw new InvalidDataException("PTX 中存在无效的 ETC1 差分块。");
                        colors[channel] = (first << 3) | (first >> 2);
                        colors[channel + 3] = (second << 3) | (second >> 2);
                    }
                }
                for (int y = 0; y < 4 && top + y < height; y++)
                for (int x = 0; x < 4 && left + x < width; x++)
                {
                    int half = ((control & 1) == 0 ? x : y) >> 1;
                    int table = half == 0 ? control >> 5 : (control >> 2) & 7;
                    int bit = 4 * x + y;
                    int index = (int)((indices >> bit) & 1) | (int)((indices >> (bit + 15)) & 2);
                    int delta = Modifiers[table * 4 + index];
                    int pixel = ((top + y) * width + left + x) * 4;
                    for (int channel = 0; channel < 3; channel++)
                        pixels[pixel + channel] = (byte)Clamp(colors[half * 3 + channel] + delta);
                }
            }
            return pixels;
        }

        internal static byte[] Encode(byte[] pixels, int width, int height)
        {
            int blockColumns = (width + 3) / 4;
            var output = new byte[Size(width, height)];
            Parallel.For(0, (height + 3) / 4, row =>
            {
                var block = new int[16];
                for (int column = 0; column < blockColumns; column++)
                {
                    for (int x = 0; x < 4; x++)
                    for (int y = 0; y < 4; y++)
                    {
                        int position = (Math.Min(row * 4 + y, height - 1) * width +
                            Math.Min(column * 4 + x, width - 1)) * 4;
                        block[x * 4 + y] = pixels[position] | pixels[position + 1] << 8 | pixels[position + 2] << 16;
                    }
                    var a = Fit(block, 0, 0);
                    var b = Fit(block, 0, 1);
                    var c = Fit(block, 1, 0);
                    var d = Fit(block, 1, 1);
                    int flip = 0;
                    if (c.Error + d.Error < a.Error + b.Error)
                    {
                        a = c;
                        b = d;
                        flip = 1;
                    }
                    int offset = (row * blockColumns + column) * 8;
                    output[offset] = (byte)(a.Red << 4 | b.Red);
                    output[offset + 1] = (byte)(a.Green << 4 | b.Green);
                    output[offset + 2] = (byte)(a.Blue << 4 | b.Blue);
                    output[offset + 3] = (byte)(a.Table << 5 | b.Table << 2 | flip);
                    uint indices = a.Indices | b.Indices;
                    for (int index = 0; index < 4; index++)
                        output[offset + 4 + index] = (byte)(indices >> (24 - index * 8));
                }
            });
            return output;
        }

        private struct SubBlock
        {
            internal int Red, Green, Blue, Table, Error;
            internal uint Indices;
        }

        private static SubBlock Fit(int[] pixels, int flip, int half)
        {
            var best = new SubBlock { Error = Int32.MaxValue };
            int red = 0, green = 0, blue = 0;
            for (int i = 0; i < 16; i++)
            {
                if (Half(i, flip) != half)
                    continue;
                red += pixels[i] & 255;
                green += (pixels[i] >> 8) & 255;
                blue += pixels[i] >> 16;
            }
            best.Red = (red + 68) / 136;
            best.Green = (green + 68) / 136;
            best.Blue = (blue + 68) / 136;
            for (int table = 0; table < 8; table++)
            {
                int error = 0;
                uint indices = 0;
                for (int i = 0; i < 16; i++)
                {
                    if (Half(i, flip) != half)
                        continue;
                    int bestIndex = 0, bestError = Int32.MaxValue;
                    for (int index = 0; index < 4; index++)
                    {
                        int delta = Modifiers[table * 4 + index];
                        int r = Clamp(best.Red * 17 + delta) - (pixels[i] & 255);
                        int g = Clamp(best.Green * 17 + delta) - ((pixels[i] >> 8) & 255);
                        int b = Clamp(best.Blue * 17 + delta) - (pixels[i] >> 16);
                        int candidate = r * r + g * g + b * b;
                        if (candidate < bestError)
                        {
                            bestError = candidate;
                            bestIndex = index;
                        }
                    }
                    error += bestError;
                    indices |= (uint)((bestIndex & 1) << i) | ((uint)(bestIndex >> 1) << (16 + i));
                }
                if (error < best.Error)
                {
                    best.Error = error;
                    best.Table = table;
                    best.Indices = indices;
                }
            }
            return best;
        }

        private static int Half(int pixel, int flip)
        {
            return flip == 0 ? pixel >> 3 : (pixel >> 1) & 1;
        }

        private static int Clamp(int value)
        {
            return Math.Max(0, Math.Min(255, value));
        }
    }
}
