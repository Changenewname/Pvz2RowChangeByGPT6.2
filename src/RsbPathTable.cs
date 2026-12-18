using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AssetEditor
{
    internal static class RsbPathTable
    {
        internal sealed class Item
        {
            internal readonly string Path;
            internal readonly byte[] Data;
            internal int ValueOffset;

            internal Item(string path, byte[] data) { Path = path; Data = data; }
        }

        private sealed class Node
        {
            internal readonly SortedDictionary<byte, Node> Children = new SortedDictionary<byte, Node>();
            internal Item Value;
        }

        internal static byte[] Write(IEnumerable<Item> items)
        {
            var root = new Node();
            foreach (Item item in items)
            {
                if (item.Path.Length == 0 || item.Path.Length > 230 || item.Data.Length % 4 != 0)
                    throw new InvalidDataException("RSB 路径长度或记录大小无效。" + item.Path);
                Node node = root;
                foreach (char character in item.Path)
                {
                    if (character < 32 || character > 126) throw new InvalidDataException("RSB 路径须使用 ASCII。" + item.Path);
                    node = Child(node, (byte)character);
                }
                node = Child(node, 0);
                if (node.Value != null) throw new InvalidDataException("RSB 路径重复。" + item.Path);
                node.Value = item;
            }
            using (var stream = new MemoryStream())
            using (var output = new BinaryWriter(stream))
            {
                WriteChildren(root, output);
                return stream.ToArray();
            }
        }

        private static Node Child(Node node, byte key)
        {
            Node child;
            if (!node.Children.TryGetValue(key, out child)) node.Children.Add(key, child = new Node());
            return child;
        }

        private static void WriteChildren(Node node, BinaryWriter output)
        {
            var stream = output.BaseStream;
            long previous = -1;
            byte previousKey = 0;
            foreach (var entry in node.Children)
            {
                long current = stream.Position;
                if (previous >= 0)
                {
                    long jump = current / 4;
                    if (jump > 0xffffff) throw new InvalidDataException("RSB 路径表超过可寻址大小。");
                    stream.Position = previous;
                    output.Write((uint)(jump << 8) | previousKey);
                    stream.Position = current;
                }
                output.Write((uint)entry.Key);
                if (entry.Key == 0)
                {
                    Item item = entry.Value.Value;
                    item.ValueOffset = checked((int)stream.Position);
                    output.Write(item.Data);
                }
                else WriteChildren(entry.Value, output);
                previous = current;
                previousKey = entry.Key;
            }
        }
    }
}
