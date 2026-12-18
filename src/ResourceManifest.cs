using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RtonTool;

namespace AssetEditor
{
    internal sealed class ResourceManifest
    {
        internal const string RtonPath = @"PROPERTIES\RESOURCES.RTON";
        internal const string NewtonPath = @"PROPERTIES\RESOURCES.NEWTON";
        private static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
        private static readonly string[] Types = { "Image", "PopAnim", "SoundBank", "File", "PrimeFont", "RenderEffect", "DecodedSoundBank" };
        private readonly JsonObject document;

        internal sealed class Asset
        {
            internal readonly string Path;
            internal readonly Ptx Texture;
            internal readonly string SliceIndex;
            internal Asset(string path, Ptx texture, string sliceIndex) { Path = path; Texture = texture; SliceIndex = sliceIndex; }
        }

        internal IEnumerable<JsonObject> Groups { get { return document.Array("groups").Cast<JsonObject>(); } }

        private ResourceManifest(JsonObject document)
        {
            this.document = document;
            if (document.Int("version") != 1)
                throw new InvalidDataException("资源清单版本须为 1。");
        }

        internal static ResourceManifest Read(string path, bool json = false)
        {
            byte[] input = File.ReadAllBytes(path);
            return new ResourceManifest(JsonText.Parse(json || path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? input : RtonJson.Decode(input)));
        }

        internal byte[] WriteRton() { return RtonJson.Encode(JsonText.Render(document)); }

        internal bool Sync(Dictionary<string, Asset[]> archive)
        {
            bool changed = false;
            int next = document.Int("slot_count");
            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            var slots = new Dictionary<int, string>();
            var names = Groups.ToDictionary(group => group.Text("id"), Comparer);
            foreach (JsonObject group in Groups.Where(IsSimple))
            foreach (JsonObject resource in Resources(group))
            {
                string id = Required(resource, "id");
                int slot = resource.Int("slot", -1), previous;
                string other;
                if (slot < 0 || slot == Int32.MaxValue || ids.TryGetValue(id, out previous) && previous != slot ||
                    slots.TryGetValue(slot, out other) && other != id)
                    throw new InvalidDataException("资源 ID 与 slot 不匹配。" + id);
                ids[id] = slot;
                slots[slot] = id;
                next = Math.Max(next, checked(slot + 1));
            }

            foreach (var groupPair in archive.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (Comparer.Equals(groupPair.Key, "__MANIFESTGROUP__")) continue;
                var files = groupPair.Value.ToDictionary(asset => Normalize(asset.Path), Comparer);
                JsonObject group;
                if (!names.TryGetValue(groupPair.Key, out group))
                {
                    if (files.Count == 0) continue;
                    group = new JsonObject();
                    group.Set("type", "simple");
                    group.Set("id", groupPair.Key);
                    group.Set("resources", new List<object>());
                    document.Array("groups").Add(group);
                    changed = true;
                }
                if (!IsSimple(group)) throw new InvalidDataException("封包子组与清单里的同名复合组冲突。" + groupPair.Key);
                var rows = group.Array("resources");
                var atlas = new Dictionary<string, Ptx>(StringComparer.Ordinal);
                var removedAtlases = new HashSet<string>(StringComparer.Ordinal);
                var used = new HashSet<string>(Comparer);
                foreach (JsonObject resource in Resources(group).Where(row => row.Text("parent") == null).ToArray())
                {
                    string path = PhysicalPath(resource);
                    if (path.StartsWith("!", StringComparison.Ordinal)) continue;
                    Asset match;
                    if (!files.TryGetValue(path, out match))
                    {
                        if (resource.Flag("atlas")) removedAtlases.Add(Required(resource, "id"));
                        rows.Remove(resource);
                        changed = true;
                        continue;
                    }
                    used.Add(path);
                    if (resource.Flag("atlas"))
                    {
                        Ptx texture = match.Texture;
                        if (texture == null) throw new InvalidDataException("图集条目没有 PTX 记录。" + path);
                        atlas.Add(Required(resource, "id"), texture);
                        changed |= UpdateInt(resource, "width", texture.Width);
                        changed |= UpdateInt(resource, "height", texture.Height);
                        changed |= SyncSlices(group, resource, match, ids, ref next);
                    }
                }
                foreach (Asset asset in files.Values.OrderBy(asset => asset.Path, StringComparer.Ordinal))
                {
                    if (!used.Add(Normalize(asset.Path))) continue;
                    JsonObject resource = Describe(asset);
                    string id = resource.Text("id");
                    if (ids.ContainsKey(id))
                    {
                        string alternate = id + "_" + Identifier(groupPair.Key);
                        for (int i = 2; ids.ContainsKey(alternate); i++) alternate = id + "_" + Identifier(groupPair.Key) + "_" + i;
                        id = alternate;
                        resource.Set("id", id);
                    }
                    ids.Add(id, next);
                    resource.Set("slot", next++);
                    rows.Add(resource);
                    if (asset.Texture != null)
                    {
                        atlas.Add(id, asset.Texture);
                        changed |= SyncSlices(group, resource, asset, ids, ref next);
                    }
                    changed = true;
                }
                foreach (JsonObject resource in Resources(group).Where(row => row.Text("parent") != null).ToArray())
                {
                    Ptx parent;
                    if (!atlas.TryGetValue(resource.Text("parent"), out parent))
                    {
                        if (!removedAtlases.Contains(resource.Text("parent")))
                            throw new InvalidDataException("切图引用了子组内不存在的图集。" + Required(resource, "id"));
                        rows.Remove(resource);
                        changed = true;
                    }
                    else ValidateCrop(resource, parent.Width, parent.Height);
                }
            }
            if (next != document.Int("slot_count"))
            {
                document.Set("slot_count", next);
                changed = true;
            }
            EnforceSlotVariants();
            return changed;
        }

        private void EnforceSlotVariants()
        {
            var slots = new Dictionary<int, KeyValuePair<string, HashSet<int>>>();
            foreach (JsonObject group in Groups.Where(IsSimple))
            {
                int resolution = GroupResolution(group);
                string parent = group.Text("parent");
                foreach (JsonObject resource in Resources(group))
                {
                    int slot = resource.Int("slot");
                    KeyValuePair<string, HashSet<int>> first;
                    if (!slots.TryGetValue(slot, out first)) slots.Add(slot, new KeyValuePair<string, HashSet<int>>(parent, new HashSet<int> { resolution }));
                    else if (parent == null || parent != first.Key || first.Value.Contains(0) || resolution == 0 || !first.Value.Add(resolution))
                        throw new InvalidDataException("共用 slot 的资源须位于不同分辨率的同组子组。" + Required(resource, "id"));
                }
            }
        }

        private static bool SyncSlices(JsonObject group, JsonObject parent, Asset asset, Dictionary<string, int> slots, ref int next)
        {
            if (asset.SliceIndex == null) return false;
            var sheet = JsonText.Parse(File.ReadAllBytes(asset.SliceIndex));
            string atlas = Required(parent, "id");
            if (sheet.Text("atlas", atlas) != atlas || sheet.Int("width") != asset.Texture.Width || sheet.Int("height") != asset.Texture.Height)
                throw new InvalidDataException("切图清单的图集 ID 或尺寸与 PTX 不符。" + asset.SliceIndex);
            var all = Resources(group).ToDictionary(row => Required(row, "id"), StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            bool changed = false;
            foreach (JsonObject slice in sheet.Array("sprites"))
            {
                string id = Required(slice, "id");
                if (!seen.Add(id)) throw new InvalidDataException("切图清单中有重复 ID。" + id);
                ValidateCrop(slice, asset.Texture.Width, asset.Texture.Height);
                JsonObject row;
                if (!all.TryGetValue(id, out row))
                {
                    string path = Required(slice, "path");
                    int slot;
                    if (!slots.TryGetValue(id, out slot)) slots.Add(id, slot = next++);
                    row = new JsonObject();
                    row.Set("type", "Image");
                    row.Set("id", id);
                    row.Set("path", path);
                    row.Set("parent", atlas);
                    row.Set("slot", slot);
                    group.Array("resources").Add(row);
                    changed = true;
                }
                else if (row.Text("parent") != atlas || row.Text("type") != "Image")
                    throw new InvalidDataException("切图 ID 已被同组的其他资源使用。" + id);
                string provided = slice.Text("path");
                if (provided != null && LogicalPath(row) != provided)
                {
                    row.Set("path", provided);
                    changed = true;
                }
                foreach (string field in new[] { "ax", "ay", "aw", "ah", "x", "y", "cols", "rows" })
                    if (slice.Get(field) != null) changed |= UpdateInt(row, field, slice.Int(field));
            }
            return changed;
        }

        private static bool UpdateInt(JsonObject row, string field, int value)
        {
            if (row.Int(field) == value) return false;
            row.Set(field, value);
            return true;
        }

        internal static bool IsSimple(JsonObject group) { return group.Text("type") == "simple"; }
        internal static IEnumerable<JsonObject> Resources(JsonObject group) { return group.Array("resources").Cast<JsonObject>(); }

        internal static string Normalize(string path) { return path.Replace('/', '\\'); }

        internal static string PhysicalPath(JsonObject row)
        {
            string name = Normalize(LogicalPath(row));
            if (row.Flag("atlas") && !name.EndsWith(".PTX", StringComparison.OrdinalIgnoreCase)) name += ".PTX";
            string type = row.Text("type");
            if ((type == "SoundBank" || type == "DecodedSoundBank") && !name.EndsWith(".BNK", StringComparison.OrdinalIgnoreCase)) name += ".BNK";
            return name;
        }

        internal static string LogicalPath(JsonObject row)
        {
            var words = row.Get("path") as List<object>;
            return words == null ? Required(row, "path") : String.Join("\\", words.Cast<string>());
        }

        internal static string Required(JsonObject row, string key)
        {
            string value = row.Text(key);
            if (String.IsNullOrEmpty(value)) throw new InvalidDataException("资源清单缺少字段。" + key);
            return value;
        }

        internal static void ValidateCrop(JsonObject row, int width, int height)
        {
            int x = row.Int("ax"), y = row.Int("ay"), w = row.Int("aw"), h = row.Int("ah");
            if (x < 0 || y < 0 || w <= 0 || h <= 0 || (long)x + w > width || (long)y + h > height)
                throw new InvalidDataException("切图矩形超出图集。" + Required(row, "id"));
        }

        private static int GroupResolution(JsonObject group)
        {
            var value = group.Get("res");
            int res;
            if (value == null) return 0;
            if (value is string && Int32.TryParse((string)value, out res) && res >= 0) return res;
            throw new InvalidDataException("资源清单的 res 须为非负整数字符串。");
        }

        private static JsonObject Describe(Asset asset)
        {
            string path = Normalize(asset.Path), extension = Path.GetExtension(path).ToUpperInvariant();
            string stem = path.Substring(0, path.Length - extension.Length);
            string label = Identifier(stem);
            string type = "File", id = "RESFILE_" + label;
            if (asset.Texture != null) { type = "Image"; id = "ATLASIMAGE_ATLAS_" + Identifier(Path.GetFileName(stem)); path = stem; }
            else if (extension == ".PAM") { type = "PopAnim"; id = "POPANIM_" + label; }
            else if (extension == ".BNK") { type = "SoundBank"; id = "SOUNDBANK_" + Identifier(Path.GetFileName(stem)); path = stem; }
            else if (extension == ".TTF") { type = "PrimeFont"; id = Identifier(Path.GetFileName(stem)); }
            var row = new JsonObject();
            row.Set("type", type);
            row.Set("id", id);
            row.Set("path", path);
            if (asset.Texture != null)
            {
                row.Set("atlas", true);
                row.Set("runtime", true);
                row.Set("width", asset.Texture.Width);
                row.Set("height", asset.Texture.Height);
            }
            return row;
        }

        private static string Identifier(string value)
        {
            return new String(value.ToUpperInvariant().Select(ch => Char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
        }

        internal byte[] WriteNewton()
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, JsonText.Utf8))
            {
                writer.Write(document.Int("slot_count"));
                writer.Write(document.Array("groups").Count);
                foreach (JsonObject group in Groups)
                {
                    string type = Required(group, "type");
                    bool simple = IsSimple(group);
                    if (!simple && type != "composite") throw new InvalidDataException("未知资源组类型。" + type);
                    List<object> children = group.Array("subgroups", true), resources = group.Array("resources", true);
                    writer.Write((byte)(simple ? 2 : 1));
                    writer.Write(GroupResolution(group));
                    writer.Write(children.Count);
                    writer.Write(resources.Count);
                    string parent = group.Text("parent");
                    writer.Write(true);
                    writer.Write(parent != null);
                    WriteText(writer, Required(group, "id"));
                    if (parent != null) WriteText(writer, parent);
                    foreach (JsonObject child in children)
                    {
                        writer.Write(GroupResolution(child));
                        WriteText(writer, Required(child, "id"));
                    }
                    foreach (JsonObject resource in resources) WriteNewtonRow(writer, resource);
                }
                return stream.ToArray();
            }
        }

        private static void WriteNewtonRow(BinaryWriter writer, JsonObject row)
        {
            string type = Required(row, "type");
            int tag = System.Array.IndexOf(Types, type) + 1;
            if (tag == 0) throw new InvalidDataException("NEWTON 不认识资源类型。" + type);
            string parent = row.Text("parent");
            writer.Write((byte)tag);
            writer.Write(row.Int("slot"));
            writer.Write(row.Int("width"));
            writer.Write(row.Int("height"));
            writer.Write(row.Int("x", parent == null ? Int32.MaxValue : 0));
            writer.Write(row.Int("y", parent == null ? Int32.MaxValue : 0));
            foreach (string field in new[] { "ax", "ay", "aw", "ah" }) writer.Write(row.Int(field));
            writer.Write(row.Int("cols", 1));
            writer.Write(row.Int("rows", 1));
            writer.Write(row.Flag("atlas"));
            writer.Write(true);
            writer.Write(true);
            writer.Write(parent != null);
            WriteText(writer, Required(row, "id"));
            WriteText(writer, LogicalPath(row));
            if (parent != null) WriteText(writer, parent);
        }

        private static void WriteText(BinaryWriter writer, string value)
        {
            byte[] bytes = JsonText.Utf8.GetBytes(value);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
    }
}
