using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using RtonTool;

namespace AssetEditor
{
    internal sealed class RtonConvertPanel : UserControl
    {
        private static readonly Color Ink = Color.FromArgb(23, 35, 51);
        private static readonly Color Muted = Color.FromArgb(71, 85, 105);
        private static readonly Color Page = Color.FromArgb(245, 247, 251);
        private static readonly Color Accent = Color.FromArgb(0, 88, 172);
        private const int MessageLimit = 200;
        private const string BinaryFilter = "RTON 文件 (*.rton)|*.rton|RTON 存档 (*.dat)|*.dat";
        private const string InputBinaryFilter = "RTON 和 DAT 文件 (*.rton;*.dat)|*.rton;*.dat";
        private const string JsonFilter = "JSON 文件 (*.json)|*.json";

        private readonly TextBox input = Field("输入路径");
        private readonly TextBox output = Field("输出路径");
        private readonly RadioButton toJson = new RadioButton { Text = "RTON → JSON", AutoSize = true, Checked = true };
        private readonly RadioButton fromJson = new RadioButton { Text = "JSON → RTON", AutoSize = true };
        private readonly Button selectFile = ActionButton("选文件");
        private readonly Button selectFolder = ActionButton("选目录");
        private readonly Button selectOutput = ActionButton("浏览");
        private readonly Button start = ActionButton("开始转换", true);
        private readonly Button cancel = ActionButton("取消");
        private readonly ProgressBar bar = new ProgressBar { Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 4), AccessibleName = "处理进度" };
        private readonly Label status = TextLabel("等待选择文件或目录。", Muted);
        private readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
            WordWrap = false, BackColor = Color.White, ForeColor = Ink, Dock = DockStyle.Fill, Margin = new Padding(0), AccessibleName = "处理记录" };

        private string lastSuggestion = "";
        private CancellationTokenSource work;
        private bool closeWhenDone;
        private int messageCount;
        internal bool IsRunning { get { return work != null; } }

        internal RtonConvertPanel()
        {
            Dock = DockStyle.Fill;
            ForeColor = Ink;
            BackColor = Page;
            Controls.Add(BuildLayout());
            selectFile.Click += delegate { ChooseInputFile(); };
            selectFolder.Click += delegate { ChooseInputFolder(); };
            selectOutput.Click += delegate { ChooseOutput(); };
            start.Click += async delegate { await StartWork(); };
            cancel.Click += delegate { CancelWork(); };
            toJson.CheckedChanged += delegate { if (toJson.Checked) SuggestOutput(); };
            fromJson.CheckedChanged += delegate { if (fromJson.Checked) SuggestOutput(); };
            input.TextChanged += delegate { SuggestOutput(); start.Enabled = !IsRunning && input.Text.Trim().Length > 0; };
            input.KeyDown += StartOnEnter;
            output.KeyDown += StartOnEnter;
            SetBusy(false);
        }

        internal void SetInput(string path)
        {
            if (IsRunning) return;
            if (!Directory.Exists(path))
            {
                if (FileBatch.HasExtension(path, ".json")) fromJson.Checked = true;
                else if (FileBatch.HasExtension(path, ".rton") || FileBatch.HasExtension(path, ".dat")) toJson.Checked = true;
            }
            input.Text = path;
        }

        internal void CancelThenClose()
        {
            closeWhenDone = true;
            CancelWork();
        }

        private Control BuildLayout()
        {
            var shell = new TableLayoutPanel { ColumnCount = 1, RowCount = 7, Dock = DockStyle.Fill,
                Padding = new Padding(24, 12, 24, 12), Margin = new Padding(0) };
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 39, 26, 129, 43, 23, 26 })
                shell.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var title = TextLabel("RTON 工具", Ink);
            title.Font = new Font("Microsoft YaHei UI", 21, FontStyle.Bold);
            shell.Controls.Add(title, 0, 0);
            shell.Controls.Add(TextLabel("拖入 RTON、DAT、JSON 或目录。批量转换保留子目录。", Muted), 0, 1);

            var fields = new TableLayoutPanel { ColumnCount = 4, RowCount = 3, Dock = DockStyle.Fill, BackColor = Color.White,
                Padding = new Padding(17, 12, 17, 12), Margin = new Padding(0) };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 69));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 85));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 85));
            for (int i = 0; i < 3; i++) fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 3));
            fields.Controls.Add(TextLabel("操作", Ink), 0, 0);
            fields.Controls.Add(TextLabel("输入", Ink), 0, 1);
            fields.Controls.Add(TextLabel("输出", Ink), 0, 2);
            var mode = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0, 8, 0, 0), WrapContents = false };
            foreach (RadioButton choice in new[] { toJson, fromJson })
            {
                choice.Margin = new Padding(0, 0, 22, 0);
                mode.Controls.Add(choice);
            }
            fields.Controls.Add(mode, 1, 0);
            fields.SetColumnSpan(mode, 3);
            fields.Controls.Add(input, 1, 1);
            fields.Controls.Add(selectFile, 2, 1);
            fields.Controls.Add(selectFolder, 3, 1);
            fields.Controls.Add(output, 1, 2);
            fields.SetColumnSpan(output, 2);
            fields.Controls.Add(selectOutput, 3, 2);
            shell.Controls.Add(fields, 0, 2);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                Margin = new Padding(0), Padding = new Padding(0, 8, 0, 0), WrapContents = false };
            start.Width = 125;
            cancel.Width = 79;
            start.Margin = new Padding(0);
            cancel.Margin = new Padding(0, 0, 8, 0);
            actions.Controls.AddRange(new Control[] { start, cancel });
            shell.Controls.Add(actions, 0, 3);
            shell.Controls.Add(bar, 0, 4);
            shell.Controls.Add(status, 0, 5);
            shell.Controls.Add(log, 0, 6);
            return shell;
        }

        private static Label TextLabel(string value, Color color)
        {
            return new Label { Text = value, ForeColor = color, Dock = DockStyle.Fill,
                Margin = new Padding(0), TextAlign = ContentAlignment.MiddleLeft };
        }

        private static TextBox Field(string name)
        {
            return new TextBox { AccessibleName = name, Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 0, 8, 0), ForeColor = Ink, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        }

        private static Button ActionButton(string title, bool primary = false)
        {
            var button = new Button { Text = title, Height = 33, Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 0, 8, 0), FlatStyle = FlatStyle.Flat, BackColor = primary ? Accent : Color.White,
                ForeColor = primary ? Color.White : Ink, UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(189, 199, 214);
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(0, 72, 145) : Page;
            return button;
        }

        private void SuggestOutput()
        {
            if (output.Text.Length > 0 && output.Text != lastSuggestion) return;
            lastSuggestion = PlainRtonBatch.SuggestOutput(input.Text.Trim(), toJson.Checked);
            output.Text = lastSuggestion;
        }

        private void ChooseInputFile()
        {
            using (var dialog = new OpenFileDialog { Title = "选择转换文件", Filter = toJson.Checked ? InputBinaryFilter : JsonFilter, CheckFileExists = true })
                if (dialog.ShowDialog(this) == DialogResult.OK) input.Text = dialog.FileName;
        }

        private void ChooseInputFolder()
        {
            using (var dialog = new FolderBrowserDialog { Description = "选择包含 " + PlainRtonBatch.InputDescription(toJson.Checked) + " 文件的目录",
                SelectedPath = input.Text.Trim(), ShowNewFolderButton = false })
                if (dialog.ShowDialog(this) == DialogResult.OK) input.Text = dialog.SelectedPath;
        }

        private void ChooseOutput()
        {
            if (Directory.Exists(input.Text.Trim()))
            {
                using (var dialog = new FolderBrowserDialog { Description = "选择批量输出目录", SelectedPath = output.Text.Trim() })
                    if (dialog.ShowDialog(this) == DialogResult.OK) output.Text = dialog.SelectedPath;
                return;
            }
            string suggestion = output.Text.Trim();
            bool dat = !toJson.Checked && FileBatch.HasExtension(suggestion, ".dat");
            using (var dialog = new SaveFileDialog { Title = "选择输出文件", Filter = toJson.Checked ? JsonFilter : BinaryFilter,
                FilterIndex = dat ? 2 : 1, DefaultExt = toJson.Checked ? "json" : dat ? "dat" : "rton", AddExtension = true, OverwritePrompt = false })
            {
                if (Path.IsPathRooted(suggestion))
                {
                    dialog.InitialDirectory = Path.GetDirectoryName(suggestion);
                    dialog.FileName = Path.GetFileName(suggestion);
                }
                if (dialog.ShowDialog(this) == DialogResult.OK) output.Text = dialog.FileName;
            }
        }

        private async void StartOnEnter(object sender, KeyEventArgs args)
        {
            if (args.KeyCode != Keys.Enter || !start.Enabled) return;
            args.SuppressKeyPress = true;
            await StartWork();
        }

        private async Task StartWork()
        {
            if (IsRunning) return;
            string source = input.Text, destination = output.Text;
            bool decode = toJson.Checked;
            string type = PlainRtonBatch.InputDescription(decode);
            var cancellation = new CancellationTokenSource();
            work = cancellation;
            SetBusy(true);
            messageCount = 0;
            log.Clear();
            bar.Value = 0;
            status.Text = "正在查找 " + type + " 文件…";
            var progress = new Progress<BatchProgress>(ShowProgress);
            var messages = new Progress<string>(LogMessage);
            try
            {
                BatchProgress result = await Task.Run(() => PlainRtonBatch.Run(source, destination, decode, progress, messages, cancellation.Token));
                ShowProgress(result);
                if (result.Cancelled) status.Text = "已取消。 " + status.Text;
                else if (result.Total == 0) status.Text = "输入目录中没有 " + type + " 文件。";
                else status.Text = "转换完成。 " + status.Text;
                if (result.Written > 0) LogMessage("输出  " + Path.GetFullPath(destination.Trim()));
                if (messageCount > MessageLimit)
                    log.AppendText(String.Format("另有 {0} 条记录。{1}", messageCount - MessageLimit, Environment.NewLine));
            }
            catch (Exception error)
            {
                status.Text = "转换未完成。";
                LogMessage(error.Message);
            }
            finally
            {
                work = null;
                cancellation.Dispose();
                SetBusy(false);
                if (closeWhenDone)
                {
                    Form owner = FindForm();
                    if (owner != null) owner.Close();
                }
            }
        }

        private void ShowProgress(BatchProgress progress)
        {
            bar.Maximum = Math.Max(1, progress.Total);
            bar.Value = progress.Done;
            status.Text = String.Format("已处理 {0:N0}/{1:N0}    成功 {2:N0}    跳过 {3:N0}    失败 {4:N0}",
                progress.Done, progress.Total, progress.Written, progress.Skipped, progress.Failed);
        }

        private void LogMessage(string message)
        {
            if (++messageCount <= MessageLimit) log.AppendText(message + Environment.NewLine);
        }

        private void CancelWork()
        {
            if (work == null) return;
            work.Cancel();
            cancel.Enabled = false;
        }

        private void SetBusy(bool busy)
        {
            input.ReadOnly = output.ReadOnly = busy;
            selectFile.Enabled = selectFolder.Enabled = selectOutput.Enabled = toJson.Enabled = fromJson.Enabled = !busy;
            start.Enabled = !busy && input.Text.Trim().Length > 0;
            cancel.Enabled = busy;
        }
    }
}
