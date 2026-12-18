using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using RtonTool;

[assembly: System.Reflection.AssemblyTitle("PvZ2 资源修改器")]
[assembly: System.Reflection.AssemblyDescription("PvZ2 国际版资源与存档修改器")]
[assembly: System.Reflection.AssemblyVersion("3.1.0.0")]

namespace AssetEditor
{
    internal sealed class MainForm : Form
    {
        private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly Label status = LabelText("选择一个资源文件。");
        private readonly ListView media = new ListView {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false
        };
        private readonly Label bankInfo = LabelText("打开 BNK 后可按媒体 ID 导出或替换内嵌音频。");
        private readonly Label textureInfo = LabelText("打开 PTX 后，填写原纹理的宽、高和格式。");
        private readonly PictureBox preview = new PictureBox {
            Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(231, 237, 244)
        };
        private readonly NumericUpDown width = Number(512, 1, 8192);
        private readonly NumericUpDown height = Number(512, 1, 8192);
        private readonly NumericUpDown pitch = Number(0, 0, 4000000);
        private readonly NumericUpDown scale = Number(100, 0, 1000000);
        private readonly ComboBox format = new ComboBox { Width = 151, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly RichTextBox document = new RichTextBox {
            Dock = DockStyle.Fill, WordWrap = false, DetectUrls = false, AcceptsTab = true,
            Font = new Font("Consolas", 10), BackColor = Color.White, HideSelection = false
        };
        private readonly Label pamInfo = LabelText("支持 PAM v6。坐标字段以 1/20 像素为单位。");
        private readonly RtonConvertPanel rton = new RtonConvertPanel();
        private readonly Label obbInput = LabelText("源包  尚未选择");
        private readonly Label obbProject = LabelText("解包工程  尚未选择");
        private readonly ComboBox alpha = new ComboBox { Width = 125, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Button extractWem;
        private readonly Button replaceWem;
        private readonly Button unpackObb;
        private readonly Button packObb;
        private readonly Button showObbProject;
        private readonly int[] formats = { 0, 147, 160, 161, 162 };
        private string bankPath, texturePath, pamPath, obbPath, projectPath;
        private Bnk bank;
        private bool working;

        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args.Length == 1 ? args[0] : null));
        }

        internal MainForm(string initialFile = null)
        {
            Text = "PvZ2 资源修改器";
            Font = new Font("Microsoft YaHei UI", 10);
            ClientSize = new Size(960, 655);
            MinimumSize = new Size(760, 530);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            AllowDrop = true;

            var layout = Panel(3);
            layout.Padding = new Padding(20, 10, 20, 10);
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 51));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            var title = LabelText("PvZ2 资源修改器");
            title.Font = new Font(Font.FontFamily, 21, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(25, 51, 82);
            layout.Controls.Add(title, 0, 0);
            layout.Controls.Add(tabs, 0, 1);
            layout.Controls.Add(status, 0, 2);
            Controls.Add(layout);

            extractWem = ActionButton("导出 WEM", ExtractSelected);
            replaceWem = ActionButton("替换 WEM", ReplaceSelected);
            unpackObb = ActionButton("解包", UnpackObb);
            packObb = ActionButton("重新封包", PackObb);
            showObbProject = ActionButton("在资源管理器中打开", ShowObbProject);
            AddBankTab();
            AddTextureTab();
            AddPamTab();
            AddTab("RTON 互转", rton);
            AddObbTab();
            tabs.Selecting += delegate(object sender, TabControlCancelEventArgs args) { if (rton.IsRunning) args.Cancel = true; };
            tabs.SelectedIndexChanged += delegate
            {
                bool showStatus = tabs.SelectedIndex != 3;
                status.Visible = showStatus;
                layout.RowStyles[2].Height = showStatus ? 32 : 0;
            };
            DragEnter += delegate(object sender, DragEventArgs args) {
                if (!working && !rton.IsRunning && args.Data.GetDataPresent(DataFormats.FileDrop))
                    args.Effect = DragDropEffects.Copy;
            };
            DragDrop += async delegate(object sender, DragEventArgs args) {
                var paths = args.Data.GetData(DataFormats.FileDrop) as string[];
                if (!working && !rton.IsRunning && paths != null && paths.Length == 1)
                    await OpenAsset(paths[0]);
            };
            Shown += async delegate {
                if (!String.IsNullOrEmpty(initialFile))
                    await OpenAsset(initialFile);
            };
            FormClosing += delegate(object sender, FormClosingEventArgs args)
            {
                if (working) args.Cancel = true;
                else if (rton.IsRunning)
                {
                    args.Cancel = true;
                    rton.CancelThenClose();
                }
            };
            FormClosed += delegate { if (preview.Image != null) preview.Image.Dispose(); };
        }

        private void AddBankTab()
        {
            var pane = Panel(3);
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            pane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pane.Controls.Add(Toolbar(ActionButton("打开 BNK", ChooseBank), extractWem, replaceWem), 0, 0);
            pane.Controls.Add(bankInfo, 0, 1);
            media.Columns.Add("媒体 ID", 180);
            media.Columns.Add("DATA 内偏移", 170);
            media.Columns.Add("大小", 140);
            media.SelectedIndexChanged += delegate { UpdateBankButtons(); };
            pane.Controls.Add(media, 0, 2);
            AddTab("BNK 声音库", pane);
            UpdateBankButtons();
        }

        private void AddTextureTab()
        {
            format.Items.AddRange(new object[] { "0 · RGBA8888", "147 · ETC1 + alpha",
                "160 · ASTC 4×4", "161 · ASTC 5×5", "162 · ASTC 6×6" });
            format.SelectedIndex = 0;
            alpha.Items.AddRange(new object[] { "自动识别", "国际版 A8", "中文版调色板" });
            alpha.SelectedIndex = 0;
            alpha.Enabled = false;
            format.SelectedIndexChanged += delegate { alpha.Enabled = format.SelectedIndex == 1; };
            var pane = Panel(5);
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 65));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            pane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pane.Controls.Add(Toolbar(ActionButton("打开 PTX", ChooseTexture), ActionButton("读取元数据", ChooseMetadata),
                ActionButton("预览", PreviewTexture), ActionButton("导出 PNG", ExportPng),
                ActionButton("用 PNG 替换", ReplacePng)), 0, 0);
            pane.Controls.Add(Toolbar(ActionButton("PNG 转 PTX", ChoosePngToPtx), ActionButton("从图集还原切图", SplitAtlas),
                ActionButton("用切图合成 PTX", MergeAtlas)), 0, 1);
            pane.Controls.Add(Toolbar(FieldLabel("宽"), width, FieldLabel("高"), height, FieldLabel("格式"), format,
                FieldLabel("Alpha"), alpha, FieldLabel("行距（0 自动）"), pitch, FieldLabel("Scale"), scale), 0, 2);
            pane.Controls.Add(textureInfo, 0, 3);
            pane.Controls.Add(preview, 0, 4);
            AddTab("PTX 纹理", pane);
        }

        private void AddPamTab()
        {
            var pane = Panel(4);
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            pane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pane.Controls.Add(Toolbar(ActionButton("打开 PAM", ChoosePam), ActionButton("打开 JSON", ChoosePamJson),
                ActionButton("导出 JSON", ExportPamJson), ActionButton("保存为 PAM", SavePam)), 0, 0);
            pane.Controls.Add(Toolbar(ActionButton("导出 XFL 工程", ExportXfl), ActionButton("导入 XFL 工程", ChooseXfl),
                ActionButton("编辑关键帧", EditPamFrames)), 0, 1);
            pane.Controls.Add(pamInfo, 0, 2);
            pane.Controls.Add(document, 0, 3);
            AddTab("PAM 时间轴", pane);
        }

        private void AddObbTab()
        {
            var pane = Panel(6);
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
            pane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pane.Controls.Add(Toolbar(ActionButton("选择 OBB / RSB", ChooseObb), unpackObb), 0, 0);
            pane.Controls.Add(obbInput, 0, 1);
            pane.Controls.Add(Toolbar(ActionButton("选择解包工程", ChooseObbProject), packObb, showObbProject), 0, 2);
            pane.Controls.Add(obbProject, 0, 3);
            pane.Controls.Add(LabelText("支持国际版 RSB v4。保存工程资源后，重新封包会同步文件索引、RESOURCES.RTON 和 NEWTON。\n保留 .rsb-index。新增的 PTX 需要同名 .ptx.json。"), 0, 4);
            AddTab("OBB / RSB 封包", pane);
            UpdateObbButtons();
        }

        private async Task OpenAsset(string path)
        {
            if (Directory.Exists(path))
            {
                if (IsObbProject(path)) SetObbProject(path);
                else if (File.Exists(Path.Combine(path, "DOMDocument.xml"))) await OpenXfl(path);
                else SetRtonInput(path);
                return;
            }
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".bnk": await OpenBank(path); break;
                case ".ptx": await OpenTexture(path); break;
                case ".pam": await OpenPam(path, false); break;
                case ".xfl": await OpenXfl(path); break;
                case ".xml":
                    if (Path.GetFileName(path).Equals("DOMDocument.xml", StringComparison.OrdinalIgnoreCase)) await OpenXfl(path);
                    else status.Text = "请选择 XFL 工程中的 DOMDocument.xml。";
                    break;
                case ".png": tabs.SelectedIndex = 1; await ConvertPngToPtx(path); break;
                case ".rton": case ".dat": SetRtonInput(path); break;
                case ".json":
                    if (tabs.SelectedIndex != 3 && (path.EndsWith(".pam.json", StringComparison.OrdinalIgnoreCase) || tabs.SelectedIndex == 2))
                        await OpenPam(path, true);
                    else SetRtonInput(path);
                    break;
                case ".obb": case ".rsb": SetObb(path); break;
                default: status.Text = "请选择 BNK、PTX、PNG、PAM、XFL、OBB、RSB、RTON、DAT 或 JSON。"; break;
            }
        }

        private async Task ChooseBank()
        {
            string path = OpenDialog("Wwise 声音库 (*.bnk)|*.bnk");
            if (path != null) await OpenBank(path);
        }

        private async Task OpenBank(string path)
        {
            tabs.SelectedIndex = 0;
            await Run("正在读取声音库…", () => new Bnk(File.ReadAllBytes(path)), loaded => SetBank(path, loaded));
        }

        private void SetBank(string path, Bnk loaded)
        {
            bank = loaded;
            bankPath = path;
            media.BeginUpdate();
            try
            {
                media.Items.Clear();
                foreach (Bnk.Media entry in bank.Entries)
                    media.Items.Add(new ListViewItem(new[] {
                        entry.Id.ToString(), String.Format("0x{0:X}", entry.Offset), entry.Length.ToString("N0") + " 字节"
                    }) { Tag = entry });
            }
            finally { media.EndUpdate(); }
            bankInfo.Text = String.Format("{0}  |  Wwise v{1}  |  ID {2}  |  {3} 项媒体  |  {4}",
                Path.GetFileName(path), bank.Version, bank.Id, bank.Entries.Count, String.Join(" / ", bank.Sections));
            status.Text = "已读取声音库。";
            UpdateBankButtons();
        }

        private void UpdateBankButtons()
        {
            extractWem.Enabled = media.SelectedItems.Count == 1;
            replaceWem.Enabled = extractWem.Enabled && bank != null && bank.CanReplace;
        }

        private async Task ExtractSelected()
        {
            var entry = media.SelectedItems[0].Tag as Bnk.Media;
            string target = SaveDialog("Wwise 媒体 (*.wem)|*.wem", Near(bankPath, entry.Id.ToString() + ".wem"));
            if (target != null)
                await Save("正在导出 WEM…", target, () => bank.Extract(entry));
        }

        private async Task ReplaceSelected()
        {
            var entry = media.SelectedItems[0].Tag as Bnk.Media;
            string replacement = OpenDialog("Wwise 媒体 (*.wem)|*.wem");
            if (replacement == null) return;
            string target = SaveDialog("Wwise 声音库 (*.bnk)|*.bnk", Edited(bankPath, ".bnk"));
            if (target == null) return;
            await Run("正在替换媒体并写入 BNK…", () =>
            {
                byte[] result = bank.Replace(entry, File.ReadAllBytes(replacement));
                var updated = new Bnk(result);
                WriteNew(target, result);
                return updated;
            }, updated =>
            {
                SetBank(target, updated);
                status.Text = "已保存 " + target;
            });
        }

        private async Task ChooseTexture()
        {
            string path = OpenDialog("PopCap 纹理 (*.ptx)|*.ptx");
            if (path != null) await OpenTexture(path);
        }

        private async Task OpenTexture(string path)
        {
            tabs.SelectedIndex = 1;
            await Run("正在读取纹理位置…", () =>
            {
                string sidecar = path + ".json";
                if (!File.Exists(path)) throw new FileNotFoundException("找不到 PTX 文件。");
                return File.Exists(sidecar) ? Ptx.ReadMetadata(sidecar) : null;
            }, metadata =>
            {
                texturePath = path;
                SetPreview(null);
                alpha.SelectedIndex = 0;
                if (metadata != null) SetMetadata(metadata);
                textureInfo.Text = Path.GetFileName(path);
                status.Text = metadata == null ? "请按 RSB 纹理记录填写元数据。" : "已读取纹理与配套元数据。";
            });
        }

        private async Task ChooseMetadata()
        {
            string source = OpenDialog("PTX 元数据 (*.json)|*.json");
            if (source == null) return;
            await Run("正在读取纹理元数据…", () => Ptx.ReadMetadata(source), value =>
            {
                SetMetadata(value);
                status.Text = "已读取纹理元数据。";
            });
        }

        private void SetMetadata(Ptx data)
        {
            if (data.Pitch > pitch.Maximum || data.Scale > scale.Maximum)
                throw new InvalidDataException("PTX 元数据的行距或 scale 超出范围。");
            width.Value = data.Width;
            height.Value = data.Height;
            format.SelectedIndex = Array.IndexOf(formats, data.Format);
            alpha.SelectedIndex = data.AlphaLayout == "a8" ? 1 : data.AlphaLayout == "palette" ? 2 : 0;
            pitch.Value = data.Pitch;
            scale.Value = data.Scale;
        }

        private Ptx TextureSettings()
        {
            if (texturePath == null)
                throw new InvalidOperationException("请先打开 PTX。");
            return TextureSettings((int)width.Value, (int)height.Value);
        }

        private Ptx TextureSettings(int textureWidth, int textureHeight)
        {
            string layout = alpha.SelectedIndex == 1 ? "a8" : alpha.SelectedIndex == 2 ? "palette" : null;
            return new Ptx(textureWidth, textureHeight, formats[format.SelectedIndex], (int)pitch.Value, (int)scale.Value, layout);
        }

        private async Task PreviewTexture()
        {
            Ptx codec = TextureSettings();
            await Run("正在解码纹理…", () => codec.WritePng(codec.Decode(File.ReadAllBytes(texturePath))), png =>
            {
                using (var stream = new MemoryStream(png, false))
                using (var image = new Bitmap(stream))
                    SetPreview(new Bitmap(image));
                status.Text = String.Format("纹理预览  {0} × {1}  |  格式 {2}", codec.Width, codec.Height, codec.Format);
            });
        }

        private void SetPreview(Image image)
        {
            var previous = preview.Image;
            preview.Image = image;
            if (previous != null) previous.Dispose();
        }

        private async Task ExportPng()
        {
            Ptx codec = TextureSettings();
            string target = SaveDialog("PNG 图片 (*.png)|*.png", Path.ChangeExtension(texturePath, ".png"));
            if (target != null)
                await Save("正在导出 PNG…", target, () => codec.WritePng(codec.Decode(File.ReadAllBytes(texturePath))));
        }

        private async Task ReplacePng()
        {
            Ptx codec = TextureSettings();
            string source = OpenDialog("PNG 图片 (*.png)|*.png");
            if (source == null) return;
            string target = SaveDialog("PopCap 纹理 (*.ptx)|*.ptx", Edited(texturePath, ".ptx"));
            if (target == null) return;
            await Run("正在编码和保存 PTX…", () =>
            {
                byte[] original = File.ReadAllBytes(texturePath);
                byte[] result = codec.Replace(original, File.ReadAllBytes(source));
                var metadata = target + ".json";
                WriteTexture(target, result, metadata, codec.Metadata(result));
                return codec.AdditionalBytes(result) != codec.AdditionalBytes(original);
            }, changed =>
            {
                texturePath = target;
                textureInfo.Text = Path.GetFileName(target);
                SetPreview(null);
                status.Text = changed ? "已保存 PTX 和元数据。重新封包时请更新 RSB 的 alpha 附加字节数。"
                    : "已保存 PTX 和配套元数据。";
            });
        }

        private async Task ChoosePngToPtx()
        {
            string source = OpenDialog("PNG 图片 (*.png)|*.png");
            if (source != null) await ConvertPngToPtx(source);
        }

        private async Task ConvertPngToPtx(string source)
        {
            string target = SaveDialog("PopCap 纹理 (*.ptx)|*.ptx", Path.ChangeExtension(source, ".ptx"));
            if (target == null) return;
            int code = formats[format.SelectedIndex], rowPitch = (int)pitch.Value, currentScale = (int)scale.Value;
            string layout = code == 147 ? (alpha.SelectedIndex == 2 ? "palette" : "a8") : null;
            await Run("正在将 PNG 编码为 PTX…", () =>
            {
                byte[] png = File.ReadAllBytes(source);
                using (var stream = new MemoryStream(png, false))
                using (var bitmap = new Bitmap(stream))
                {
                    var codec = new Ptx(bitmap.Width, bitmap.Height, code, rowPitch, currentScale, layout);
                    byte[] data = codec.Encode(png);
                    WriteTexture(target, data, target + ".json", codec.Metadata(data));
                    return codec;
                }
            }, codec =>
            {
                texturePath = target;
                SetMetadata(codec);
                SetPreview(null);
                textureInfo.Text = Path.GetFileName(target);
                status.Text = "已保存 PTX 和配套元数据。";
            });
        }

        private async Task SplitAtlas()
        {
            Ptx codec = TextureSettings();
            string source = texturePath, manifest = null;
            if (Atlas.FindProject(source) == null)
            {
                manifest = OpenDialog("资源清单 (*.rton;*.json)|*.rton;*.json");
                if (manifest == null) return;
            }
            string target = NewFolder("选择切图输出的上级目录。", source, ".sprites");
            if (target == null) return;
            await Run("正在按资源清单裁切图集…", () => Atlas.Open(source, codec, manifest).Export(target),
                count => status.Text = String.Format("已导出 {0} 张切图和 atlas.json。{1}", count, target));
        }

        private async Task MergeAtlas()
        {
            Ptx codec = TextureSettings();
            string source = texturePath;
            string folder = FolderDialog("选择含 atlas.json 和 PNG 的切图文件夹。", Path.GetDirectoryName(source));
            if (folder == null) return;
            string output = SaveDialog("PopCap 纹理 (*.ptx)|*.ptx", Edited(source, ".ptx"));
            if (output == null) return;
            await Run("正在合成图集…", () =>
            {
                byte[] bytes = Atlas.Merge(codec, File.ReadAllBytes(source), folder);
                WriteTexture(output, bytes, output + ".json", codec.Metadata(bytes));
                return output;
            }, path => status.Text = "已合成 PTX 和元数据。" + path);
        }

        private async Task ChoosePam()
        {
            string path = OpenDialog("PopAnim (*.pam)|*.pam");
            if (path != null) await OpenPam(path, false);
        }

        private async Task ChoosePamJson()
        {
            string path = OpenDialog("PAM JSON (*.json)|*.json");
            if (path != null) await OpenPam(path, true);
        }

        private async Task OpenPam(string path, bool json)
        {
            tabs.SelectedIndex = 2;
            await Run("正在读取动画…", () =>
            {
                byte[] input = File.ReadAllBytes(path);
                if (!json) input = Pam.Export(input);
                else Pam.Import(input);
                return JsonText.Utf8.GetString(input).TrimStart('\ufeff');
            }, value =>
            {
                pamPath = path;
                document.Text = value;
                pamInfo.Text = Path.GetFileName(path) + "  |  PAM v6  |  坐标用 twips，帧标志控制可选字段";
                status.Text = "动画已载入。可编辑 JSON 后另存 PAM。";
            });
        }

        private async Task ExportPamJson()
        {
            if (String.IsNullOrWhiteSpace(document.Text)) throw new InvalidOperationException("请先打开 PAM 或输入动画 JSON。");
            string current = document.Text;
            string suggestion = pamPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? Edited(pamPath, ".json")
                : Path.ChangeExtension(pamPath, ".pam.json");
            string target = SaveDialog("PAM JSON (*.json)|*.json", suggestion);
            if (target != null)
                await Save("正在检查并导出 JSON…", target, () =>
                {
                    byte[] value = JsonText.Utf8.GetBytes(current);
                    Pam.Import(value);
                    return value;
                });
        }

        private async Task SavePam()
        {
            if (String.IsNullOrWhiteSpace(document.Text)) throw new InvalidOperationException("请先打开 PAM 或输入动画 JSON。");
            string current = document.Text;
            string target = SaveDialog("PopAnim (*.pam)|*.pam", Edited(pamPath, ".pam"));
            if (target != null)
                await Save("正在写入 PAM v6…", target, () => Pam.Import(JsonText.Utf8.GetBytes(current)));
        }

        private async Task ExportXfl()
        {
            if (String.IsNullOrWhiteSpace(document.Text) || pamPath == null) throw new InvalidOperationException("请先打开动画。");
            string source = pamPath, project = Atlas.FindProject(source) ?? projectPath;
            string output = NewFolder("选择 XFL 工程的上级目录。", source, ".xfl-project");
            if (output == null) return;
            byte[] json = JsonText.Utf8.GetBytes(document.Text);
            await Run("正在转换 XFL 并还原动画切图…", () => PamXfl.Export(json, source, project, output), result =>
            {
                status.Text = result.MissingImages == 0 ? "已导出 XFL 工程。" + result.Marker
                    : String.Format("已导出 XFL，{0}/{1} 张图片使用透明占位。{2}", result.MissingImages, result.ImageCount, result.Marker);
            });
        }

        private async Task EditPamFrames()
        {
            if (String.IsNullOrWhiteSpace(document.Text) || pamPath == null) throw new InvalidOperationException("请先打开动画。");
            string source = pamPath, project = Atlas.FindProject(source) ?? projectPath;
            byte[] json = JsonText.Utf8.GetBytes(document.Text);
            await Run("正在读取关键帧和图集…", () =>
            {
                var animation = JsonText.Parse(Pam.Export(Pam.Import(json)));
                var ids = animation.Array("images").Cast<JsonObject>().Select(image => image.Text("name", "").Split('|').Last());
                return Tuple.Create(animation, Atlas.AnimationMedia(source, project, ids));
            }, model =>
            {
                using (var editor = new PamFrameEditor(model.Item1, model.Item2))
                {
                    if (editor.ShowDialog(this) != DialogResult.OK) { status.Text = "已关闭关键帧编辑。"; return; }
                    document.Text = JsonText.Utf8.GetString(editor.Result);
                    status.Text = "关键帧已更新。可另存 PAM 或导出 XFL。";
                }
            });
        }

        private async Task ChooseXfl()
        {
            string path = OpenDialog("XFL 工程 (*.xfl;DOMDocument.xml)|*.xfl;DOMDocument.xml");
            if (path != null) await OpenXfl(path);
        }

        private async Task OpenXfl(string path)
        {
            tabs.SelectedIndex = 2;
            await Run("正在导入 XFL 时间轴…", () => Pam.Export(PamXfl.Import(path)), bytes =>
            {
                pamPath = Directory.Exists(path) ? Path.Combine(path, "DOMDocument.xml") : path;
                document.Text = JsonText.Utf8.GetString(bytes);
                pamInfo.Text = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)) + "  |  XFL 工程，PAM v6";
                status.Text = "已导入 XFL。可编辑关键帧或另存 PAM。";
            });
        }

        private void SetRtonInput(string path)
        {
            tabs.SelectedIndex = 3;
            rton.SetInput(path);
        }

        private Task ChooseObb()
        {
            string path = OpenDialog("PvZ2 国际版封包 (*.obb;*.rsb)|*.obb;*.rsb");
            if (path != null) SetObb(path);
            return Task.FromResult(0);
        }

        private void SetObb(string path)
        {
            tabs.SelectedIndex = 4;
            obbPath = path;
            obbInput.Text = "源包  " + path;
            status.Text = "已选择源包。";
            UpdateObbButtons();
        }

        private Task ChooseObbProject()
        {
            string folder = FolderDialog("选择由修改器解包生成的工程文件夹。", projectPath);
            if (folder != null) SetObbProject(folder);
            return Task.FromResult(0);
        }

        private static bool IsObbProject(string folder)
        {
            return File.Exists(Path.Combine(folder, ".rsb-index", "template.obb")) &&
                File.Exists(Path.Combine(folder, ".rsb-index", "sha256.bin")) && Directory.Exists(Path.Combine(folder, "groups"));
        }

        private void SetObbProject(string folder)
        {
            if (!IsObbProject(folder)) throw new InvalidDataException("文件夹缺少 .rsb-index 或 groups。请选择完整的解包工程。");
            tabs.SelectedIndex = 4;
            projectPath = folder;
            obbProject.Text = "解包工程  " + folder;
            status.Text = "已载入解包工程。";
            UpdateObbButtons();
        }

        private void UpdateObbButtons()
        {
            unpackObb.Enabled = obbPath != null;
            showObbProject.Enabled = packObb.Enabled = projectPath != null;
        }

        private async Task UnpackObb()
        {
            string source = obbPath;
            string parent = FolderDialog("选择解包工程的上级目录。官方大包请预留约 6 GB 可用空间。", Path.GetDirectoryName(source));
            if (parent == null) return;
            string basePath = Path.Combine(parent, Path.GetFileName(source) + ".unpacked");
            string target = basePath;
            for (int suffix = 2; Directory.Exists(target) || File.Exists(target); suffix++) target = basePath + "-" + suffix;
            var progress = new Progress<string>(value => { if (working) status.Text = value; });
            await Run("正在解包…", () => Obb.Unpack(source, target, progress), folder =>
            {
                SetObbProject(folder);
                status.Text = "解包完成。可以打开工程文件夹修改资源。";
            });
        }

        private async Task PackObb()
        {
            string root = projectPath;
            string original = Path.GetFileName(root);
            int suffix = original.LastIndexOf(".unpacked", StringComparison.OrdinalIgnoreCase);
            if (suffix >= 0) original = original.Substring(0, suffix);
            string extension = Path.GetExtension(original);
            if (!extension.Equals(".rsb", StringComparison.OrdinalIgnoreCase)) extension = ".obb";
            string suggestion = Path.Combine(Path.GetDirectoryName(root), Path.GetFileNameWithoutExtension(original) + ".edited" + extension);
            string filter = extension == ".rsb" ? "RSB 封包 (*.rsb)|*.rsb|Android OBB (*.obb)|*.obb"
                : "Android OBB (*.obb)|*.obb|RSB 封包 (*.rsb)|*.rsb";
            string target = SaveDialog(filter, suggestion);
            if (target == null) return;
            var progress = new Progress<string>(value => { if (working) status.Text = value; });
            await Run("正在重新封包…", () => Obb.Pack(root, target, progress), path => status.Text = "已保存 " + path);
        }

        private Task ShowObbProject()
        {
            Process.Start(new ProcessStartInfo(projectPath) { UseShellExecute = true });
            return Task.FromResult(0);
        }

        private async Task Save(string message, string target, Func<byte[]> producer)
        {
            await Run(message, () => { WriteNew(target, producer()); return target; },
                path => status.Text = "已保存 " + path);
        }

        private async Task Run<T>(string message, Func<T> work, Action<T> done)
        {
            working = true;
            tabs.Enabled = false;
            UseWaitCursor = true;
            status.Text = message;
            try { done(await Task.Run(work)); }
            catch (Exception error) { ShowError(error); }
            finally
            {
                working = false;
                tabs.Enabled = true;
                UseWaitCursor = false;
            }
        }

        private void ShowError(Exception error)
        {
            status.Text = "操作未完成。";
            MessageBox.Show(this, error.Message, "资源修改器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private Button ActionButton(string text, Func<Task> click)
        {
            var button = new Button { Text = text, AutoSize = true, Height = 32, Padding = new Padding(8, 0, 8, 0) };
            button.Click += async delegate
            {
                try { if (!working) await click(); }
                catch (Exception error) { ShowError(error); }
            };
            return button;
        }

        private string OpenDialog(string filter)
        {
            using (var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true })
                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
        }

        private string FolderDialog(string title, string start)
        {
            using (var dialog = new FolderBrowserDialog { Description = title, SelectedPath = start ?? "" })
                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
        }

        private string NewFolder(string title, string source, string extension)
        {
            string parent = FolderDialog(title, Path.GetDirectoryName(source));
            if (parent == null) return null;
            string stem = Path.Combine(parent, Path.GetFileNameWithoutExtension(source) + extension);
            string folder = stem;
            for (int index = 2; Directory.Exists(folder) || File.Exists(folder); index++) folder = stem + "-" + index;
            return folder;
        }

        private string SaveDialog(string filter, string suggestion)
        {
            using (var dialog = new SaveFileDialog { Filter = filter, AddExtension = true, OverwritePrompt = false })
            {
                if (!String.IsNullOrEmpty(suggestion))
                {
                    dialog.InitialDirectory = Path.GetDirectoryName(suggestion);
                    dialog.FileName = Path.GetFileName(suggestion);
                }
                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
            }
        }

        private static void WriteNew(string destination, byte[] bytes)
        {
            if (File.Exists(destination))
                throw new IOException("输出已存在。请选择另一个文件名。");
            string staged = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination)), Guid.NewGuid().ToString("N") + ".tmp");
            var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write);
            try
            {
                using (file)
                    file.Write(bytes, 0, bytes.Length);
                File.Move(staged, destination);
            }
            finally { File.Delete(staged); }
        }

        private static void WriteTexture(string destination, byte[] bytes, string sidecar, byte[] metadata)
        {
            if (File.Exists(sidecar) || File.Exists(destination))
                throw new IOException("PTX 或配套 JSON 已存在。请选择另一个文件名。");
            WriteNew(sidecar, metadata);
            try { WriteNew(destination, bytes); }
            catch { File.Delete(sidecar); throw; }
        }

        private static string Edited(string path, string extension)
        {
            return path == null ? "animation.edited" + extension : Near(path, Path.GetFileNameWithoutExtension(path) + ".edited" + extension);
        }

        private static string Near(string path, string file)
        {
            return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), file);
        }

        private void AddTab(string title, Control content)
        {
            var tab = new TabPage(title) { Padding = new Padding(12), BackColor = Color.White };
            tab.Controls.Add(content);
            tabs.TabPages.Add(tab);
        }

        private static TableLayoutPanel Panel(int rows)
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = rows, ColumnCount = 1 };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return panel;
        }

        private static Label LabelText(string text)
        {
            return new Label { Text = text, AutoEllipsis = true, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(52, 72, 96) };
        }

        private static Label FieldLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(6, 8, 0, 0) };
        }

        private static NumericUpDown Number(int value, int min, int max)
        {
            return new NumericUpDown { Width = 70, Minimum = min, Maximum = max, Value = value,
                Margin = new Padding(3, 5, 7, 0) };
        }

        private static FlowLayoutPanel Toolbar(params Control[] controls)
        {
            var row = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), WrapContents = true };
            row.Controls.AddRange(controls);
            return row;
        }
    }
}
