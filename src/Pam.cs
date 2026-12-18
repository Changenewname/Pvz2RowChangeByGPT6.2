using System;
using System.Collections.Generic;
using System.IO;
using RtonTool;

namespace AssetEditor
{
    internal static class Pam
    {
        private const uint Magic = 0xbaf01954;

        internal static byte[] Export(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes, false))
            using (var reader = new BinaryReader(stream))
            {
                if (reader.ReadUInt32() != Magic || reader.ReadUInt32() != 6)
                    throw new InvalidDataException("此编辑器支持 PopAnim PAM v6。");
                JsonObject document = new Fields(reader, null).Document(null);
                if (stream.Position != stream.Length)
                    throw new InvalidDataException("PAM 时间轴结束后还有数据。");
                return JsonText.Render(document);
            }
        }

        internal static byte[] Import(byte[] json)
        {
            JsonObject document = JsonText.Parse(json);
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Magic);
                writer.Write(6u);
                new Fields(null, writer).Document(document);
                return stream.ToArray();
            }
        }

        private sealed class Fields
        {
            private readonly BinaryReader input;
            private readonly BinaryWriter output;
            private bool Reading { get { return input != null; } }

            internal Fields(BinaryReader input, BinaryWriter output)
            {
                this.input = input;
                this.output = output;
            }

            internal JsonObject Document(JsonObject node)
            {
                node = Object(node);
                long version = Constant(node, "version", 6);
                if (version != 6)
                    throw new InvalidDataException("JSON 的 version 必须是 6。");
                Number(node, "fps", 'b');
                Number(node, "x_twips", 's');
                Number(node, "y_twips", 's');
                Number(node, "width_twips", 'u');
                Number(node, "height_twips", 'u');
                List(node, "images", 'u', Image);
                List(node, "sprites", 'u', Sprite);
                int marker = Number(node, "main_sprite_marker", 'b');
                if (marker != 0)
                    Child(node, "main_sprite", Sprite);
                else
                    CheckAbsent(node, "main_sprite", "main_sprite_marker");
                return node;
            }

            private JsonObject Image(JsonObject node)
            {
                node = Object(node);
                Text(node, "name");
                Number(node, "width", 's');
                Number(node, "height", 's');
                foreach (var field in new[] { "a", "c", "b", "d" })
                    Number(node, field + "_image_fixed", 'i');
                Number(node, "x_twips", 's');
                Number(node, "y_twips", 's');
                return node;
            }

            private JsonObject Sprite(JsonObject node)
            {
                node = Object(node);
                Text(node, "name");
                Text(node, "extra_name");
                Number(node, "fps_fixed_16_16", 'i');
                int count = CollectionSize(node, "frames", 'u');
                Number(node, "work_start", 's');
                Number(node, "work_duration", 's');
                Items(node, "frames", count, Frame);
                return node;
            }

            private JsonObject Frame(JsonObject node)
            {
                node = Object(node);
                int flags = Number(node, "flags", 'b');
                if ((flags & 0xc0) != 0)
                    throw new InvalidDataException("未知的 PAM 帧标志。");
                if ((flags & 1) != 0) List(node, "remove", 'v', Remove);
                else CheckAbsent(node, "remove", "flags");
                if ((flags & 2) != 0) List(node, "add", 'v', AddInstance);
                else CheckAbsent(node, "add", "flags");
                if ((flags & 4) != 0) List(node, "move", 'v', Move);
                else CheckAbsent(node, "move", "flags");
                if ((flags & 8) != 0) Text(node, "label");
                else CheckAbsent(node, "label", "flags");
                if ((flags & 32) != 0) List(node, "commands", 'b', Command);
                else CheckAbsent(node, "commands", "flags");
                return node;
            }

            private JsonObject Remove(JsonObject node)
            {
                node = Object(node);
                if (Number(node, "index_code", 's') >= 0x7ff)
                    Number(node, "extended_index", 'i');
                return node;
            }

            private JsonObject AddInstance(JsonObject node)
            {
                node = Object(node);
                int flags = Number(node, "index_and_flags", 'u');
                if ((flags & 0x7ff) == 0x7ff) Number(node, "extended_index", 'i');
                if (Number(node, "resource_index_code", 'b') == 255)
                    Number(node, "extended_resource_index", 'u');
                if ((flags & 0x2000) != 0) Number(node, "preload_frame", 's');
                if ((flags & 0x1000) != 0) Text(node, "name");
                if ((flags & 0x800) != 0) Number(node, "time_scale_fixed_16_16", 'i');
                return node;
            }

            private JsonObject Move(JsonObject node)
            {
                node = Object(node);
                int flags = Number(node, "index_and_flags", 'u');
                if ((flags & 0x3ff) == 0x3ff) Number(node, "extended_index", 'i');
                if ((flags & 0x1000) != 0)
                {
                    foreach (var field in new[] { "a", "c", "b", "d" })
                        Number(node, field + "_fixed_16_16", 'i');
                }
                else if ((flags & 0x4000) != 0)
                    Number(node, "angle_milli_radians", 's');
                char coordinates = (flags & 0x800) == 0 ? 's' : 'i';
                Number(node, "x_twips", coordinates);
                Number(node, "y_twips", coordinates);
                if ((flags & 0x8000) != 0)
                {
                    foreach (var field in new[] { "source_x", "source_y", "source_width", "source_height" })
                        Number(node, field + "_twips", 's');
                }
                if ((flags & 0x2000) != 0)
                {
                    foreach (var field in new[] { "r", "g", "b", "a" })
                        Number(node, "color_" + field, 'b');
                }
                if ((flags & 0x400) != 0) Number(node, "sprite_frame", 's');
                return node;
            }

            private JsonObject Command(JsonObject node)
            {
                node = Object(node);
                Text(node, "command");
                Text(node, "argument");
                return node;
            }

            private JsonObject Object(JsonObject node)
            {
                return Reading ? new JsonObject() : node;
            }

            private static T Require<T>(object value, string name) where T : class
            {
                var result = value as T;
                if (result == null)
                    throw new InvalidDataException("PAM JSON 字段格式错误：" + name);
                return result;
            }

            private static object Get(JsonObject node, string name)
            {
                object value = null;
                bool found = false;
                foreach (var entry in node)
                {
                    if (entry.Key != name)
                        continue;
                    if (found)
                        throw new InvalidDataException("PAM JSON 有重复字段：" + name);
                    value = entry.Value;
                    found = true;
                }
                if (!found)
                    throw new InvalidDataException("PAM JSON 缺少字段：" + name);
                return value;
            }

            private static void Set(JsonObject node, string name, object value)
            {
                node.Add(new KeyValuePair<string, object>(name, value));
            }

            private void CheckAbsent(JsonObject node, string field, string flag)
            {
                if (Reading)
                    return;
                foreach (var entry in node)
                    if (entry.Key == field)
                        throw new InvalidDataException("PAM JSON 的 " + field + " 字段没有启用对应的 " + flag + "。");
            }

            private static long Integer(object value, string name)
            {
                if (value is long)
                    return (long)value;
                if (value is ulong && (ulong)value <= Int64.MaxValue)
                    return (long)(ulong)value;
                throw new InvalidDataException("PAM JSON 字段需要整数：" + name);
            }

            private long Constant(JsonObject node, string name, int value)
            {
                if (!Reading)
                    return Integer(Get(node, name), name);
                Set(node, name, value);
                return value;
            }

            private int Number(JsonObject node, string name, char type)
            {
                if (Reading)
                {
                    int value = ReadNumber(type);
                    Set(node, name, value);
                    return value;
                }
                long number = Integer(Get(node, name), name);
                if (number < Int32.MinValue || number > Int32.MaxValue)
                    throw new InvalidDataException("PAM JSON 字段超出范围：" + name);
                WriteNumber((int)number, type);
                return (int)number;
            }

            private int ReadNumber(char type)
            {
                switch (type)
                {
                    case 'b': return input.ReadByte();
                    case 's': return input.ReadInt16();
                    case 'u': return input.ReadUInt16();
                    case 'i': return input.ReadInt32();
                    default:
                        int count = input.ReadByte();
                        return count == 255 ? input.ReadUInt16() : count;
                }
            }

            private void WriteNumber(int value, char type)
            {
                checked
                {
                    switch (type)
                    {
                        case 'b': output.Write((byte)value); break;
                        case 's': output.Write((short)value); break;
                        case 'u': output.Write((ushort)value); break;
                        case 'i': output.Write(value); break;
                        default:
                            if (value < 255)
                                output.Write((byte)value);
                            else
                            {
                                output.Write((byte)255);
                                output.Write((ushort)value);
                            }
                            break;
                    }
                }
            }

            private void Text(JsonObject node, string name)
            {
                if (Reading)
                {
                    int length = input.ReadUInt16();
                    byte[] bytes = input.ReadBytes(length);
                    if (bytes.Length != length)
                        throw new EndOfStreamException("PAM 字符串提前结束。");
                    Set(node, name, JsonText.Utf8.GetString(bytes));
                }
                else
                {
                    byte[] bytes = JsonText.Utf8.GetBytes(Require<string>(Get(node, name), name));
                    output.Write(checked((ushort)bytes.Length));
                    output.Write(bytes);
                }
            }

            private int CollectionSize(JsonObject node, string name, char type)
            {
                if (Reading)
                    return ReadNumber(type);
                int count = Require<List<object>>(Get(node, name), name).Count;
                WriteNumber(count, type);
                return count;
            }

            private void Items(JsonObject node, string name, int count, Func<JsonObject, JsonObject> entry)
            {
                var values = Reading ? new List<object>() : Require<List<object>>(Get(node, name), name);
                for (int index = 0; index < count; index++)
                {
                    if (Reading)
                        values.Add(entry(null));
                    else
                        entry(Require<JsonObject>(values[index], name));
                }
                if (Reading)
                    Set(node, name, values);
            }

            private void List(JsonObject node, string name, char type, Func<JsonObject, JsonObject> entry)
            {
                Items(node, name, CollectionSize(node, name, type), entry);
            }

            private void Child(JsonObject node, string name, Func<JsonObject, JsonObject> entry)
            {
                if (Reading)
                    Set(node, name, entry(null));
                else
                    entry(Require<JsonObject>(Get(node, name), name));
            }
        }
    }
}
