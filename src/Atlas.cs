using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using RtonTool;

namespace AssetEditor
{
    internal sealed class Atlas
    {
        internal sealed class Slice
        {
            internal readonly string Id, Source;
            internal readonly Rectangle Bounds;
            internal readonly int X, Y, Columns, Rows;
            internal Slice(JsonObject row, int width, int height)
            {
                ResourceManifest.ValidateCrop(row, width, height);
                Id = ResourceManifest.Required(row, "id");
                Source = ResourceManifest.LogicalPath(row);
                Bounds = new Rectangle(row.Int("ax"), row.Int("ay"), row.Int("aw"), row.Int("ah"));
                X = row.Int("x");
                Y = row.Int("y");
                Columns = row.Int("cols", 1);
                Rows = row.Int("rows", 1);
            }
        }

        internal readonly Ptx Texture;
        internal readonly string Path;
        internal readonly List<Slice> Slices;
        private readonly string id;

        private Atlas(string path, Ptx texture, JsonObject group, JsonObject parent)
        {
            Path = path;
            Texture = texture;
            id = ResourceManifest.Required(parent, "id");
            if (texture.Width != parent.Int("width") || texture.Height != parent.Int("height"))
                throw new InvalidDataException("PTX 与资源清单的图集尺寸不一致。" + path);
            Slices = ResourceManifest.Resources(group).Where(row => row.Text("parent") == id)
                .Select(row => new Slice(row, texture.Width, texture.Height)).ToList();
        }

        internal static Atlas Open(string path, Ptx texture, string manifest)
        {
            string root = FindProject(path);
            if (manifest == null && root == null) throw new FileNotFoundException("需要选择对应的 RESOURCES.RTON 或已解码的 JSON。");
            var data = ResourceManifest.Read(manifest ?? FindManifest(root));
            string groupName = root == null ? null : GroupOf(root, path);
            var matches = data.Groups.Where(ResourceManifest.IsSimple)
                .Where(group => groupName == null || String.Equals(group.Text("id"), groupName, StringComparison.OrdinalIgnoreCase))
                .SelectMany(group => ResourceManifest.Resources(group).Where(row => row.Flag("atlas") &&
                    String.Equals(System.IO.Path.GetFileName(ResourceManifest.PhysicalPath(row)), System.IO.Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
                    .Select(row => new { Group = group, Parent = row })).ToArray();
            if (matches.Length != 1) throw new InvalidDataException("资源清单中需要有一条与纹理相符的图集记录。" + path);
            return new Atlas(path, texture, matches[0].Group, matches[0].Parent);
        }

        internal static string FindProject(string path)
        {
            for (string folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)); folder != null;
                folder = System.IO.Path.GetDirectoryName(folder))
                if (Directory.Exists(System.IO.Path.Combine(folder, ".rsb-index")) && Directory.Exists(System.IO.Path.Combine(folder, "groups")))
                    return folder;
            return null;
        }

        private static string GroupOf(string root, string path)
        {
            string prefix = System.IO.Path.Combine(root, "groups") + System.IO.Path.DirectorySeparatorChar;
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            string folder = path.Substring(prefix.Length).Split(System.IO.Path.DirectorySeparatorChar)[0];
            int index = folder.IndexOf('_');
            return index < 0 ? null : folder.Substring(index + 1);
        }

        private static string FindManifest(string root)
        {
            string groups = System.IO.Path.Combine(root, "groups");
            string folder = Directory.EnumerateDirectories(groups, "*___MANIFESTGROUP__").SingleOrDefault();
            if (folder == null) throw new FileNotFoundException("工程缺少 __MANIFESTGROUP__ 资源清单。", root);
            return System.IO.Path.Combine(folder, ResourceManifest.RtonPath);
        }

        internal byte[] Crop(byte[] atlas, Slice slice)
        {
            Rectangle bounds = slice.Bounds;
            var rgba = new byte[checked(bounds.Width * bounds.Height * 4)];
            for (int y = 0; y < bounds.Height; y++)
                Buffer.BlockCopy(atlas, ((bounds.Y + y) * Texture.Width + bounds.X) * 4,
                    rgba, y * bounds.Width * 4, bounds.Width * 4);
            return new Ptx(bounds.Width, bounds.Height, 0, 0, 100).WritePng(rgba);
        }

        internal int Export(string destination)
        {
            if (Slices.Count == 0) throw new InvalidDataException("这张图集没有可切分的图片条目。");
            if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("请选择新的切图文件夹。");
            string staging = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(destination), ".pvz-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                byte[] pixels = Texture.Decode(File.ReadAllBytes(Path));
                var list = new List<object>();
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Slice slice in Slices)
                {
                    string name = SafeFile(slice.Id);
                    for (int suffix = 2; !names.Add(name); suffix++) name = SafeFile(slice.Id) + "_" + suffix;
                    string file = name + ".png";
                    File.WriteAllBytes(System.IO.Path.Combine(staging, file), Crop(pixels, slice));
                    var row = new JsonObject();
                    row.Set("id", slice.Id);
                    row.Set("file", file);
                    row.Set("path", slice.Source);
                    row.Set("ax", slice.Bounds.X);
                    row.Set("ay", slice.Bounds.Y);
                    row.Set("aw", slice.Bounds.Width);
                    row.Set("ah", slice.Bounds.Height);
                    row.Set("x", slice.X);
                    row.Set("y", slice.Y);
                    if (slice.Columns != 1) row.Set("cols", slice.Columns);
                    if (slice.Rows != 1) row.Set("rows", slice.Rows);
                    list.Add(row);
                }
                var meta = new JsonObject();
                meta.Set("atlas", id);
                meta.Set("width", Texture.Width);
                meta.Set("height", Texture.Height);
                meta.Set("sprites", list);
                File.WriteAllBytes(System.IO.Path.Combine(staging, "atlas.json"), JsonText.Render(meta));
                Directory.Move(staging, destination);
                return list.Count;
            }
            finally { TemporaryDirectory.Delete(staging); }
        }

        internal static byte[] Merge(Ptx texture, byte[] original, string folder)
        {
            var metadata = JsonText.Parse(File.ReadAllBytes(System.IO.Path.Combine(folder, "atlas.json")));
            if (metadata.Int("width") != texture.Width || metadata.Int("height") != texture.Height)
                throw new InvalidDataException("切图工程和原图集的尺寸不一致。");
            byte[] rgba = texture.Decode(original);
            var overwritten = new bool[checked(texture.Width * texture.Height)];
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonObject row in metadata.Array("sprites"))
            {
                ResourceManifest.ValidateCrop(row, texture.Width, texture.Height);
                string name = ResourceManifest.Required(row, "file");
                if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || name != System.IO.Path.GetFileName(name) ||
                    name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 || !names.Add(name))
                    throw new InvalidDataException("切图工程的 PNG 文件名不合法或重复。" + name);
                int x = row.Int("ax"), y = row.Int("ay"), w = row.Int("aw"), h = row.Int("ah");
                var crop = new Ptx(w, h, 0, 0, 100);
                byte[] pixels = crop.ReadPng(File.ReadAllBytes(System.IO.Path.Combine(folder, name)));
                for (int cy = 0; cy < h; cy++)
                for (int cx = 0; cx < w; cx++)
                {
                    int dest = (y + cy) * texture.Width + x + cx, source = (cy * w + cx) * 4;
                    if (overwritten[dest])
                    {
                        for (int channel = 0; channel < 4; channel++)
                            if (pixels[source + channel] != rgba[dest * 4 + channel])
                                throw new InvalidDataException("有重叠的切图修改了同一像素。" + name);
                    }
                    else
                    {
                        for (int channel = 0; channel < 4; channel++) rgba[dest * 4 + channel] = pixels[source + channel];
                        overwritten[dest] = true;
                    }
                }
            }
            return texture.Replace(original, texture.WritePng(rgba));
        }

        internal static string SafeFile(string name)
        {
            return new String(name.Take(160).Select(ch => Char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' ? ch : '_').ToArray());
        }

        internal static Dictionary<string, byte[]> AnimationMedia(string animation, string project, IEnumerable<string> ids)
        {
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            if (project == null) return result;
            string group = GroupOf(project, animation), family = null;
            var manifest = ResourceManifest.Read(FindManifest(project));
            JsonObject parent = manifest.Groups.FirstOrDefault(row => String.Equals(row.Text("id"), group, StringComparison.OrdinalIgnoreCase));
            if (parent != null) family = parent.Text("parent", group);
            var wanted = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            var matches = manifest.Groups.Where(ResourceManifest.IsSimple)
                .OrderBy(row => row.Text("parent", row.Text("id")) == family ? 0 : 1)
                .ThenBy(row => row.Text("res") == "768" ? 0 : 1);
            var directories = Directory.EnumerateDirectories(System.IO.Path.Combine(project, "groups")).ToDictionary(
                path => System.IO.Path.GetFileName(path).Substring(System.IO.Path.GetFileName(path).IndexOf('_') + 1), StringComparer.OrdinalIgnoreCase);
            foreach (JsonObject row in matches)
            {
                if (wanted.Count == 0) break;
                string folder;
                if (!directories.TryGetValue(row.Text("id"), out folder)) continue;
                JsonObject[] records = ResourceManifest.Resources(row).ToArray();
                var parents = records.Where(child => child.Text("parent") != null && wanted.Contains(child.Text("id")))
                    .GroupBy(child => child.Text("parent"));
                foreach (var list in parents)
                {
                    JsonObject atlasRow = records.FirstOrDefault(candidate => candidate.Flag("atlas") && candidate.Text("id") == list.Key);
                    if (atlasRow == null) continue;
                    string path = System.IO.Path.Combine(folder, ResourceManifest.PhysicalPath(atlasRow));
                    if (!File.Exists(path) || !File.Exists(path + ".json")) continue;
                    var atlas = new Atlas(path, Ptx.ReadMetadata(path + ".json"), row, atlasRow);
                    byte[] pixels = atlas.Texture.Decode(File.ReadAllBytes(path));
                    foreach (Slice slice in atlas.Slices)
                        if (wanted.Remove(slice.Id)) result.Add(slice.Id, atlas.Crop(pixels, slice));
                }
            }
            return result;
        }
    }

    internal static class TemporaryDirectory
    {
        internal static void Delete(string path)
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
    }
}
