using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AssetEditor
{
    internal sealed class Bnk
    {
        internal sealed class Media
        {
            internal uint Id;
            internal int Index, Offset, Length;
        }

        private sealed class Chunk
        {
            internal string Tag;
            internal int Offset, Length;
            internal int End { get { return Offset + Length; } }
        }

        private readonly byte[] bytes;
        private readonly Chunk data, hierarchy;
        internal readonly uint Version, Id;
        internal bool CanReplace { get { return Version == 88 || Version == 112 || Version == 140; } }
        internal readonly List<Media> Entries = new List<Media>();
        internal readonly List<string> Sections = new List<string>();

        internal Bnk(byte[] bytes)
        {
            this.bytes = bytes;
            var chunks = new Dictionary<string, Chunk>(StringComparer.Ordinal);
            for (int offset = 0; offset < bytes.Length;)
            {
                Ensure(offset, 8, bytes.Length);
                string tag = Encoding.ASCII.GetString(bytes, offset, 4);
                int length = checked((int)U32(bytes, offset + 4));
                var section = new Chunk { Tag = tag, Length = length, Offset = offset + 8 };
                Ensure(section.Offset, length, bytes.Length);
                if (chunks.ContainsKey(tag))
                    throw new InvalidDataException("BNK 包含重复块：" + tag);
                chunks.Add(tag, section);
                Sections.Add(tag);
                offset = section.End;
            }
            Chunk header, index;
            if (!chunks.TryGetValue("BKHD", out header) || header.Offset != 8 || header.Length < 8)
                throw new InvalidDataException("缺少有效的 Wwise BKHD 头。");
            Version = U32(bytes, header.Offset);
            Id = U32(bytes, header.Offset + 4);
            chunks.TryGetValue("HIRC", out hierarchy);
            chunks.TryGetValue("DATA", out data);
            if (!chunks.TryGetValue("DIDX", out index))
                return;
            if (data == null || index.Length % 12 != 0)
                throw new InvalidDataException("BNK 的 DIDX 或 DATA 块无效。");
            var ids = new HashSet<uint>();
            for (int at = index.Offset; at < index.End; at += 12)
            {
                uint id = U32(bytes, at);
                int offset = checked((int)U32(bytes, at + 4));
                int size = checked((int)U32(bytes, at + 8));
                Ensure(offset, size, data.Length);
                if (!ids.Add(id))
                    throw new InvalidDataException("BNK 包含重复的内嵌媒体 ID。");
                Entries.Add(new Media { Id = id, Offset = offset, Length = size, Index = at });
            }
        }

        internal byte[] Extract(Media entry)
        {
            var result = new byte[entry.Length];
            Buffer.BlockCopy(bytes, data.Offset + entry.Offset, result, 0, entry.Length);
            return result;
        }

        internal byte[] Replace(Media entry, byte[] replacement)
        {
            byte[] original = Extract(entry);
            if (original.SequenceEqual(replacement))
                return bytes;
            if (!CanReplace)
                throw new InvalidDataException("支持替换 Wwise BNK v88、v112、v140 的内嵌媒体。");
            if (!ReadWaveFormat(original).SequenceEqual(ReadWaveFormat(replacement)))
                throw new InvalidDataException("请使用与原 WEM 相同的编码、声道数和采样率。");

            byte[] patched = (byte[])bytes.Clone();
            int offset = entry.Offset;
            bool shared = Entries.Any(other => other != entry && other.Offset < entry.Offset + entry.Length &&
                entry.Offset < other.Offset + other.Length);
            bool append = shared || replacement.Length > entry.Length;
            if (append)
                offset = checked(((data.End + 15) & ~15) - data.Offset);
            int absolute = checked(data.Offset + offset);

            VisitSources((start, limit) => PatchSource(patched, entry, absolute, replacement.Length, start, limit));
            Put(patched, entry.Index + 4, (uint)offset);
            Put(patched, entry.Index + 8, (uint)replacement.Length);
            if (!append)
            {
                Buffer.BlockCopy(replacement, 0, patched, absolute, replacement.Length);
                Array.Clear(patched, absolute + replacement.Length, entry.Length - replacement.Length);
                return patched;
            }
            int end = checked(absolute + replacement.Length);
            Put(patched, data.Offset - 4, (uint)(end - data.Offset));
            var result = new byte[checked(bytes.Length + end - data.End)];
            Buffer.BlockCopy(patched, 0, result, 0, data.End);
            Buffer.BlockCopy(replacement, 0, result, absolute, replacement.Length);
            Buffer.BlockCopy(patched, data.End, result, end, bytes.Length - data.End);
            return result;
        }

        private void VisitSources(Func<int, int, int> visit)
        {
            if (hierarchy == null)
                return;
            Ensure(hierarchy.Offset, 4, hierarchy.End);
            uint count = U32(bytes, hierarchy.Offset);
            int cursor = hierarchy.Offset + 4;
            for (uint index = 0; index < count; index++)
            {
                Ensure(cursor, 9, hierarchy.End);
                int kind = bytes[cursor];
                int length = checked((int)U32(bytes, cursor + 1));
                if (length < 4)
                    throw new InvalidDataException("BNK 的 HIRC 对象长度无效。");
                Ensure(cursor + 5, length, hierarchy.End);
                int end = cursor + 5 + length;
                int source = cursor + 9;
                if (kind == 2)
                    visit(source, end);
                else if (kind == 11)
                {
                    if (Version != 88) source++;
                    Ensure(source, 4, end);
                    uint sources = U32(bytes, source);
                    source += 4;
                    for (uint i = 0; i < sources; i++)
                        source = visit(source, end);
                }
                cursor = end;
            }
            if (cursor != hierarchy.End)
                throw new InvalidDataException("BNK 的 HIRC 对象表长度不符。");
        }

        private int PatchSource(byte[] patched, Media entry, int absolute, int newSize, int start, int end)
        {
            if (Version == 140)
                return PatchSource140(patched, entry, newSize, start, end);
            int streamSize = Version == 88 ? 4 : 1;
            Ensure(start, 12 + streamSize, end);
            uint plugin = U32(bytes, start);
            uint stream = Version == 88 ? U32(bytes, start + 4) : bytes[start + 4];
            int pair = start + 4 + streamSize;
            uint sourceId = U32(bytes, pair);
            uint fileId = U32(bytes, pair + 4);
            int offsetField = pair + 8;
            bool embeddedFields = stream != (Version == 88 ? 1u : 2u);
            int cursor = offsetField + (embeddedFields ? 8 : 0);
            Ensure(cursor, 1, end);
            if (sourceId == entry.Id && stream == 0 && fileId == Id)
            {
                if (U32(bytes, offsetField) != (uint)(data.Offset + entry.Offset) ||
                    U32(bytes, offsetField + 4) != (uint)entry.Length)
                    throw new InvalidDataException("HIRC 和 DIDX 对该媒体的范围不一致。");
                Put(patched, offsetField, (uint)absolute);
                Put(patched, offsetField + 4, (uint)newSize);
            }
            else if (sourceId == entry.Id && embeddedFields && stream != 0)
                throw new InvalidDataException("此条目是流式媒体的预取片段，需要与包外 WEM 一起修改。");
            cursor++;
            if (plugin != UInt32.MaxValue && ((plugin & 15) == 2 || (plugin & 15) == 5))
            {
                Ensure(cursor, 4, end);
                int size = checked((int)U32(bytes, cursor));
                cursor += 4;
                Ensure(cursor, size, end);
                cursor += size;
            }
            return cursor;
        }

        private int PatchSource140(byte[] patched, Media entry, int newSize, int start, int end)
        {
            int cursor = SourceEnd140(start, end);
            int stream = bytes[start + 4];
            int sizeField = start + 9;
            if (U32(bytes, start + 5) == entry.Id)
            {
                if (stream == 0 && newSize != entry.Length)
                {
                    if (U32(bytes, sizeField) != (uint)entry.Length)
                        throw new InvalidDataException("HIRC 和 DIDX 对该媒体的大小不一致。");
                    Put(patched, sizeField, (uint)newSize);
                }
                else if (stream == 1 && newSize != entry.Length)
                    throw new InvalidDataException("此条目是流式预取片段，需与外置 WEM 一起修改。");
            }
            return cursor;
        }

        internal byte[] Synchronize140(Dictionary<uint, KeyValuePair<int, int>> lengths)
        {
            if (Version != 140 || hierarchy == null) return null;
            byte[] patched = null;
            VisitSources((start, end) =>
            {
                int cursor = SourceEnd140(start, end);
                KeyValuePair<int, int> size;
                if (!lengths.TryGetValue(U32(bytes, start + 5), out size) || U32(bytes, start + 9) != (uint)size.Key)
                    return cursor;
                int stream = bytes[start + 4];
                if (stream == 1)
                    throw new InvalidDataException("关联事件使用 WEM 预取片段，无法仅按大小同步。媒体 ID " + U32(bytes, start + 5));
                if (stream == 0)
                {
                    if (patched == null) patched = (byte[])bytes.Clone();
                    Put(patched, start + 9, (uint)size.Value);
                }
                return cursor;
            });
            return patched;
        }

        private int SourceEnd140(int start, int end)
        {
            Ensure(start, 14, end);
            int cursor = start + 14;
            if ((U32(bytes, start) & 15) == 2)
            {
                Ensure(cursor, 4, end);
                int size = checked((int)U32(bytes, cursor));
                cursor += 4;
                Ensure(cursor, size, end);
                cursor += size;
            }
            return cursor;
        }

        private static uint[] ReadWaveFormat(byte[] media)
        {
            if (media.Length < 12 || U32(media, 0) != 0x46464952 || U32(media, 8) != 0x45564157)
                throw new InvalidDataException("请选择有效的 RIFF WEM 文件。");
            long end = 8L + U32(media, 4);
            if (end < 12 || end > media.Length)
                throw new InvalidDataException("WEM 数据不完整，可能是流式预取片段。");
            uint[] format = null;
            bool hasData = false;
            for (int at = 12; at <= end - 8 && at <= media.Length - 8;)
            {
                uint tag = U32(media, at);
                int size = checked((int)U32(media, at + 4));
                int payload = at + 8;
                if (payload + (long)size > end || payload + (long)size > media.Length)
                    throw new InvalidDataException("WEM 块超出 RIFF 边界。");
                if (tag == 0x20746d66 && size >= 16)
                    format = new[] { U32(media, payload), U32(media, payload + 4) };
                if (tag == 0x61746164)
                    hasData = size > 0;
                at = checked(payload + size + (size & 1));
            }
            if (format == null || !hasData)
                throw new InvalidDataException("WEM 缺少 fmt 或 data 块。");
            return format;
        }

        private static void Ensure(int pos, int size, int end)
        {
            if (pos < 0 || size < 0 || pos > end || size > end - pos)
                throw new InvalidDataException("BNK 块或条目超出文件范围。");
        }

        private static uint U32(byte[] data, int offset)
        {
            return (uint)(data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24);
        }

        private static void Put(byte[] target, int offset, uint value)
        {
            for (int count = 0; count < 4; count++)
                target[offset + count] = (byte)(value >> (8 * count));
        }
    }
}
