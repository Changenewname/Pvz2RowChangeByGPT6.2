using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RtonTool;

namespace AssetEditor
{
    internal sealed class PamTimeline
    {
        private static readonly string[] MatrixNames = { "a", "b", "c", "d" };
        private static readonly string[] Colors = { "r", "g", "b", "a" };
        private static readonly string[] Rectangle = { "source_x_twips", "source_y_twips", "source_width_twips", "source_height_twips" };

        internal sealed class Pose
        {
            internal int Resource, Start, Preload, Rate = 65536, SpriteFrame;
            internal bool Sprite, Additive;
            internal string Name;
            internal double[] Matrix = { 1, 0, 0, 1, 0, 0 };
            internal int[] Color = { 255, 255, 255, 255 };
            internal int[] Source;
            internal Pose Copy() { return (Pose)MemberwiseClone(); }
        }

        internal sealed class Keyframe
        {
            internal readonly int Index;
            internal readonly Pose Pose;
            internal Keyframe(int index, Pose pose) { Index = index; Pose = pose; }
        }

        internal readonly List<JsonObject> Frames;
        internal readonly SortedDictionary<int, List<Keyframe>> Layers = new SortedDictionary<int, List<Keyframe>>();
        internal readonly Dictionary<int, string> Labels = new Dictionary<int, string>();

        internal PamTimeline(JsonObject sprite)
        {
            Frames = sprite.Array("frames").Cast<JsonObject>().ToList();
            var active = new Dictionary<int, Pose>();
            for (int index = 0; index < Frames.Count; index++)
            {
                JsonObject frame = Frames[index];
                string label = frame.Text("label");
                if (label != null) Labels.Add(index, label);
                foreach (JsonObject remove in frame.Array("remove", true))
                {
                    int depth = Depth(remove, "index_code", 0x7ff);
                    if (active.Remove(depth)) Record(depth, index, null);
                }
                foreach (JsonObject add in frame.Array("add", true))
                {
                    int flags = add.Int("index_and_flags");
                    int depth = Depth(add, "index_and_flags", 0x7ff);
                    int resource = add.Int("resource_index_code");
                    if (resource == 255) resource = add.Int("extended_resource_index");
                    var pose = new Pose { Resource = resource, Start = index, Sprite = (flags & 0x8000) != 0,
                        Additive = (flags & 0x4000) != 0, Name = add.Text("name"), Preload = add.Int("preload_frame"),
                        Rate = add.Int("time_scale_fixed_16_16", 65536), SpriteFrame = -1 };
                    active[depth] = pose;
                    Record(depth, index, pose);
                }
                foreach (JsonObject move in frame.Array("move", true))
                {
                    int depth = Depth(move, "index_and_flags", 0x3ff);
                    Pose pose;
                    if (!active.TryGetValue(depth, out pose)) continue;
                    pose = pose.Copy();
                    pose.Matrix = ReadMatrix(move, false);
                    int flags = move.Int("index_and_flags");
                    if ((flags & 0x2000) != 0) pose.Color = Colors.Select(ch => move.Int("color_" + ch)).ToArray();
                    if ((flags & 0x8000) != 0) pose.Source = Rectangle.Select(field => move.Int(field)).ToArray();
                    if ((flags & 0x400) != 0) pose.SpriteFrame = move.Int("sprite_frame");
                    active[depth] = pose;
                    Record(depth, index, pose);
                }
            }
        }

        private void Record(int depth, int index, Pose pose)
        {
            List<Keyframe> keys;
            if (!Layers.TryGetValue(depth, out keys)) Layers.Add(depth, keys = new List<Keyframe>());
            var key = new Keyframe(index, pose);
            if (keys.Count > 0 && keys[keys.Count - 1].Index == index) keys[keys.Count - 1] = key;
            else keys.Add(key);
        }

        private static int Depth(JsonObject row, string field, int mask)
        {
            int depth = row.Int(field) & mask;
            if (depth == mask) depth = row.Int("extended_index");
            if (depth < 0) throw new InvalidDataException("PAM 实例层编号不能为负数。");
            return depth;
        }

        internal static double[] ReadMatrix(JsonObject row, bool image)
        {
            var m = new double[6] { 1, 0, 0, 1, row.Int("x_twips") / 20.0, row.Int("y_twips") / 20.0 };
            int flags = row.Int("index_and_flags");
            if (image || (flags & 0x1000) != 0)
            {
                string suffix = image ? "_image_fixed" : "_fixed_16_16";
                double unit = image ? 1310720.0 : 65536.0;
                for (int i = 0; i < 4; i++) m[i] = row.Int(MatrixNames[i] + suffix) / unit;
            }
            else if ((flags & 0x4000) != 0)
            {
                double rotation = row.Int("angle_milli_radians") / 1000.0;
                m[0] = m[3] = Math.Cos(rotation);
                m[1] = Math.Sin(rotation);
                m[2] = -m[1];
            }
            return m;
        }

        internal static bool SameVisual(Pose a, Pose b)
        {
            if (a == null || b == null) return a == b;
            return a.Resource == b.Resource && a.Sprite == b.Sprite && a.Additive == b.Additive &&
                String.Equals(a.Name ?? "", b.Name ?? "", StringComparison.Ordinal) && a.Color.SequenceEqual(b.Color) && SameMatrix(a.Matrix, b.Matrix);
        }

        internal static bool SameMatrix(double[] a, double[] b)
        {
            for (int i = 0; i < a.Length; i++)
                if (Math.Abs(a[i] - b[i]) > (i < 4 ? 0.000001 : 0.001)) return false;
            return true;
        }

        internal void EditLayer(int depth, List<Keyframe> keys, bool force = false)
        {
            List<Keyframe> before;
            if (!Layers.TryGetValue(depth, out before)) before = new List<Keyframe>();
            int oldAt = 0, newAt = 0;
            Pose old = null, next = null, previous = null;
            bool changed = force;
            for (int index = 0; index < Frames.Count && !changed; index++)
            {
                Advance(before, ref oldAt, index, ref old);
                Advance(keys, ref newAt, index, ref next);
                changed = !SameVisual(old, next);
            }
            if (!changed) return;

            oldAt = newAt = 0;
            old = next = null;
            int originalStart = -1;
            for (int index = 0; index < Frames.Count; index++)
            {
                bool motionChanged = Advance(keys, ref newAt, index, ref next);
                Advance(before, ref oldAt, index, ref old);
                JsonObject frame = Frames[index];
                JsonObject oldMove = RemoveEvent(frame, "move", 4, depth, "index_and_flags", 0x3ff);
                RemoveEvent(frame, "add", 2, depth, "index_and_flags", 0x7ff);
                RemoveEvent(frame, "remove", 1, depth, "index_code", 0x7ff);
                bool sameSymbol = next != null && old != null && next.Sprite == old.Sprite && next.Resource == old.Resource;
                bool reset = sameSymbol && originalStart != old.Start && old.Start == index;
                bool add = next != null && (previous == null || reset || next.Resource != previous.Resource ||
                    next.Sprite != previous.Sprite || next.Additive != previous.Additive || next.Name != previous.Name);
                if (previous != null && (next == null || add)) AddEvent(frame, "remove", 1, IndexRow(depth, 0x7ff, 0, "index_code"));
                if (add)
                {
                    var row = AddRow(depth, next, sameSymbol ? old : null);
                    AddEvent(frame, "add", 2, row);
                }
                if (next != null && (add || motionChanged && !SameVisual(previous, next) || sameSymbol && oldMove != null))
                {
                    var move = MoveRow(depth, next, sameSymbol ? old : null, sameSymbol ? oldMove : null, add);
                    AddEvent(frame, "move", 4, move);
                }
                if (sameSymbol) originalStart = old.Start;
                previous = next;
            }
        }

        private static bool Advance(List<Keyframe> keys, ref int at, int frame, ref Pose pose)
        {
            if (at >= keys.Count || keys[at].Index != frame) return false;
            pose = keys[at++].Pose;
            return true;
        }

        private static JsonObject IndexRow(int depth, int mask, int flags, string field)
        {
            var row = new JsonObject();
            row.Set(field, Math.Min(depth, mask) | flags);
            if (depth >= mask) row.Set("extended_index", depth);
            return row;
        }

        private static JsonObject AddRow(int depth, Pose pose, Pose original)
        {
            int flags = (pose.Sprite ? 0x8000 : 0) | (pose.Additive ? 0x4000 : 0);
            if (pose.Name != null) flags |= 0x1000;
            int preload = original == null ? 0 : original.Preload;
            int rate = original == null ? 65536 : original.Rate;
            if (preload != 0) flags |= 0x2000;
            if (rate != 65536) flags |= 0x800;
            var row = IndexRow(depth, 0x7ff, flags, "index_and_flags");
            row.Set("resource_index_code", Math.Min(255, pose.Resource));
            if (pose.Resource >= 255) row.Set("extended_resource_index", pose.Resource);
            if (preload != 0) row.Set("preload_frame", preload);
            if (pose.Name != null) row.Set("name", pose.Name);
            if (rate != 65536) row.Set("time_scale_fixed_16_16", rate);
            return row;
        }

        private static JsonObject MoveRow(int depth, Pose pose, Pose original, JsonObject raw, bool added)
        {
            int x = Quantize(pose.Matrix[4], 20), y = Quantize(pose.Matrix[5], 20);
            int flags = 0x3000;
            if (x < Int16.MinValue || x > Int16.MaxValue || y < Int16.MinValue || y > Int16.MaxValue) flags |= 0x800;
            if (raw != null && (raw.Int("index_and_flags") & 0x400) != 0) flags |= 0x400;
            if (original != null && original.Source != null && (added || raw != null && (raw.Int("index_and_flags") & 0x8000) != 0)) flags |= 0x8000;
            var row = IndexRow(depth, 0x3ff, flags, "index_and_flags");
            for (int i = 0; i < 4; i++) row.Set(MatrixNames[i] + "_fixed_16_16", Quantize(pose.Matrix[i], 65536));
            row.Set("x_twips", x);
            row.Set("y_twips", y);
            for (int i = 0; i < Colors.Length; i++) row.Set("color_" + Colors[i], pose.Color[i]);
            if ((flags & 0x400) != 0) row.Set("sprite_frame", raw.Int("sprite_frame"));
            if ((flags & 0x8000) != 0)
                for (int i = 0; i < Rectangle.Length; i++) row.Set(Rectangle[i], original.Source[i]);
            return row;
        }

        internal static int Quantize(double value, int factor)
        {
            return checked((int)Math.Round(value * factor, MidpointRounding.AwayFromZero));
        }

        private static JsonObject RemoveEvent(JsonObject frame, string field, int bit, int depth, string id, int mask)
        {
            var rows = frame.Get(field) as List<object>;
            if (rows == null) return null;
            JsonObject match = null;
            for (int i = rows.Count - 1; i >= 0; i--)
            {
                JsonObject row = (JsonObject)rows[i];
                if (Depth(row, id, mask) != depth) continue;
                if (match == null) match = row;
                rows.RemoveAt(i);
            }
            if (match != null && rows.Count == 0)
            {
                frame.RemoveField(field);
                frame.Set("flags", frame.Int("flags") & ~bit);
            }
            return match;
        }

        private static void AddEvent(JsonObject frame, string field, int bit, JsonObject row)
        {
            var rows = frame.Get(field) as List<object>;
            if (rows == null)
            {
                frame.Set(field, rows = new List<object>());
                frame.Set("flags", frame.Int("flags") | bit);
            }
            rows.Add(row);
        }

        internal void EditLabels(Dictionary<int, string> edited)
        {
            for (int index = 0; index < Frames.Count; index++)
            {
                JsonObject frame = Frames[index];
                string label;
                if (edited.TryGetValue(index, out label))
                {
                    frame.Set("label", label);
                    frame.Set("flags", frame.Int("flags") | 8);
                }
                else if (frame.Get("label") != null)
                {
                    frame.RemoveField("label");
                    frame.Set("flags", frame.Int("flags") & ~8);
                }
            }
        }
    }
}
