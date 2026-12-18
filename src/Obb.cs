using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AssetEditor
{
    internal sealed class Obb
    {
        private const int Block = 4096;
        private static readonly byte[] Empty = new byte[0];
        private byte[] header;
        private readonly Group[] groups;
        private readonly int textureTable, textureCount;
        private readonly byte[] buffer = new byte[128 * 1024];
        private readonly byte[] zeros = new byte[Block];

        private sealed class Group
        {
            internal int Index, Record, Pool, HeaderSize, Mode, TextureCount, FirstTexture;
            internal long Offset, Length;
            internal string Name;
            internal byte[] Packet;
            internal bool Changed, PathsChanged;
            internal readonly Section[] Sections = { new Section(0x18, 2), new Section(0x28, 1) };
        }

        private sealed class Section
        {
            internal readonly int Field, Flag;
            internal long Offset, Stored, Raw;
            internal readonly List<Entry> Entries = new List<Entry>();

            internal Section(int field, int flag) { Field = field; Flag = flag; }
        }

        private sealed class Entry
        {
            internal string Path;
            internal int Field;
            internal long Offset, Size;
            internal Ptx Texture;
            internal byte[] TextureInfo;
            internal bool Changed;
            internal byte[] Replacement;
        }

        private Obb(Stream source)
        {
            byte[] start = Read(source, 0x70);
            if (U32(start, 0) != 0x72736231 || U32(start, 4) != 4 || U32(start, 0x5c) != 0x10)
                throw new InvalidDataException("请选择国际版原始 RSB v4 OBB/RSB（16 字节 PTX 目录）。");
            int size = IntAt(start, 0x0c);
            if (size < start.Length || size > source.Length || size > 128 * 1024 * 1024)
                throw new InvalidDataException("OBB 主目录大小无效。");
            source.Position = 0;
            header = Read(source, size);
            int count = IntAt(header, 0x28), table = IntAt(header, 0x2c);
            int pools = IntAt(header, 0x48), poolTable = IntAt(header, 0x4c);
            textureCount = IntAt(header, 0x54);
            textureTable = IntAt(header, 0x58);
            if (U32(header, 0x30) != 0xcc || U32(header, 0x50) != 0x98 || count == 0)
                throw new InvalidDataException("OBB 子组或内存池目录布局无效。");
            Bounds(table, 0xccL * count, size);
            Bounds(poolTable, 0x98L * pools, size);
            Bounds(textureTable, 0x10L * textureCount, size);
            groups = new Group[count];
            var usedPools = new HashSet<int>();
            for (int index = 0; index < count; index++)
            {
                int at = table + index * 0xcc;
                int end = Array.IndexOf(header, (byte)0, at, 128);
                if (end < at) throw new InvalidDataException("OBB 子组名称无终止字节。");
                string name = Ascii(header, at, end - at);
                int pool = IntAt(header, at + 0x88);
                if (pool >= pools || !usedPools.Add(pool))
                    throw new InvalidDataException("OBB 包含共享或无效子组内存池。");
                var group = new Group { Index = index, Record = at, Pool = poolTable + pool * 0x98,
                    Offset = U32(header, at + 0x80), Length = U32(header, at + 0x84),
                    Name = SafeName(name), TextureCount = IntAt(header, at + 0xc4), FirstTexture = IntAt(header, at + 0xc8) };
                Bounds(group.Offset, group.Length, source.Length);
                Bounds(group.FirstTexture, group.TextureCount, textureCount);
                groups[index] = group;
            }
            Array.Sort(groups, (a, b) => a.Offset.CompareTo(b.Offset));
            long position = size;
            foreach (Group group in groups)
            {
                if (group.Offset != position || group.Length < 0x5c)
                    throw new InvalidDataException("OBB 的子组范围不连续或发生重叠。");
                position += group.Length;
            }
            if (position != source.Length) throw new InvalidDataException("OBB 子组末尾与文件长度不符。");
        }

        internal static string Unpack(string input, string destination, IProgress<string> progress)
        {
            string parent = Path.GetDirectoryName(Path.GetFullPath(destination));
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("解包目标已存在，请选择新的文件夹名称。");
            string staging = Path.Combine(parent, ".pvz-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var source = File.OpenRead(input))
                {
                    var archive = new Obb(source);
                    string index = Path.Combine(staging, ".rsb-index");
                    Directory.CreateDirectory(index);
                    Report(progress, "正在保存封包模板…");
                    source.Position = 0;
                    using (var template = File.Create(Path.Combine(index, "template.obb")))
                        archive.Copy(source, template, source.Length);
                    using (var hashes = File.Create(Path.Combine(index, "sha256.bin")))
                    using (var hash = SHA256.Create())
                    {
                        foreach (Group group in archive.groups)
                        {
                            archive.ReportGroup(progress, "解包", group);
                            archive.LoadPacket(source, group);
                            string folder = GroupFolder(staging, group);
                            Directory.CreateDirectory(folder);
                            foreach (Section section in group.Sections)
                                archive.ExtractSection(source, group, section, folder, hash, hashes);
                        }
                    }
                }
                Directory.Move(staging, destination);
                return destination;
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
        }

        internal static string Pack(string root, string output, IProgress<string> progress)
        {
            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (File.Exists(output) || Directory.Exists(output)) throw new IOException("输出已存在，请另选文件名。");
            string staged = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output)), ".pvz-" + Guid.NewGuid().ToString("N"));
            FileStream target = null;
            try
            {
                string index = Path.Combine(root, ".rsb-index");
                using (var source = File.OpenRead(Path.Combine(index, "template.obb")))
                using (var hashes = File.OpenRead(Path.Combine(index, "sha256.bin")))
                using (var hash = SHA256.Create())
                {
                    var archive = new Obb(source);
                    archive.PreparePack(source, hashes, hash, root, progress);
                    using (target = new FileStream(staged, FileMode.CreateNew, FileAccess.Write))
                    {
                        target.Position = archive.header.Length;
                        foreach (Group group in archive.groups)
                        {
                            archive.ReportGroup(progress, "封包", group);
                            string folder = GroupFolder(root, group);
                            long offset = target.Position;
                            if (group.Changed) archive.BuildPacket(group, group.Packet, folder, target);
                            else
                            {
                                source.Position = group.Offset;
                                archive.Copy(source, target, group.Length);
                            }
                            Put(archive.header, group.Record + 0x80, offset);
                            Put(archive.header, group.Record + 0x84, target.Position - offset);
                        }
                        target.Position = 0;
                        target.Write(archive.header, 0, archive.header.Length);
                    }
                }
                File.Move(staged, output);
                return output;
            }
            finally
            {
                if (target != null) File.Delete(staged);
            }
        }

        private void PreparePack(Stream source, Stream hashes, HashAlgorithm hash, string root, IProgress<string> progress)
        {
            var sizes = new Dictionary<uint, KeyValuePair<int, int>>();
            bool textureTableChanged = false;
            foreach (Group group in groups)
            {
                ReportGroup(progress, "检查", group);
                group.Packet = LoadPacket(source, group);
                string folder = GroupFolder(root, group);
                if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("工程缺少子组目录。" + folder);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Section section in group.Sections)
                {
                    foreach (Entry entry in section.Entries.ToArray())
                    {
                        string path = Path.Combine(folder, entry.Path);
                        byte[] expected = Read(hashes, 32);
                        if (!File.Exists(path))
                        {
                            if (IsManifest(entry.Path)) throw new FileNotFoundException("工程缺少资源清单。", path);
                            section.Entries.Remove(entry);
                            group.PathsChanged = group.Changed = true;
                            textureTableChanged |= entry.Texture != null;
                            continue;
                        }
                        seen.Add(entry.Path);
                        if (entry.Texture != null && UpdateTexture(entry, path))
                        {
                            textureTableChanged = group.Changed = true;
                            Buffer.BlockCopy(entry.TextureInfo, 0, group.Packet, entry.Field + 8, 20);
                        }
                        entry.Changed = EntryChanged(root, path, entry, expected, hash);
                        group.Changed |= entry.Changed;
                        if (entry.Changed && IsBank(path)) CollectMediaLengths(source, group, section, entry, path, sizes);
                    }
                }
                foreach (string path in PackableFiles(folder))
                {
                    string relative = path.Substring(folder.Length + 1);
                    if (!seen.Add(relative)) continue;
                    relative = String.Join("\\", relative.Split('\\').Select(SafeName)).ToUpperInvariant();
                    var entry = new Entry { Path = relative };
                    bool texture = relative.EndsWith(".PTX", StringComparison.Ordinal);
                    if (texture)
                    {
                        entry.TextureInfo = new byte[20];
                        UpdateTexture(entry, path);
                        textureTableChanged = true;
                    }
                    group.Sections[texture ? 1 : 0].Entries.Add(entry);
                    group.PathsChanged = group.Changed = true;
                }
            }
            if (hashes.ReadByte() != -1) throw new InvalidDataException("工程的 SHA-256 清单与封包模板不匹配。");
            SyncManifest(root, progress);
            if (textureTableChanged || groups.Any(group => group.PathsChanged)) RefreshTables(textureTableChanged);
            if (sizes.Count == 0) return;

            Report(progress, "正在同步 Wwise v140 关联事件…");
            foreach (Group group in groups)
            {
                string folder = GroupFolder(root, group);
                foreach (Entry entry in group.Sections[0].Entries.Where(item => IsBank(item.Path)))
                {
                    string path = Path.Combine(folder, entry.Path);
                    var bank = new Bnk(File.ReadAllBytes(path));
                    if (bank.Version != 140) continue;
                    foreach (Bnk.Media media in bank.Entries)
                    {
                        KeyValuePair<int, int> size;
                        if (sizes.TryGetValue(media.Id, out size) && media.Length != size.Value)
                            throw new InvalidDataException("同一媒体 ID 存在不同大小的副本。请同步修改该副本。" +
                                media.Id + "  " + path);
                    }
                    entry.Replacement = bank.Synchronize140(sizes);
                    group.Changed |= entry.Replacement != null;
                }
            }
        }

        private static bool IsManifest(string path)
        {
            return String.Equals(path, ResourceManifest.RtonPath, StringComparison.OrdinalIgnoreCase) ||
                String.Equals(path, ResourceManifest.NewtonPath, StringComparison.OrdinalIgnoreCase);
        }

        private void SyncManifest(string root, IProgress<string> progress)
        {
            Group group = groups.SingleOrDefault(item => item.Name.Equals("__MANIFESTGROUP__", StringComparison.OrdinalIgnoreCase));
            if (group == null) return;
            var entries = group.Sections[0].Entries;
            Entry rton = entries.SingleOrDefault(item => item.Path.Equals(ResourceManifest.RtonPath, StringComparison.OrdinalIgnoreCase));
            if (rton == null) throw new InvalidDataException("__MANIFESTGROUP__ 中缺少 RESOURCES.RTON。");
            Entry newton = entries.SingleOrDefault(item => item.Path.Equals(ResourceManifest.NewtonPath, StringComparison.OrdinalIgnoreCase));
            if (newton != null && newton.Changed && !rton.Changed)
                throw new InvalidDataException("请编辑 RESOURCES.RTON。封包时会从同一清单生成 RESOURCES.NEWTON。");
            Report(progress, "正在根据封包资源同步 RESOURCES.RTON 和 NEWTON…");
            string folder = GroupFolder(root, group);
            var manifest = ResourceManifest.Read(Path.Combine(folder, rton.Path));
            var physical = groups.ToDictionary(item => item.Name, item => item.Sections.SelectMany(section => section.Entries)
                .Select(entry =>
                {
                    string sidecar = entry.Texture == null ? null : Path.Combine(GroupFolder(root, item), entry.Path + ".atlas.json");
                    if (sidecar != null && !File.Exists(sidecar)) sidecar = null;
                    return new ResourceManifest.Asset(entry.Path, entry.Texture, sidecar);
                }).ToArray(), StringComparer.OrdinalIgnoreCase);
            if (manifest.Sync(physical))
            {
                rton.Replacement = manifest.WriteRton();
                group.Changed = true;
            }
            if (newton != null && (rton.Changed || rton.Replacement != null))
            {
                byte[] data = manifest.WriteNewton();
                if (!data.SequenceEqual(File.ReadAllBytes(Path.Combine(folder, newton.Path))))
                {
                    newton.Replacement = data;
                    group.Changed = true;
                }
            }
        }

        private static IEnumerable<string> PackableFiles(string directory)
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("工程目录包含链接或重解析点。" + directory);
            foreach (string path in Directory.EnumerateFileSystemEntries(directory).OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("工程目录包含链接或重解析点。" + path);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    foreach (string item in PackableFiles(path)) yield return item;
                }
                else if (IsPackableNewPath(path)) yield return path;
            }
        }

        private static bool IsPackableNewPath(string path)
        {
            if (Path.GetFileNameWithoutExtension(path).EndsWith(".edited", StringComparison.OrdinalIgnoreCase)) return false;
            switch (Path.GetExtension(path).ToUpperInvariant())
            {
                case ".RTON": case ".PTX": case ".PAM": case ".BNK": case ".WEM":
                case ".TXT": case ".TTF": case ".XML": case ".POPFX": return true;
                default: return false;
            }
        }

        private static bool UpdateTexture(Entry entry, string path)
        {
            string sidecar = path + ".json";
            if (entry.Texture != null && !File.Exists(sidecar)) return false;
            Ptx next = Ptx.ReadMetadata(sidecar);
            if (next.Format != 0 && next.Format != 147 || next.Format == 147 && next.AlphaLayout == "palette")
                throw new InvalidDataException("国际版封包的纹理须使用 RGBA8888 或 ETC1 + A8。" + path);
            long expected = next.Format == 147 ? Etc1.Size(next.Width, next.Height) + (long)next.Width * next.Height : (long)next.Pitch * next.Height;
            if (new FileInfo(path).Length != expected) throw new InvalidDataException("PTX 大小与元数据不符。" + path);
            Ptx old = entry.Texture;
            if (old != null && old.Width == next.Width && old.Height == next.Height && old.Pitch == next.Pitch && old.Format == next.Format) return false;
            entry.Texture = next;
            entry.Size = expected;
            Put(entry.TextureInfo, 12, next.Width);
            Put(entry.TextureInfo, 16, next.Height);
            return true;
        }

        private void RefreshTables(bool texturesChanged)
        {
            if (U32(header, 0x18) != 0 || U32(header, 0x1c) != 0 ||
                U32(header, 0x60) != 0 || U32(header, 0x64) != 0 || U32(header, 0x68) != 0)
                throw new InvalidDataException("该 RSB 带有额外资源目录，当前无法增删路径或重排纹理目录。");
            if (texturesChanged)
            {
                int first = 0;
                using (var data = new MemoryStream())
                using (var output = new BinaryWriter(data))
                {
                    foreach (Group group in groups.OrderBy(item => item.FirstTexture).ThenBy(item => item.Index))
                    {
                        List<Entry> entries = group.Sections[1].Entries;
                        Put(header, group.Record + 0xc4, entries.Count);
                        Put(header, group.Record + 0xc8, first);
                        first += entries.Count;
                        for (int index = 0; index < entries.Count; index++)
                        {
                            Entry entry = entries[index];
                            if (U32(entry.TextureInfo, 0) != index) group.PathsChanged = group.Changed = true;
                            Put(entry.TextureInfo, 0, index);
                            output.Write(entry.Texture.Width);
                            output.Write(entry.Texture.Height);
                            output.Write(entry.Texture.Pitch);
                            output.Write(entry.Texture.Format);
                        }
                    }
                    ReplaceHeaderTable(0x58, 0x10 * textureCount, data.ToArray());
                }
                Put(header, 0x54, first);
            }
            if (groups.Any(group => group.PathsChanged))
            {
                var paths = groups.SelectMany(group => group.Sections.SelectMany(section => section.Entries)
                    .Select(entry => new RsbPathTable.Item(entry.Path, BitConverter.GetBytes(group.Index))));
                byte[] table = RsbPathTable.Write(paths);
                ReplaceHeaderTable(0x14, IntAt(header, 0x10), table);
                Put(header, 0x10, table.Length);
                foreach (Group group in groups.Where(item => item.PathsChanged)) RebuildPacketPaths(group);
            }
            Put(header, 0x0c, header.Length);
            Put(header, 0x6c, header.Length);
        }

        private void ReplaceHeaderTable(int field, int oldLength, byte[] table)
        {
            int start = IntAt(header, field), oldEnd = checked(start + oldLength), delta = table.Length - oldLength;
            Bounds(start, oldLength, header.Length);
            var next = new byte[checked((int)Align(header.Length + delta))];
            Buffer.BlockCopy(header, 0, next, 0, start);
            Buffer.BlockCopy(table, 0, next, start, table.Length);
            Buffer.BlockCopy(header, oldEnd, next, oldEnd + delta, header.Length - oldEnd);
            foreach (int offset in new[] { 0x14, 0x24, 0x2c, 0x38, 0x44, 0x4c, 0x58 })
            {
                if (offset != field && U32(header, offset) >= oldEnd)
                    Put(next, offset, (long)U32(header, offset) + delta);
            }
            foreach (Group group in groups)
            {
                if (group.Record >= oldEnd) group.Record += delta;
                if (group.Pool >= oldEnd) group.Pool += delta;
            }
            header = next;
        }

        private static void RebuildPacketPaths(Group group)
        {
            var entries = new List<KeyValuePair<Entry, RsbPathTable.Item>>();
            for (int part = 0; part < group.Sections.Length; part++)
            foreach (Entry entry in group.Sections[part].Entries)
            {
                var payload = new byte[part == 0 ? 12 : 32];
                Put(payload, 0, part);
                if (part == 1) Buffer.BlockCopy(entry.TextureInfo, 0, payload, 12, 20);
                entries.Add(new KeyValuePair<Entry, RsbPathTable.Item>(entry, new RsbPathTable.Item(entry.Path, payload)));
            }
            int start = IntAt(group.Packet, 0x4c);
            byte[] table = RsbPathTable.Write(entries.Select(pair => pair.Value));
            var header = new byte[checked((int)Align(start + table.Length))];
            Buffer.BlockCopy(group.Packet, 0, header, 0, start);
            Buffer.BlockCopy(table, 0, header, start, table.Length);
            group.Packet = header;
            Put(header, 0x14, header.Length);
            Put(header, 0x48, table.Length);
            foreach (var pair in entries) pair.Key.Field = start + pair.Value.ValueOffset + 4;
        }

        private void CollectMediaLengths(Stream source, Group group, Section section, Entry entry, string path,
            Dictionary<uint, KeyValuePair<int, int>> sizes)
        {
            var current = new Bnk(File.ReadAllBytes(path));
            if (current.Version != 140) throw new InvalidDataException("国际版 OBB 的替换 BNK 需要使用 Wwise v140。" + path);
            var originalBytes = new byte[checked((int)entry.Size)];
            using (Stream data = OpenSection(source, group, section))
            using (var result = new MemoryStream(originalBytes, true))
            {
                Copy(data, Stream.Null, entry.Offset);
                Copy(data, result, entry.Size);
            }
            var original = new Bnk(originalBytes);
            var mediaLengths = current.Entries.ToDictionary(media => media.Id, media => media.Length);
            if (original.Version != current.Version || original.Id != current.Id || mediaLengths.Count != original.Entries.Count)
                throw new InvalidDataException("替换 BNK 需要保留原声音库的版本、ID 和媒体目录。" + path);
            foreach (Bnk.Media media in original.Entries)
            {
                int length;
                if (!mediaLengths.TryGetValue(media.Id, out length))
                    throw new InvalidDataException("替换 BNK 缺少原声音库中的媒体 ID。" + media.Id + "  " + path);
                if (length == media.Length) continue;
                KeyValuePair<int, int> other;
                if (sizes.TryGetValue(media.Id, out other) && (other.Key != media.Length || other.Value != length))
                    throw new InvalidDataException("同一媒体 ID 的大小修改不一致。" + media.Id + "  " + path);
                sizes[media.Id] = new KeyValuePair<int, int>(media.Length, length);
            }
        }

        private byte[] LoadPacket(Stream source, Group group)
        {
            source.Position = group.Offset;
            byte[] start = Read(source, 0x5c);
            if (U32(start, 0) != 0x72736770 || U32(start, 4) != 4)
                throw new InvalidDataException("无效的 RSG v4 子组。" + group.Name);
            group.Mode = IntAt(start, 0x10);
            group.HeaderSize = IntAt(start, 0x14);
            if (group.Mode > 3 || group.HeaderSize < start.Length || group.HeaderSize > group.Length || group.HeaderSize > 32 * 1024 * 1024)
                throw new InvalidDataException("RSG 头大小或压缩标志无效。" + group.Name);
            source.Position = group.Offset;
            byte[] packet = Read(source, group.HeaderSize);
            long maximum = packet.Length;
            foreach (Section section in group.Sections)
            {
                section.Offset = U32(packet, section.Field);
                section.Stored = U32(packet, section.Field + 4);
                section.Raw = U32(packet, section.Field + 8);
                Bounds(section.Offset, section.Stored, group.Length);
                if (section.Offset != maximum || section.Stored == 0 && section.Raw != 0 ||
                    (group.Mode & section.Flag) == 0 && section.Stored != section.Raw)
                    throw new InvalidDataException("RSG 数据分区布局不受支持。" + group.Name);
                maximum = section.Offset + section.Stored;
            }
            if (maximum != group.Length) throw new InvalidDataException("RSG 数据分区未覆盖子组。" + group.Name);
            ReadPaths(packet, group);
            return packet;
        }

        private void ReadPaths(byte[] packet, Group group)
        {
            int start = IntAt(packet, 0x4c), size = IntAt(packet, 0x48);
            Bounds(start, size, packet.Length);
            if (start < 0x5c || (size & 3) != 0) throw new InvalidDataException("RSG 路径树位置无效。");
            int end = start + size, cursor = start;
            var forks = new Stack<KeyValuePair<int, int>>();
            var name = new StringBuilder();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (cursor < end)
            {
                uint token = U32(packet, cursor);
                cursor += 4;
                int character = (int)(token & 255), jump = (int)(token >> 8);
                if (jump != 0)
                {
                    int location = start + 4 * jump;
                    if (location < cursor || location >= end || forks.Count > 0 && location >= forks.Peek().Key)
                        throw new InvalidDataException("RSG 路径树分支无效。");
                    forks.Push(new KeyValuePair<int, int>(location, name.Length));
                }
                if (character != 0)
                {
                    if (character >= 128 || name.Length >= 230) throw new InvalidDataException("RSG 路径编码或长度无效。");
                    name.Append((char)character);
                    continue;
                }
                Bounds(cursor, 12, end);
                int part = IntAt(packet, cursor);
                if (part > 1 || name.Length == 0) throw new InvalidDataException("RSG 条目的分区或路径无效。");
                string path = String.Join(Path.DirectorySeparatorChar.ToString(), name.ToString().Split('\\', '/').Select(SafeName));
                var entry = new Entry { Path = path, Field = cursor + 4, Offset = U32(packet, cursor + 4), Size = U32(packet, cursor + 8) };
                cursor += 12;
                if (!paths.Add(path)) throw new InvalidDataException("RSG 路径重复。" + path);
                if (part == 1)
                {
                    Bounds(cursor, 20, end);
                    entry.Texture = Texture(group, packet, cursor, entry.Size);
                    entry.TextureInfo = new byte[20];
                    Buffer.BlockCopy(packet, cursor, entry.TextureInfo, 0, 20);
                    cursor += 20;
                }
                group.Sections[part].Entries.Add(entry);
                if (forks.Count == 0)
                {
                    if (cursor != end) throw new InvalidDataException("RSG 路径树未完整读取。");
                    break;
                }
                var fork = forks.Pop();
                if (cursor != fork.Key) throw new InvalidDataException("RSG 路径树分支边界不符。");
                name.Length = fork.Value;
            }
            if (forks.Count != 0) throw new InvalidDataException("RSG 路径树含有未读取分支。");
            foreach (Section section in group.Sections)
            {
                section.Entries.Sort((a, b) => { int order = a.Offset.CompareTo(b.Offset); return order != 0 ? order : a.Size.CompareTo(b.Size); });
                long position = 0;
                foreach (Entry entry in section.Entries)
                {
                    if (entry.Offset != position) throw new InvalidDataException("RSG 资源未按 4096 字节连续排列。" + entry.Path);
                    position += Align(entry.Size);
                }
                if (position != section.Raw) throw new InvalidDataException("RSG 资源与分区大小不符。");
            }
        }

        private Ptx Texture(Group group, byte[] packet, int cursor, long size)
        {
            int local = IntAt(packet, cursor);
            if (local >= group.TextureCount) throw new InvalidDataException("PTX 本地索引超出范围。");
            int at = textureTable + (group.FirstTexture + local) * 0x10;
            int width = IntAt(header, at), height = IntAt(header, at + 4);
            int pitch = IntAt(header, at + 8), format = IntAt(header, at + 12);
            if (width != IntAt(packet, cursor + 12) || height != IntAt(packet, cursor + 16) || format != 0 && format != 147)
                throw new InvalidDataException("国际版 PTX 的尺寸或格式记录不匹配。");
            var texture = new Ptx(width, height, format, pitch, 100, format == 147 ? "a8" : null);
            long expected = format == 147 ? Etc1.Size(width, height) + (long)width * height : (long)texture.Pitch * height;
            if (size != expected) throw new InvalidDataException("国际版 PTX 记录和数据长度不符。");
            return texture;
        }

        private void ExtractSection(Stream source, Group group, Section section, string folder, HashAlgorithm hash, Stream hashes)
        {
            using (Stream data = OpenSection(source, group, section))
            {
                foreach (Entry entry in section.Entries)
                {
                    string path = Path.Combine(folder, entry.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                        Copy(data, file, entry.Size, hash);
                    hash.TransformFinalBlock(Empty, 0, 0);
                    hashes.Write(hash.Hash, 0, 32);
                    hash.Initialize();
                    Copy(data, Stream.Null, Align(entry.Size) - entry.Size);
                    if (entry.Texture != null)
                    {
                        byte[] metadata = entry.Texture.Metadata((int)entry.Size);
                        using (var file = new FileStream(path + ".json", FileMode.CreateNew, FileAccess.Write))
                            file.Write(metadata, 0, metadata.Length);
                    }
                }
                if (data.ReadByte() != -1) throw new InvalidDataException("RSG 分区解压长度超出声明值。" + group.Name);
            }
        }

        private static Stream OpenSection(Stream source, Group group, Section section)
        {
            if (section.Stored == 0) return Stream.Null;
            source.Position = group.Offset + section.Offset;
            var window = new Window(source, section.Stored);
            if ((group.Mode & section.Flag) == 0) return window;
            int cmf = window.ReadByte(), flg = window.ReadByte();
            if (cmf < 0 || flg < 0 || (cmf & 15) != 8 || (cmf >> 4) > 7 || (flg & 32) != 0 || (cmf * 256 + flg) % 31 != 0)
                throw new InvalidDataException("RSG zlib 头无效。" + group.Name);
            return new DeflateStream(window, CompressionMode.Decompress);
        }

        private static bool EntryChanged(string root, string path, Entry entry, byte[] expected, HashAlgorithm hash)
        {
            for (string at = path; !String.Equals(at, root, StringComparison.OrdinalIgnoreCase); at = Path.GetDirectoryName(at))
                if ((File.GetAttributes(at) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("工程资源包含链接或重解析点。" + at);
            using (var file = File.OpenRead(path))
            {
                if (entry.Texture != null && file.Length != entry.Size)
                    throw new InvalidDataException("替换 PTX 的尺寸、格式和字节数必须保持一致。" + path);
                if (file.Length > UInt32.MaxValue) throw new InvalidDataException("单个资源超过 4 GiB。" + path);
                return !hash.ComputeHash(file).SequenceEqual(expected);
            }
        }

        private void BuildPacket(Group group, byte[] packet, string folder, Stream target)
        {
            long start = target.Position;
            target.Position += packet.Length;
            foreach (Section section in group.Sections)
            {
                long offset = target.Position - start;
                long raw = 0;
                bool deflate = (group.Mode & section.Flag) != 0 && (section.Stored != 0 || section.Entries.Count > 0);
                var checksum = deflate ? new Adler32() : null;
                if (deflate)
                {
                    target.WriteByte(0x78);
                    target.WriteByte(0x9c);
                }
                Stream output = deflate ? new DeflateStream(target, CompressionLevel.Optimal, true) : target;
                try
                {
                    foreach (Entry entry in section.Entries)
                    {
                        using (Stream file = entry.Replacement == null ? (Stream)File.OpenRead(Path.Combine(folder, entry.Path))
                            : new MemoryStream(entry.Replacement, false))
                        {
                            long length = file.Length;
                            if (entry.Texture != null && length != entry.Size)
                                throw new IOException("封包期间 PTX 大小发生变化。" + entry.Path);
                            Put(packet, entry.Field, raw);
                            Put(packet, entry.Field + 4, length);
                            Copy(file, output, length, null, checksum);
                            int padding = (int)(Align(length) - length);
                            output.Write(zeros, 0, padding);
                            if (checksum != null) checksum.Add(zeros, padding);
                            raw = checked(raw + length + padding);
                        }
                    }
                }
                finally { if (deflate) output.Dispose(); }
                if (deflate)
                {
                    // DeflateStream on .NET Framework emits no bytes for an empty input.
                    if (raw == 0 && target.Position - start == offset + 2)
                    {
                        target.WriteByte(3);
                        target.WriteByte(0);
                    }
                    checksum.Write(target);
                    int padding = (int)(Align(target.Position - start) - (target.Position - start));
                    target.Write(zeros, 0, padding);
                }
                Put(packet, section.Field, offset);
                Put(packet, section.Field + 4, target.Position - start - offset);
                Put(packet, section.Field + 8, raw);
            }
            int record = group.Record;
            Buffer.BlockCopy(packet, 0x10, header, record + 0x8c, 20);
            Put(header, record + 0xa0, U32(packet, 0x20));
            Buffer.BlockCopy(packet, 0x28, header, record + 0xa4, 12);
            Put(header, group.Pool + 0x80, packet.Length + (long)U32(packet, 0x20));
            Put(header, group.Pool + 0x84, U32(packet, 0x30));
            long end = target.Position;
            target.Position = start;
            target.Write(packet, 0, packet.Length);
            target.Position = end;
        }

        private void Copy(Stream source, Stream target, long size, HashAlgorithm hash = null, Adler32 checksum = null)
        {
            while (size > 0)
            {
                int count = source.Read(buffer, 0, (int)Math.Min(buffer.Length, size));
                if (count == 0) throw new EndOfStreamException("OBB 数据提前结束。");
                if (hash != null) hash.TransformBlock(buffer, 0, count, buffer, 0);
                if (checksum != null) checksum.Add(buffer, count);
                target.Write(buffer, 0, count);
                size -= count;
            }
        }

        private static string GroupFolder(string root, Group group)
        {
            return Path.Combine(root, "groups", String.Format("{0:D4}_{1}", group.Index, group.Name));
        }

        private static bool IsBank(string path) { return path.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase); }

        private void ReportGroup(IProgress<string> progress, string operation, Group group)
        {
            if (group.Index % 16 == 0 || group.Index == groups.Length - 1)
                Report(progress, String.Format("{0}子组 {1}/{2}  {3}", operation, group.Index + 1, groups.Length, group.Name));
        }

        private static void Report(IProgress<string> progress, string text) { if (progress != null) progress.Report(text); }

        private static string SafeName(string name)
        {
            if (name.Length == 0 || name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException("封包路径包含 Windows 不支持的文件名。" + name);
            string stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" ||
                (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] >= '1' && stem[3] <= '9'))
                throw new InvalidDataException("封包路径包含 Windows 保留的设备名。" + name);
            return name;
        }

        private static string Ascii(byte[] data, int start, int size)
        {
            for (int i = start; i < start + size; i++)
                if (data[i] >= 128) throw new InvalidDataException("封包名称不是 ASCII。");
            return Encoding.ASCII.GetString(data, start, size);
        }

        private static long Align(long size) { return (size + Block - 1) & ~(long)(Block - 1); }

        private static void Bounds(long at, long size, long end)
        {
            if (at < 0 || size < 0 || at > end || size > end - at) throw new InvalidDataException("OBB 目录或资源范围越界。");
        }

        private static byte[] Read(Stream stream, int size)
        {
            var result = new byte[size];
            for (int at = 0; at < size;)
            {
                int count = stream.Read(result, at, size - at);
                if (count == 0) throw new EndOfStreamException("OBB 目录或工程清单不完整。");
                at += count;
            }
            return result;
        }

        private static uint U32(byte[] data, int at) { return BitConverter.ToUInt32(data, at); }
        private static int IntAt(byte[] data, int at) { return checked((int)U32(data, at)); }

        private static void Put(byte[] data, int at, long number)
        {
            if (number < 0 || number > UInt32.MaxValue) throw new InvalidDataException("封包位置或大小超出 32 位 RSB 字段范围。");
            uint value = (uint)number;
            for (int i = 0; i < 4; i++) data[at + i] = (byte)(value >> (8 * i));
        }

        private sealed class Window : Stream
        {
            private readonly Stream source;
            private long remaining;
            internal Window(Stream source, long length) { this.source = source; remaining = length; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                int read = source.Read(buffer, offset, (int)Math.Min(count, remaining));
                remaining -= read;
                return read;
            }
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Flush() { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }
    }
}
