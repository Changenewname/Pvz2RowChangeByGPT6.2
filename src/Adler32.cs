using System;
using System.IO;

namespace AssetEditor
{
    internal sealed class Adler32
    {
        private uint a = 1, b;

        internal void Add(byte[] bytes, int length)
        {
            for (int offset = 0; offset < length;)
            {
                int end = Math.Min(offset + 5552, length);
                while (offset < end) { a += bytes[offset++]; b += a; }
                a %= 65521;
                b %= 65521;
            }
        }

        internal void Write(Stream output)
        {
            output.WriteByte((byte)(b >> 8));
            output.WriteByte((byte)b);
            output.WriteByte((byte)(a >> 8));
            output.WriteByte((byte)a);
        }
    }
}
