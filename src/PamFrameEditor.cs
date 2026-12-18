using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using RtonTool;

namespace AssetEditor
{
    internal sealed class PamFrameEditor : Form
    {
        private readonly JsonObject animation;
        private readonly JsonObject[] images, sprites;
        private readonly PamTimeline[] timelines;
        private readonly Bitmap[] media;
        private readonly ComboBox clip = new ComboBox { Width = 240, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly NumericUpDown frame = new NumericUpDown { Width = 70, Minimum = 1, Maximum = 1, Value = 1 };
        private readonly TextBox label = new TextBox { Width = 130 };
        private readonly PictureBox stage = new PictureBox { Dock = DockStyle.Fill, BackColor = Color.FromArgb(232, 237, 244) };
        private readonly DataGridView grid = new DataGridView { Dock = DockStyle.Fill, AllowUserToAddRows = false,
            AllowUserToDeleteRows = false, AllowUserToOrderColumns = false, RowHeadersVisible = false };
        private readonly Timer player = new Timer();
        private readonly Button play = new Button { Text = "播放", AutoSize = true };
        private readonly Button apply = new Button { Text = "应用关键帧", AutoSize = true };
        private readonly Label total = new Label { AutoSize = true, Padding = new Padding(0, 4, 8, 0) };
        private bool resetting;
        internal byte[] Result { get; private set; }

        internal PamFrameEditor(JsonObject document, Dictionary<string, byte[]> textures)
        {
            animation = document;
            images = document.Array("images").Cast<JsonObject>().ToArray();
            sprites = document.Array("sprites").Cast<JsonObject>().ToArray();
            var options = sprites.ToList();
            var main = document.Get("main_sprite") as JsonObject;
            if (main != null) options.Add(main);
            if (options.Count == 0) throw new InvalidDataException("PAM 文件没有可编辑的时间轴。");
            timelines = options.Select(sprite => new PamTimeline(sprite)).ToArray();
            media = new Bitmap[images.Length];
            for (int i = 0; i < images.Length; i++)
            {
                string id = images[i].Text("name", "").Split('|').Last();
                byte[] bytes;
                if (!textures.TryGetValue(id, out bytes)) continue;
                using (var input = new MemoryStream(bytes, false))
                using (var bitmap = new Bitmap(input)) media[i] = new Bitmap(bitmap);
            }
            Font = new Font("Microsoft YaHei UI", 9);
            Text = "PAM 关键帧";
            ClientSize = new Size(980, 620);
            MinimumSize = new Size(760, 560);
            StartPosition = FormStartPosition.CenterParent;
            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(6), AutoSize = true };
            var confirm = new Button { Text = "返回 PAM", AutoSize = true };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            bar.Controls.AddRange(new Control[] { clip, frame, total, play, new Label { Text = "帧标签", AutoSize = true, Padding = new Padding(6,4,0,0) }, label, apply, confirm, cancel });
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Height = 560, SplitterDistance = 320 };
            split.Panel1.Controls.Add(stage);
            split.Panel2.Controls.Add(grid);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(split, 0, 1);
            Controls.Add(layout);
            CancelButton = cancel;
            foreach (string title in new[] { "层", "符号", "X", "Y", "A", "B", "C", "D", "红", "绿", "蓝", "Alpha" })
                grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, Width = title == "符号" ? 200 : 60,
                    ReadOnly = title == "层" || title == "符号", SortMode = DataGridViewColumnSortMode.NotSortable });
            for (int i = 0; i < sprites.Length; i++) clip.Items.Add(i + " · " + sprites[i].Text("name", ""));
            if (main != null) clip.Items.Add("主时间轴");
            clip.SelectedIndexChanged += delegate { Stop(); SetClip(); };
            frame.ValueChanged += delegate { if (!resetting) ShowFrame(); };
            stage.Paint += PaintFrame;
            stage.Resize += delegate { stage.Invalidate(); };
            apply.Click += delegate { Apply(); };
            confirm.Click += delegate
            {
                if (!Apply()) return;
                try { Result = Pam.Export(Pam.Import(JsonText.Render(animation))); DialogResult = DialogResult.OK; Close(); }
                catch (Exception error) { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            play.Click += delegate { if (player.Enabled) Stop(); else { play.Text = "暂停"; player.Start(); } };
            player.Tick += delegate { frame.Value = frame.Value < frame.Maximum ? frame.Value + 1 : 1; };
            clip.SelectedIndex = clip.Items.Count - 1;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                player.Dispose();
                foreach (Bitmap bitmap in media) if (bitmap != null) bitmap.Dispose();
            }
            base.Dispose(disposing);
        }

        private void SetClip()
        {
            resetting = true;
            int count = timelines[clip.SelectedIndex].Frames.Count;
            frame.Maximum = Math.Max(count, 1);
            frame.Value = 1;
            total.Text = "/ " + count;
            play.Enabled = count > 1;
            player.Interval = Math.Max(8, 1000 / Math.Max(1, animation.Int("fps")));
            resetting = false;
            ShowFrame();
        }

        private void Stop() { player.Stop(); play.Text = "播放"; }

        private void ShowFrame()
        {
            int current = (int)frame.Value - 1;
            PamTimeline selected = timelines[clip.SelectedIndex];
            grid.Rows.Clear();
            string value;
            label.Text = selected.Labels.TryGetValue(current, out value) ? value : "";
            apply.Enabled = selected.Frames.Count != 0;
            foreach (var layer in selected.Layers.Reverse())
            {
                PamTimeline.Pose pose = At(layer.Value, current);
                if (pose == null) continue;
                JsonObject[] library = pose.Sprite ? sprites : images;
                string name = pose.Resource < library.Length ? library[pose.Resource].Text("name", "") : "";
                double[] m = pose.Matrix;
                int[] c = pose.Color;
                grid.Rows.Add(layer.Key, name, m[4], m[5], m[0], m[1], m[2], m[3], c[0], c[1], c[2], c[3]);
            }
            stage.Invalidate();
        }

        private bool Apply()
        {
            Stop();
            grid.EndEdit();
            int frameIndex = (int)frame.Value - 1, clipIndex = clip.SelectedIndex;
            PamTimeline selected = timelines[clipIndex];
            if (selected.Frames.Count == 0) return true;
            try
            {
                var pending = new List<KeyValuePair<int, List<PamTimeline.Keyframe>>>();
                foreach (DataGridViewRow row in grid.Rows)
                {
                    int layer = (int)row.Cells[0].Value;
                    List<PamTimeline.Keyframe> keys = selected.Layers[layer];
                    PamTimeline.Pose original = At(keys, frameIndex);
                    PamTimeline.Pose updated = original.Copy();
                    updated.Matrix = new[] { Cell(row, 4), Cell(row, 5), Cell(row, 6), Cell(row, 7), Cell(row, 2), Cell(row, 3) };
                    for (int i = 0; i < 6; i++) PamTimeline.Quantize(updated.Matrix[i], i < 4 ? 65536 : 20);
                    updated.Color = Enumerable.Range(8, 4).Select(index => ColorCell(row, index)).ToArray();
                    if (PamTimeline.SameVisual(original, updated)) continue;
                    var edited = keys.Where(key => key.Index != frameIndex).Concat(new[] { new PamTimeline.Keyframe(frameIndex, updated) })
                        .OrderBy(key => key.Index).ToList();
                    pending.Add(new KeyValuePair<int, List<PamTimeline.Keyframe>>(layer, edited));
                }
                foreach (var edit in pending) selected.EditLayer(edit.Key, edit.Value);
                var labels = new Dictionary<int, string>(selected.Labels);
                if (label.Text.Length > 0) labels[frameIndex] = label.Text;
                else if (labels.ContainsKey(frameIndex) && labels[frameIndex].Length > 0) labels.Remove(frameIndex);
                selected.EditLabels(labels);
                JsonObject sprite = clipIndex < sprites.Length ? sprites[clipIndex] : (JsonObject)animation.Get("main_sprite");
                timelines[clipIndex] = new PamTimeline(sprite);
                ShowFrame();
                return true;
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        private static double Cell(DataGridViewRow row, int index)
        {
            string token = Convert.ToString(row.Cells[index].Value, CultureInfo.CurrentCulture);
            double value;
            if (!Double.TryParse(token, NumberStyles.Float, CultureInfo.CurrentCulture, out value) || Double.IsInfinity(value) || Double.IsNaN(value))
                throw new InvalidDataException("关键帧字段须为有限数字。" + row.Cells[index].OwningColumn.HeaderText);
            return value;
        }

        private static int ColorCell(DataGridViewRow row, int index)
        {
            double value = Cell(row, index);
            if (value < 0 || value > 255 || value != Math.Truncate(value)) throw new InvalidDataException("颜色须为 0 至 255 的整数。");
            return (int)value;
        }

        private static PamTimeline.Pose At(List<PamTimeline.Keyframe> keys, int frameIndex)
        {
            int left = 0, right = keys.Count;
            while (left < right)
            {
                int middle = (left + right) / 2;
                if (keys[middle].Index <= frameIndex) left = middle + 1;
                else right = middle;
            }
            return left == 0 ? null : keys[left - 1].Pose;
        }

        private void PaintFrame(object sender, PaintEventArgs args)
        {
            if (clip.SelectedIndex < 0) return;
            Graphics g = args.Graphics;
            float width = Math.Max(1, animation.Int("width_twips") / 20f), height = Math.Max(1, animation.Int("height_twips") / 20f);
            float zoom = Math.Min(6, Math.Min(Math.Max(1, stage.Width - 30) / width, Math.Max(1, stage.Height - 30) / height));
            g.TranslateTransform((stage.Width - width * zoom) / 2, (stage.Height - height * zoom) / 2);
            g.ScaleTransform(zoom, zoom);
            if (clip.SelectedIndex < sprites.Length) g.TranslateTransform(width / 2, height / 2);
            else g.TranslateTransform(-animation.Int("x_twips") / 20f, -animation.Int("y_twips") / 20f);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            int budget = 6000;
            Draw(g, clip.SelectedIndex, (int)frame.Value - 1, 0, new[] { 255, 255, 255, 255 }, ref budget);
        }

        private void Draw(Graphics g, int sprite, int index, int level, int[] parentColor, ref int budget)
        {
            if (sprite < 0 || sprite >= timelines.Length || level > 24 || budget <= 0) return;
            foreach (var layer in timelines[sprite].Layers)
            {
                if (--budget < 0) return;
                PamTimeline.Pose pose = At(layer.Value, index);
                if (pose == null) continue;
                var tint = parentColor.Select((value, channel) => (value * pose.Color[channel] + 127) / 255).ToArray();
                if (tint[3] == 0) continue;
                GraphicsState state = g.Save();
                try
                {
                    if (!Transform(g, pose.Matrix)) continue;
                    if (pose.Sprite && pose.Resource < sprites.Length)
                    {
                        int count = timelines[pose.Resource].Frames.Count;
                        long time = pose.SpriteFrame >= 0 ? pose.SpriteFrame : pose.Preload + ((long)(index - pose.Start) * pose.Rate >> 16);
                        if (count > 0) Draw(g, pose.Resource, (int)((time % count + count) % count), level + 1, tint, ref budget);
                    }
                    else if (!pose.Sprite && pose.Resource < images.Length)
                        DrawImage(g, pose, tint);
                }
                finally { g.Restore(state); }
            }
        }

        private void DrawImage(Graphics g, PamTimeline.Pose pose, int[] tint)
        {
            Bitmap bitmap = media[pose.Resource];
            JsonObject info = images[pose.Resource];
            int width = Math.Max(1, info.Int("width")), height = Math.Max(1, info.Int("height"));
            if (!Transform(g, PamTimeline.ReadMatrix(info, true))) return;
            if (pose.Source != null && pose.Source[2] > 0 && pose.Source[3] > 0)
                g.SetClip(new RectangleF(pose.Source[0] / 20f, pose.Source[1] / 20f, pose.Source[2] / 20f, pose.Source[3] / 20f), CombineMode.Intersect);
            if (bitmap == null)
            {
                g.DrawRectangle(Pens.SlateGray, 0, 0, width, height);
                return;
            }
            using (var attributes = new ImageAttributes())
            {
                var colors = new ColorMatrix { Matrix00 = tint[0] / 255f, Matrix11 = tint[1] / 255f,
                    Matrix22 = tint[2] / 255f, Matrix33 = tint[3] / 255f };
                attributes.SetColorMatrix(colors);
                g.DrawImage(bitmap, new Rectangle(0, 0, width, height), 0, 0, bitmap.Width, bitmap.Height, GraphicsUnit.Pixel, attributes);
            }
        }

        private static bool Transform(Graphics graphics, double[] m)
        {
            if (Math.Abs(m[0] * m[3] - m[1] * m[2]) < 0.00000000001) return false;
            using (var matrix = new Matrix((float)m[0], (float)m[1], (float)m[2], (float)m[3], (float)m[4], (float)m[5]))
                graphics.MultiplyTransform(matrix);
            return true;
        }
    }
}
