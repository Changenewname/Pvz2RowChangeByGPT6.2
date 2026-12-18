using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using RtonTool;

namespace AssetEditor
{
    internal static class PamXfl
    {
        private static readonly XNamespace Ns = "http://ns.adobe.com/xfl/2008/";
        private static readonly string[] MatrixValues = { "a", "b", "c", "d", "tx", "ty" };
        private static readonly string[] ColorValues = { "red", "green", "blue", "alpha" };
        private const string Sidecar = "PAM.source.json";
        private const string Labels = "PAM labels";
        private const string LayerPrefix = "PAM ";

        internal sealed class ExportResult
        {
            internal string Marker;
            internal int MissingImages, ImageCount;
        }

        internal static ExportResult Export(byte[] json, string source, string project, string destination)
        {
            byte[] canonical = Pam.Export(Pam.Import(json));
            var animation = JsonText.Parse(canonical);
            JsonObject[] images = animation.Array("images").Cast<JsonObject>().ToArray();
            JsonObject[] sprites = animation.Array("sprites").Cast<JsonObject>().ToArray();
            string[] ids = images.Select(image => image.Text("name", "").Split('|').Last()).ToArray();
            var found = Atlas.AnimationMedia(source, project, ids);
            int missing = 0;
            if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("请选择新的 XFL 工程文件夹。");
            string stage = Path.Combine(Path.GetDirectoryName(destination), ".pvz-" + Guid.NewGuid().ToString("N"));
            string library = Path.Combine(stage, "LIBRARY"), bin = Path.Combine(stage, "bin");
            Directory.CreateDirectory(library);
            Directory.CreateDirectory(bin);
            try
            {
                var media = Element("media");
                var includes = Element("symbols");
                for (int i = 0; i < images.Length; i++)
                {
                    byte[] raster;
                    if (!found.TryGetValue(ids[i], out raster)) missing++;
                    string bitmap = BitmapName(i), dat = "Bitmap_" + i + ".dat";
                    Size size = WriteBitmap(raster, images[i], Path.Combine(library, bitmap), Path.Combine(bin, dat));
                    media.Add(Element("DOMBitmapItem", Attr("name", bitmap), Attr("href", bitmap), Attr("bitmapDataHRef", dat),
                        Attr("frameRight", size.Width * 20), Attr("frameBottom", size.Height * 20), Attr("allowSmoothing", "true"),
                        Attr("compressionType", "lossless"), Attr("originalCompressionType", "lossless"), Attr("useImportedJPEGData", "false")));
                    string name = ImageName(i);
                    var instance = Element("DOMBitmapInstance", Attr("libraryItemName", bitmap), Matrix(PamTimeline.ReadMatrix(images[i], true)));
                    XElement timeline = Element("DOMTimeline", Attr("name", name), Element("layers", Layer("Bitmap", new[] { Frame(0, 1, instance) })));
                    SaveSymbol(library, name, timeline, includes);
                }
                int[] lengths = sprites.Select(sprite => sprite.Array("frames").Count).ToArray();
                for (int i = 0; i < sprites.Length; i++)
                    SaveSymbol(library, SpriteName(i), Timeline(sprites[i], SpriteName(i), lengths, images.Length), includes);
                var main = animation.Get("main_sprite") as JsonObject;
                XElement mainTimeline = main == null ? Element("DOMTimeline", Attr("name", "Scene 1"), Element("layers",
                    Layer(Labels, new[] { Frame(0, 1) }))) : Timeline(main, "Scene 1", lengths, images.Length);
                var root = Element("DOMDocument", Attr("xflVersion", "2.97"), Attr("creatorInfo", "PvzAssetEditor"),
                    Attr("frameRate", Math.Max(1, animation.Int("fps"))), Attr("width", Math.Max(1, animation.Int("width_twips") / 20.0)),
                    Attr("height", Math.Max(1, animation.Int("height_twips") / 20.0)), Attr("backgroundColor", "#FFFFFF"),
                    media, includes, Element("timelines", mainTimeline));
                root.Save(Path.Combine(stage, "DOMDocument.xml"));
                File.WriteAllBytes(Path.Combine(stage, Sidecar), canonical);
                string file = Path.GetFileNameWithoutExtension(source) + ".xfl";
                File.WriteAllText(Path.Combine(stage, file), "PROXY-CS5", JsonText.Utf8);
                Directory.Move(stage, destination);
                return new ExportResult { Marker = Path.Combine(destination, file), MissingImages = missing, ImageCount = images.Length };
            }
            finally { TemporaryDirectory.Delete(stage); }
        }

        internal static byte[] Import(string input)
        {
            string folder = Directory.Exists(input) ? input : Path.GetDirectoryName(input);
            string sidecar = Path.Combine(folder, Sidecar);
            if (!File.Exists(sidecar)) throw new FileNotFoundException("XFL 工程缺少 PAM.source.json。请选择由修改器导出的完整工程。", sidecar);
            var animation = JsonText.Parse(File.ReadAllBytes(sidecar));
            XElement doc = Load(Path.Combine(folder, "DOMDocument.xml"), "DOMDocument");
            int originalRate = animation.Int("fps");
            int fps = Integral(doc, "frameRate", Math.Max(1, originalRate));
            if (fps < 1 || fps > 255) throw new InvalidDataException("PAM 帧率须为 1 至 255 的整数。");
            if (fps != Math.Max(1, originalRate)) animation.Set("fps", fps);
            JsonObject[] images = animation.Array("images").Cast<JsonObject>().ToArray();
            JsonObject[] sprites = animation.Array("sprites").Cast<JsonObject>().ToArray();
            var symbols = new Dictionary<string, PamTimeline.Pose>(StringComparer.Ordinal);
            for (int index = 0; index < images.Length; index++)
                symbols.Add(ImageName(index), new PamTimeline.Pose { Resource = index });
            for (int index = 0; index < sprites.Length; index++)
                symbols.Add(SpriteName(index), new PamTimeline.Pose { Resource = index, Sprite = true });
            var includes = Required(doc, "symbols").Elements(Ns + "Include").ToDictionary(
                include => Attribute(include, "href"), StringComparer.Ordinal);
            string library = Path.Combine(folder, "LIBRARY");
            for (int i = 0; i < images.Length; i++) ImportImage(images[i], library, includes, i);
            for (int i = 0; i < sprites.Length; i++) ReadTimeline(sprites[i], GetTimeline(library, includes, SpriteName(i)), symbols);
            var stages = Required(doc, "timelines").Elements(Ns + "DOMTimeline").ToArray();
            if (stages.Length != 1) throw new InvalidDataException("PAM 工程需要一个主场景。");
            var main = animation.Get("main_sprite") as JsonObject;
            if (main != null) ReadTimeline(main, stages[0], symbols);
            return Pam.Import(JsonText.Render(animation));
        }

        private static void ImportImage(JsonObject image, string library, Dictionary<string, XElement> includes, int index)
        {
            XElement timeline = GetTimeline(library, includes, ImageName(index));
            var elements = timeline.Descendants(Ns + "elements").SelectMany(el => el.Elements()).ToArray();
            if (elements.Length != 1 || elements[0].Name != Ns + "DOMBitmapInstance" ||
                Attribute(elements[0], "libraryItemName") != BitmapName(index))
                throw new InvalidDataException("图片符号必须保留同名位图实例。" + ImageName(index));
            double[] next = ReadMatrix(elements[0]);
            if (PamTimeline.SameMatrix(next, PamTimeline.ReadMatrix(image, true))) return;
            for (int i = 0; i < 4; i++) image.Set(MatrixValues[i] + "_image_fixed", PamTimeline.Quantize(next[i], 1310720));
            image.Set("x_twips", PamTimeline.Quantize(next[4], 20));
            image.Set("y_twips", PamTimeline.Quantize(next[5], 20));
        }

        private static XElement GetTimeline(string library, Dictionary<string, XElement> includes, string name)
        {
            string file = name + ".xml";
            if (!includes.ContainsKey(file)) throw new InvalidDataException("XFL 缺少 PAM 符号。" + name);
            XElement symbol = Load(Path.Combine(library, file), "DOMSymbolItem");
            if (Attribute(symbol, "name") != name) throw new InvalidDataException("XFL 库符号名称已变更。" + name);
            return Required(Required(symbol, "timeline"), "DOMTimeline");
        }

        private static XElement Load(string path, string root)
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64L * 1024 * 1024 };
            using (var reader = XmlReader.Create(path, settings))
            {
                XElement xml = XDocument.Load(reader).Root;
                if (xml == null || xml.Name != Ns + root) throw new InvalidDataException("无效的 XFL XML。" + path);
                return xml;
            }
        }

        private static void ReadTimeline(JsonObject sprite, XElement source, Dictionary<string, PamTimeline.Pose> symbols)
        {
            var timeline = new PamTimeline(sprite);
            int count = timeline.Frames.Count;
            var layers = new Dictionary<int, List<PamTimeline.Keyframe>>();
            var labels = new Dictionary<int, string>();
            bool seenLabels = false;
            foreach (XElement layer in Required(source, "layers").Elements(Ns + "DOMLayer"))
            {
                string name = Attribute(layer, "name"), kind = Attribute(layer, "layerType", "normal");
                if (kind != "normal") throw new InvalidDataException("PAM 时间轴只支持普通帧图层。" + name);
                bool labelTrack = name == Labels;
                if (labelTrack && seenLabels) throw new InvalidDataException("XFL 标签图层重复。");
                if (labelTrack) seenLabels = true;
                int depth = 0;
                if (!labelTrack && (!name.StartsWith(LayerPrefix, StringComparison.Ordinal) ||
                    !Int32.TryParse(name.Substring(LayerPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out depth) || layers.ContainsKey(depth)))
                    throw new InvalidDataException("XFL 图层名称须为 PAM 加层编号，编号须唯一。" + name);
                var keys = new List<PamTimeline.Keyframe>();
                int position = 0;
                foreach (XElement frame in Required(layer, "frames").Elements(Ns + "DOMFrame"))
                {
                    int start = Integral(frame, "index", -1), duration = Integral(frame, "duration", 1);
                    if (Attribute(frame, "tweenType", "none") != "none" || frame.Elements().Any(el => el.Name != Ns + "elements"))
                        throw new InvalidDataException("请使用普通关键帧。PAM 回写仅支持逐帧实例和帧标签。" + name);
                    if (duration < 1 || start < position || (long)start + duration > Math.Max(count, 1))
                        throw new InvalidDataException("XFL 帧重叠或超出原 PAM 总帧数。" + name);
                    XElement[] children = (frame.Element(Ns + "elements") ?? Element("elements")).Elements().ToArray();
                    string label = Attribute(frame, "name", null);
                    if (labelTrack)
                    {
                        if (children.Length != 0) throw new InvalidDataException("标签图层只可包含帧标签。");
                        if (label != null && (label.Length != 0 || Attribute(frame, "labelType") == "name") && start < count)
                            labels.Add(start, label);
                    }
                    else
                    {
                        if (label != null && label.Length != 0) throw new InvalidDataException("请在 PAM labels 图层编辑帧标签。");
                        if (children.Length > 1 || children.Length == 1 && children[0].Name != Ns + "DOMSymbolInstance")
                            throw new InvalidDataException("PAM 图层每帧最多可放置一个库符号。" + name);
                        if (position < start) keys.Add(new PamTimeline.Keyframe(position, null));
                        keys.Add(new PamTimeline.Keyframe(start, children.Length == 0 ? null : ReadInstance(children[0], symbols)));
                    }
                    position = start + duration;
                }
                if (!labelTrack)
                {
                    if (position < count) keys.Add(new PamTimeline.Keyframe(position, null));
                    layers.Add(depth, keys);
                }
            }
            foreach (int depth in timeline.Layers.Keys.Union(layers.Keys).OrderBy(index => index))
            {
                List<PamTimeline.Keyframe> keys;
                if (!layers.TryGetValue(depth, out keys)) keys = new List<PamTimeline.Keyframe>();
                timeline.EditLayer(depth, keys);
            }
            timeline.EditLabels(labels);
        }

        private static PamTimeline.Pose ReadInstance(XElement xml, Dictionary<string, PamTimeline.Pose> symbols)
        {
            string name = Attribute(xml, "libraryItemName");
            PamTimeline.Pose source;
            if (!symbols.TryGetValue(name, out source)) throw new InvalidDataException("XFL 引用了未知的 PAM 符号。" + name);
            var pose = source.Copy();
            pose.Name = Attribute(xml, "name", null);
            string blend = Attribute(xml, "blendMode", "normal");
            if (blend != "normal" && blend != "add" || xml.Element(Ns + "filters") != null || xml.Element(Ns + "matrix3D") != null)
                throw new InvalidDataException("PAM 支持普通及加色混合和二维仿射矩阵。" + name);
            pose.Additive = blend == "add";
            pose.Matrix = ReadMatrix(xml);
            XElement color = xml.Element(Ns + "color");
            if (color != null)
            {
                color = Required(color, "Color");
                if (Attribute(color, "tintColor", null) != null || Attribute(color, "brightness", null) != null)
                    throw new InvalidDataException("请使用 RGBA 乘数编辑颜色。");
                pose.Color = ColorValues.Select(channel => ReadColor(color, channel)).ToArray();
            }
            return pose;
        }

        private static int ReadColor(XElement xml, string channel)
        {
            double value = Numeric(xml, channel + "Multiplier", 1);
            if (value < 0 || value > 1 || Numeric(xml, channel + "Offset", 0) != 0)
                throw new InvalidDataException("PAM 颜色乘数须在 0 至 1 之间，颜色偏移须为 0。");
            return PamTimeline.Quantize(value, 255);
        }

        private static XElement Timeline(JsonObject sprite, string name, int[] lengths, int images)
        {
            var timeline = new PamTimeline(sprite);
            int count = Math.Max(1, timeline.Frames.Count);
            var layers = Element("layers");
            var events = new SortedDictionary<int, string>(timeline.Labels);
            if (!events.ContainsKey(0)) events.Add(0, null);
            int[] indexes = events.Keys.Concat(new[] { count }).ToArray();
            layers.Add(Layer(Labels, events.Select((pair, index) =>
            {
                XElement frame = Frame(pair.Key, indexes[index + 1] - pair.Key);
                if (pair.Value != null) frame.Add(Attr("name", pair.Value), Attr("labelType", "name"));
                return frame;
            })));
            foreach (var entry in timeline.Layers.Reverse())
            {
                var keys = entry.Value.ToList();
                if (keys[0].Index != 0) keys.Insert(0, new PamTimeline.Keyframe(0, null));
                var frames = new List<XElement>();
                for (int index = 0; index < keys.Count; index++)
                {
                    PamTimeline.Keyframe key = keys[index];
                    int duration = (index + 1 < keys.Count ? keys[index + 1].Index : count) - key.Index;
                    XElement instance = key.Pose == null ? null : Instance(key.Pose, key.Index, lengths, images);
                    frames.Add(Frame(key.Index, duration, instance));
                }
                layers.Add(Layer(LayerPrefix + entry.Key, frames));
            }
            return Element("DOMTimeline", Attr("name", name), layers);
        }

        private static XElement Instance(PamTimeline.Pose pose, int frame, int[] lengths, int images)
        {
            if (pose.Resource >= (pose.Sprite ? lengths.Length : images)) throw new InvalidDataException("PAM 资源索引超出库范围。");
            var instance = Element("DOMSymbolInstance", Attr("libraryItemName", pose.Sprite ? SpriteName(pose.Resource) : ImageName(pose.Resource)),
                Attr("symbolType", "graphic"), Attr("loop", pose.Sprite ? "loop" : "single frame"));
            if (pose.Name != null) instance.Add(Attr("name", pose.Name));
            if (pose.Additive) instance.Add(Attr("blendMode", "add"));
            if (pose.Sprite && lengths[pose.Resource] > 0)
            {
                long playing = pose.SpriteFrame >= 0 ? pose.SpriteFrame : pose.Preload + ((long)(frame - pose.Start) * pose.Rate >> 16);
                int length = lengths[pose.Resource];
                instance.Add(Attr("firstFrame", (playing % length + length) % length));
            }
            instance.Add(Matrix(pose.Matrix));
            if (pose.Color.Any(value => value != 255))
                instance.Add(Element("color", Element("Color", ColorValues.Select((key, index) => Attr(key + "Multiplier", pose.Color[index] / 255.0)))));
            return instance;
        }

        private static void SaveSymbol(string library, string name, XElement timeline, XElement includes)
        {
            string file = name + ".xml";
            Element("DOMSymbolItem", Attr("name", name), Attr("symbolType", "graphic"), Element("timeline", timeline)).Save(Path.Combine(library, file));
            includes.Add(Element("Include", Attr("href", file)));
        }

        private static XElement Layer(string name, IEnumerable<XElement> frames)
        {
            return Element("DOMLayer", Attr("name", name), Element("frames", frames));
        }

        private static XElement Frame(int index, int duration, XElement instance = null)
        {
            return Element("DOMFrame", Attr("index", index), Attr("duration", duration), Attr("keyMode", 9728), Element("elements", instance));
        }

        private static XElement Matrix(double[] m)
        {
            return Element("matrix", Element("Matrix", MatrixValues.Select((key, i) => Attr(key, m[i].ToString("R", CultureInfo.InvariantCulture)))));
        }

        private static double[] ReadMatrix(XElement xml)
        {
            XElement matrix = xml.Element(Ns + "matrix");
            matrix = matrix == null ? new XElement(Ns + "Matrix") : Required(matrix, "Matrix");
            return MatrixValues.Select((key, i) => Numeric(matrix, key, i == 0 || i == 3 ? 1 : 0)).ToArray();
        }

        private static XElement Element(string name, params object[] contents) { return new XElement(Ns + name, contents); }
        private static XAttribute Attr(string name, object value) { return new XAttribute(name, value); }
        private static string SpriteName(int index) { return "sprite_" + index.ToString("D4", CultureInfo.InvariantCulture); }
        private static string ImageName(int index) { return "image_" + index.ToString("D4", CultureInfo.InvariantCulture); }
        private static string BitmapName(int index) { return "pixels_" + index.ToString("D4", CultureInfo.InvariantCulture) + ".png"; }

        private static XElement Required(XElement row, string name)
        {
            XElement result = row.Element(Ns + name);
            if (result == null) throw new InvalidDataException("XFL 缺少 XML 节点。" + name);
            return result;
        }

        private static string Attribute(XElement row, string name, string fallback = null) { return (string)row.Attribute(name) ?? fallback; }

        private static double Numeric(XElement row, string name, double fallback)
        {
            string raw = Attribute(row, name);
            if (raw == null) return fallback;
            double value;
            if (!Double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || Double.IsNaN(value) || Double.IsInfinity(value))
                throw new InvalidDataException("XFL 数值无效。" + name);
            return value;
        }

        private static int Integral(XElement row, string name, int fallback)
        {
            double value = Numeric(row, name, fallback);
            if (Math.Truncate(value) != value || value < Int32.MinValue || value > Int32.MaxValue)
                throw new InvalidDataException("XFL 字段需要整数。" + name);
            return (int)value;
        }

        private static Size WriteBitmap(byte[] png, JsonObject image, string pngPath, string datPath)
        {
            int width = Math.Max(1, image.Int("width")), height = Math.Max(1, image.Int("height"));
            if (width > 8192 || height > 8192 || (long)width * height > 33554432)
                throw new InvalidDataException("PAM 位图尺寸超出 XFL 导出范围。" + image.Text("name"));
            using (var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                if (png != null)
                using (var source = new MemoryStream(png, false))
                using (var original = new Bitmap(source))
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(original, 0, 0, width, height);
                }
                bitmap.Save(pngPath, ImageFormat.Png);
                XflBitmap.Write(bitmap, datPath);
            }
            return new Size(width, height);
        }
    }
}
