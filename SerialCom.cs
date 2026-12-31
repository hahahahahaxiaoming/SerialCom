using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO.Ports;
using System.IO;
using System.Runtime.InteropServices;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Diagnostics;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("SerialCom")]
[assembly: System.Reflection.AssemblyProduct("SerialCom")]
[assembly: System.Reflection.AssemblyDescription("SerialCom 串口助手")]
[assembly: System.Reflection.AssemblyVersion("1.0.2.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.2.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("V1.0.2")]

namespace SerialCom
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MonitorWindow());
        }
    }

    sealed class MonitorWindow : Form
    {
        internal static readonly Color Blue = Color.FromArgb(53, 96, 230);
        internal static Color Edge { get { return Palette.Edge; } }
        static Color Ink { get { return Palette.Ink; } }
        static Color Muted { get { return Palette.Muted; } }
        const int DisplayLimit = 120000;
        readonly ComboBox ports = new ThemeCombo { Width = 196 };
        readonly ComboBox baud = new ThemeCombo { Width = 112, AccessibleName = "波特率" };
        readonly TextBox filter = new TextBox { BorderStyle = BorderStyle.None, Width = 200, AccessibleName = "筛选内容" };
        readonly TextBox collapseFilter = new TextBox { BorderStyle = BorderStyle.None, Width = 200, AccessibleName = "折叠内容" };
        readonly TextBox sendText = new TextBox { BorderStyle = BorderStyle.None, Width = 520, AccessibleName = "串口发送内容" };
        readonly LogButton connect = new LogButton("连接串口", true);
        readonly LogButton refresh = new LogButton("刷新串口", false);
        readonly LogButton settingsButton = new LogButton("串口设置", false);
        readonly LogButton send = new LogButton("发送", true);
        readonly CheckBox showTimestamps = new ThemeCheck { Text = "显示时间", Size = new Size(92, 34), Checked = true, Margin = new Padding(10, 0, 4, 0) };
        readonly CheckBox follow = new ThemeCheck { Text = "自动滚动", Size = new Size(104, 34), Checked = true, Margin = new Padding(10, 0, 4, 0) };
        readonly CheckBox hexDisplay = new ThemeCheck { Text = "HEX 显示", Size = new Size(100, 34) };
        readonly CheckBox hexSend = new ThemeCheck { Text = "HEX", Size = new Size(62, 34), AccessibleName = "HEX 发送" };
        readonly ComboBox sendEnding = new ThemeCombo { Width = 118, AccessibleName = "发送结束符", FlatStyle = FlatStyle.Flat };
        readonly TextBox sendInterval = new TextBox { BorderStyle = BorderStyle.None, AccessibleName = "定时发送间隔毫秒" };
        readonly ThemeInput intervalBox;
        readonly Timer sendTimer = new Timer();
        int sendIntervalMs;
        static readonly SendEnding[] EndingChoices = { SendEnding.None, SendEnding.CR, SendEnding.LF, SendEnding.CRLF, SendEnding.LFCR };
        SendEnding SelectedEnding { get { return sendEnding.SelectedIndex >= 0 ? EndingChoices[sendEnding.SelectedIndex] : SendEnding.None; } }
        readonly ToolTip hints = new ToolTip();
        readonly ContextMenuStrip logMenu = new ContextMenuStrip();
        readonly Label status = new Label();
        readonly Label count = new Label();
        readonly LogOutput output = new LogOutput { Dock = DockStyle.Fill, ReadOnly = true,
            BorderStyle = BorderStyle.None, BackColor = Color.FromArgb(248, 250, 255), WordWrap = false,
            DetectUrls = false, HideSelection = false, ScrollBars = RichTextBoxScrollBars.Both };
        readonly Timer poll = new Timer { Interval = 100 };
        readonly Timer filterDelay = new Timer { Interval = 250 };
        readonly Timer saveDelay = new Timer { Interval = 400 };
        readonly Timer reconnect = new Timer { Interval = 1500 };
        readonly LogHistory history = new LogHistory();
        readonly LogHistory hexHistory = new LogHistory();
        Decoder receiveDecoder = Encoding.UTF8.GetDecoder();
        Encoding connectionEncoding = Encoding.UTF8;
        Encoding TextEncoding { get { return serial == null ? serialSettings.TextEncoding : connectionEncoding; } }
        SerialSession session;
        bool closingWindow;
        bool keepConnected, reconnecting;
        int reconnectTries;
        bool scanningPorts;
        int presenceTicks;
        string reconnectPort = "", reconnectLabel = "";
        long skippedDisplayBytes;
        string archiveError;
        LogHistory ViewHistory { get { return hexDisplay.Checked ? hexHistory : history; } }
        readonly SerialSettings serialSettings = SerialSettings.Load();
        SerialPort serial;
        int matchCount, hiddenMatches;
        int pausedDisplayCount;
        bool viewDirty;
        bool statusError, changingSendMode;
        readonly bool persistSettings;
        SerialSettingsDialog settingsDialog;
        Icon captionIcon, bigIcon;
        public MonitorWindow(bool persistSettings = true)
        {
            this.persistSettings = persistSettings;
            intervalBox = new ThemeInput(sendInterval, "ms") { Width = 64, Padding = new Padding(6, 0, 6, 0) };
            sendInterval.TextAlign = HorizontalAlignment.Center;
            Palette.SetTheme(serialSettings.Theme);
            ApplyCacheBudget();
            Text = "SerialCom " + Application.ProductVersion;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 10);
            ClientSize = new Size(1060, 710);
            MinimumSize = new Size(870, 500);
            BackColor = Palette.Canvas;
            ForeColor = Ink;
            ApplyWindowIcon();
            filter.Text = serialSettings.FilterText;
            collapseFilter.Text = serialSettings.CollapseText;
            sendText.Text = serialSettings.SendText;
            showTimestamps.Checked = serialSettings.ShowTime;
            hexDisplay.Checked = serialSettings.HexDisplay;
            hexSend.Checked = serialSettings.HexSend;
            sendEnding.Items.AddRange(new object[] { "不追加", "回车\\r", "换行\\n", "回车换行", "换行回车" });
            sendEnding.SelectedIndex = Array.IndexOf(EndingChoices, serialSettings.LineEnding);
            sendInterval.Text = serialSettings.SendIntervalMs > 0 ? serialSettings.SendIntervalMs.ToString() : "";
            if (serialSettings.WindowWidth >= 854 && serialSettings.WindowHeight >= 461)
                ClientSize = new Size(serialSettings.WindowWidth, serialSettings.WindowHeight);
            if (serialSettings.Maximized) WindowState = FormWindowState.Maximized;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 3 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));

            ports.FlatStyle = baud.FlatStyle = FlatStyle.Flat;
            PopulateBaudRates();
            layout.Controls.Add(Toolbar(Caption("串口"), ports, refresh, Caption("波特率"), baud, connect, settingsButton), 0, 0);
            var filterInput = new KeywordInput(filter, "请输入筛选内容，可以用|分割", serialSettings.FilterRules, RulesChanged);
            var collapseInput = new KeywordInput(collapseFilter, "请输入折叠内容，可以用|分割", serialSettings.CollapseRules, RulesChanged);
            hints.SetToolTip(filterInput, "请输入筛选内容，可以用|分割");
            hints.SetToolTip(filter, "请输入筛选内容，可以用|分割");
            hints.SetToolTip(collapseInput, "请输入折叠内容，可以用|分割");
            hints.SetToolTip(collapseFilter, "请输入折叠内容，可以用|分割");
            var sendInput = new CommandInput(sendText, () => serialSettings.SendHistory, SelectCommand, DeleteCommand);
            layout.Controls.Add(SendToolbar(sendInput, hexSend, sendEnding, intervalBox, send), 0, 2);
            hints.SetToolTip(hexSend, "按原始字节发送。示例：01 02 FF 或 0102FF；结束符由右侧下拉框决定。");
            hints.SetToolTip(sendEnding, "不追加：不发送结束符；回车：0D；换行：0A；回车换行：0D 0A；换行回车：0A 0D。文本与 HEX 模式均适用。");
            hints.SetToolTip(sendInterval, "定时发送间隔，输入后按回车生效：0 不发送，其他值（如 2000）表示每 2000 ms 自动发送一次，范围 1–3600000。");
            hints.SetToolTip(hexDisplay, "显示原始收发字节，每行最多 16 字节，保留 00、回车和换行等字节。");
            hints.SetToolTip(sendInput, "文本模式使用串口设置中的编码（UTF-8 / GBK）；HEX 模式按字节发送。连接期间修改编码在下次连接生效。");

            var console = new LogCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12), Padding = new Padding(16, 8, 16, 8) };
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Palette.Surface, ColumnCount = 1, RowCount = 4 };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            status.Dock = count.Dock = DockStyle.Fill;
            status.TextAlign = count.TextAlign = ContentAlignment.MiddleLeft;
            status.AutoEllipsis = true;
            count.ForeColor = Muted;
            output.ForeColor = Ink;

            string selectedLogText = "";
            var copyLog = new ToolStripMenuItem("复制") { ShortcutKeyDisplayString = "Ctrl+C" };
            var clearLog = new ToolStripMenuItem("清空日志") { ToolTipText = "仅清空界面缓存，不删除本地原始日志。" };
            logMenu.Items.Add(copyLog);
            logMenu.Items.Add(clearLog);
            clearLog.Click += (s, e) => { history.Clear(); hexHistory.Clear(); receiveDecoder.Reset(); RebuildView(); };
            logMenu.Opening += (s, e) =>
            {
                selectedLogText = output.SelectedText;
                copyLog.Enabled = selectedLogText.Length > 0;
            };
            copyLog.Click += (s, e) =>
            {
                if (selectedLogText.Length == 0) return;
                try { Clipboard.SetText(selectedLogText); }
                catch (ExternalException) { SetStatus("复制失败：剪贴板正被其他程序占用，请重试。", true); }
            };
            output.ContextMenuStrip = logMenu;
            output.Font = new Font("Consolas", 11);
            body.Controls.Add(ToolbarRow(filterInput, collapseInput, hexDisplay, showTimestamps, follow), 0, 0);
            body.Controls.Add(status, 0, 1);
            body.Controls.Add(output, 0, 2);
            body.Controls.Add(count, 0, 3);
            console.Controls.Add(body);
            layout.Controls.Add(console, 0, 1);
            Controls.Add(layout);
            ApplyColors(this, Palette.Canvas);
            output.BackColor = Palette.Input;
            output.ForeColor = Ink;

            refresh.Click += (s, e) => ScanPorts();
            settingsButton.Click += (s, e) => ShowSerialSettings();
            connect.Click += (s, e) =>
            {
                if (serial != null) ClosePort("已断开");
                else if (reconnecting) CancelReconnect();
                else OpenPort();
            };
            send.Click += (s, e) => SendText();
            sendTimer.Tick += (s, e) => TimedSendTick();
            sendInterval.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.Handled = e.SuppressKeyPress = true;
                    ApplyTimedSendSetting();
                }
            };
            sendText.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    SendText();
                }
            };
            ports.SelectedIndexChanged += (s, e) =>
            {
                PortChoice choice = ports.SelectedItem as PortChoice;
                if (reconnecting && !scanningPorts && choice != null) { reconnectPort = choice.Name; reconnectLabel = choice.Label; }
                UpdateControls();
            };
            filter.TextChanged += (s, e) => { filterDelay.Stop(); filterDelay.Start(); };
            collapseFilter.TextChanged += (s, e) => { filterDelay.Stop(); filterDelay.Start(); };
            filterDelay.Tick += (s, e) => { filterDelay.Stop(); RebuildView(); };
            showTimestamps.CheckedChanged += (s, e) => RebuildView();
            hexDisplay.CheckedChanged += (s, e) => RebuildView();
            follow.CheckedChanged += (s, e) =>
            {
                if (!follow.Checked) return;
                if (viewDirty) RebuildView();
                else ScrollToEnd();
            };
            output.UserScrolled += (s, e) => { follow.Checked = output.IsAtBottom; };
            poll.Tick += (s, e) => ReadPort();
            reconnect.Tick += (s, e) => ReconnectTick();
            saveDelay.Tick += (s, e) => SaveView();
            FormClosing += (s, e) =>
            {
                keepConnected = false;
                reconnect.Stop();
                if (session != null) { closingWindow = true; e.Cancel = true; ClosePort("正在保存日志并断开…"); }
                else SaveView();
            };
            FormClosed += (s, e) => { saveDelay.Dispose(); filterDelay.Dispose(); poll.Dispose(); reconnect.Dispose(); sendTimer.Dispose(); hints.Dispose(); logMenu.Dispose(); };
            ScanPorts();
            UpdateCount();
            filter.TextChanged += QueueSave;
            collapseFilter.TextChanged += QueueSave;
            sendText.TextChanged += QueueSave;
            sendInterval.TextChanged += QueueSave;
            showTimestamps.CheckedChanged += QueueSave;
            hexDisplay.CheckedChanged += QueueSave;
            hexSend.CheckedChanged += ChangeSendMode;
            hexSend.CheckedChanged += QueueSave;
            sendEnding.SelectedIndexChanged += QueueSave;
            ports.SelectedIndexChanged += (s, e) => { if (ports.SelectedItem != null) QueueSave(s, e); };
            baud.SelectedIndexChanged += (s, e) => { ChangeBaudRate(); QueueSave(s, e); };
            SizeChanged += QueueSave;
            Shown += (s, e) => { ApplyTheme(); SaveView(); };
            hints.SetToolTip(count, "RAM 档位为文本与 HEX 历史缓存的合计估算预算，各占一半；不含界面、临时对象及程序自身内存。收发日志持续保存，不设上限。\n" + StoragePaths.Root);
            hints.SetToolTip(baud, "连接期间也可以切换波特率，立即作用于当前串口。");
        }

        void QueueSave(object sender, EventArgs e) { saveDelay.Stop(); saveDelay.Start(); }

        void RulesChanged() { RebuildView(); SaveView(); }

        void ChangeSendMode(object sender, EventArgs e)
        {
            if (changingSendMode) return;
            string converted, error;
            if (SerialData.TryConvertInput(sendText.Text, hexSend.Checked, TextEncoding, out converted, out error))
            {
                sendText.Text = converted;
                sendText.SelectionStart = sendText.TextLength;
            }
            else
            {
                changingSendMode = true;
                try { hexSend.Checked = !hexSend.Checked; }
                finally { changingSendMode = false; }
                SetStatus(error, true);
            }
        }

        void SelectCommand(SentCommand command)
        {
            changingSendMode = true;
            try { hexSend.Checked = command.Hex; sendText.Text = command.Text; sendEnding.SelectedIndex = Array.IndexOf(EndingChoices, command.Ending); }
            finally { changingSendMode = false; }
            sendText.Focus();
            sendText.SelectionStart = sendText.TextLength;
            QueueSave(this, EventArgs.Empty);
        }

        void RememberSentCommand(string text, bool hex)
        {
            serialSettings.RememberCommand(text, hex, SelectedEnding);
            SaveView();
        }

        void DeleteCommand(SentCommand command)
        {
            if (serialSettings.SendHistory.Remove(command)) SaveView();
        }

        void CaptureView()
        {
            serialSettings.FilterText = filter.Text;
            serialSettings.CollapseText = collapseFilter.Text;
            KeywordRules.Sync(serialSettings.FilterRules, filter.Text);
            KeywordRules.Sync(serialSettings.CollapseRules, collapseFilter.Text);
            serialSettings.SendText = sendText.Text;
            serialSettings.SendIntervalMs = TryGetInterval() ? sendIntervalMs : 0;
            serialSettings.ShowTime = showTimestamps.Checked;
            serialSettings.HexDisplay = hexDisplay.Checked;
            serialSettings.HexSend = hexSend.Checked;
            serialSettings.LineEnding = SelectedEnding;
            if (ports.SelectedItem != null) serialSettings.PortName = ((PortChoice)ports.SelectedItem).Name;
            if (baud.SelectedItem != null) serialSettings.CurrentBaud = (int)baud.SelectedItem;
            if (WindowState == FormWindowState.Normal)
            {
                serialSettings.WindowWidth = ClientSize.Width;
                serialSettings.WindowHeight = ClientSize.Height;
            }
            if (WindowState != FormWindowState.Minimized)
                serialSettings.Maximized = WindowState == FormWindowState.Maximized;
        }

        void SaveView()
        {
            saveDelay.Stop();
            if (!persistSettings) return;
            CaptureView();
            try { serialSettings.Save(); }
            catch (Exception error) { SetStatus("配置保存失败：" + error.Message, true); }
        }

        internal static void ApplyColors(Control parent, Color background)
        {
            foreach (Control child in parent.Controls)
            {
                Color fill = child is LogCard ? Palette.Surface :
                    child is ThemeInput || child is TextBox || child is ComboBox || child is RichTextBox
                        ? Palette.Input : background;
                child.BackColor = fill;
                var log = child as LogOutput;
                if (log != null) log.ApplyInk(Ink);
                else child.ForeColor = child is Label && child.Font.Size < 20 ? Muted : Ink;
                ApplyColors(child, fill);
            }
        }

        string ActiveTheme { get { return settingsDialog == null ? serialSettings.Theme : settingsDialog.SelectedTheme; } }

        void ApplyTheme()
        {
            Palette.SetTheme(ActiveTheme);
            BackColor = Palette.Canvas;
            ForeColor = Palette.Ink;
            ApplyColors(this, Palette.Canvas);
            logMenu.BackColor = Palette.Surface;
            logMenu.ForeColor = Palette.Ink;
            Palette.TitleBar(this);
            SetStatus(status.Text, statusError);
            UpdateCount();
            if (settingsDialog != null) settingsDialog.ApplyTheme();
            Invalidate(true);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Palette.TitleBar(this);
            // 标题栏小图标由 Form.Icon 负责，Alt-Tab / 任务栏大图标单独用 256 帧，避免被拉伸放大
            if (bigIcon != null) SendMessage(Handle, 0x0080, new IntPtr(1), bigIcon.Handle);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "PrivateExtractIconsW")]
        static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] handles, uint[] ids, uint count, uint flags);

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        static Icon LoadExecutableIcon(int size)
        {
            IntPtr[] handles = new IntPtr[1];
            uint[] ids = new uint[1];
            if (PrivateExtractIcons(Application.ExecutablePath, 0, size, size, handles, ids, 1, 0) == 0 || handles[0] == IntPtr.Zero) return null;
            Icon raw = Icon.FromHandle(handles[0]);
            Icon copy = (Icon)raw.Clone();
            raw.Dispose();
            DestroyIcon(handles[0]);
            return copy;
        }

        // 图标取自 exe 内嵌资源（build.bat 的 /win32icon），换图标只改 ico 重新编译即可
        void ApplyWindowIcon()
        {
            int small = SystemInformation.SmallIconSize.Width;
            if (small <= 0) small = 16;
            captionIcon = LoadExecutableIcon(small) ?? LoadExecutableIcon(16);
            if (captionIcon == null) return;
            Icon = captionIcon;
            bigIcon = LoadExecutableIcon(256);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            // WM_SETTINGCHANGE / WM_THEMECHANGED; no static event subscription to leak the form.
            if ((m.Msg == 0x001A || m.Msg == 0x031A) && serialSettings != null && ActiveTheme == "System" && IsHandleCreated)
                BeginInvoke((Action)(() => { if (!IsDisposed && ActiveTheme == "System") ApplyTheme(); }));
        }

        static Control Toolbar(params Control[] controls)
        {
            var card = new LogCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12), Padding = new Padding(12, 2, 12, 2) };
            card.Controls.Add(ToolbarRow(controls));
            return card;
        }

        static Control ToolbarRow(params Control[] controls)
        {
            bool hasInputs = controls.Any(control => control is ThemeInput);
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = controls.Length + (hasInputs ? 0 : 1), RowCount = 1 };
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            int column = 0;
            foreach (Control control in controls)
            {
                // Let the empty column absorb spare width, keeping actions at the right edge.
                if (!hasInputs && column == controls.Length - 2)
                {
                    row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                    column++;
                }
                control.Anchor = control is ThemeInput ? AnchorStyles.Left | AnchorStyles.Right : AnchorStyles.None;
                control.Margin = new Padding(4, 0, 4, 0);
                row.ColumnStyles.Add(control is ThemeInput
                    ? new ColumnStyle(SizeType.Percent, 50)
                    : new ColumnStyle(SizeType.AutoSize));
                row.Controls.Add(control, column++, 0);
            }
            return row;
        }

        static Control SendToolbar(Control input, Control mode, Control ending, Control interval, Control sendButton)
        {
            var card = new LogCard { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(12, 2, 12, 2) };
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 5, RowCount = 1 };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            input.Margin = new Padding(4, 0, 12, 0);
            sendButton.Anchor = AnchorStyles.None;
            sendButton.Margin = new Padding(4, 0, 4, 0);
            row.Controls.Add(input, 0, 0);
            mode.Anchor = AnchorStyles.None;
            mode.Margin = new Padding(4, 0, 8, 0);
            row.Controls.Add(mode, 1, 0);
            ending.Anchor = AnchorStyles.None;
            ending.Margin = new Padding(4, 0, 8, 0);
            row.Controls.Add(ending, 2, 0);
            interval.Anchor = AnchorStyles.None;
            interval.Margin = new Padding(4, 0, 12, 0);
            row.Controls.Add(interval, 3, 0);
            row.Controls.Add(sendButton, 4, 0);
            card.Controls.Add(row);
            return card;
        }

        static Label Caption(string text)
        {
            return new Label { Text = text, AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Muted };
        }

        void ScanPorts()
        {
            PortChoice selected = ports.SelectedItem as PortChoice;
            string previous = reconnecting && reconnectPort.Length > 0 ? reconnectPort : selected != null ? selected.Name : serialSettings.PortName;
            scanningPorts = true;
            ports.Items.Clear();
            try
            {
                string[] names = SerialPort.GetPortNames().OrderBy(p => p.Length).ThenBy(p => p).ToArray();
                Dictionary<string, string> labels = PortCatalog.Descriptions();
                PortChoice[] choices = names.Select(name => new PortChoice(name, labels.ContainsKey(name) ? labels[name] : "")).ToArray();
                ports.Items.AddRange(choices);
                PortChoice restore = choices.FirstOrDefault(choice => choice.Name == previous)
                    ?? choices.FirstOrDefault(choice => choice.Name == "COM30")
                    ?? (choices.Length == 1 ? choices[0] : null);
                if (restore != null) ports.SelectedItem = restore;
                int widest = choices.Select(choice => TextRenderer.MeasureText(choice.ToString(), ports.Font).Width).DefaultIfEmpty(0).Max();
                ports.DropDownWidth = Math.Min(640, Math.Max(ports.Width, widest + 28));
                if (!reconnecting) SetStatus(names.Length == 0 ? "未发现串口，请连接设备后刷新。" : "选择串口后连接。", false);
            }
            catch (Exception error) { SetStatus(error.Message, true); }
            finally { scanningPorts = false; }
            UpdateControls();
        }

        void PopulateBaudRates()
        {
            baud.Items.Clear();
            foreach (int rate in serialSettings.BaudPresets) baud.Items.Add(rate);
            int selected = serialSettings.CurrentBaud;
            if (serialSettings.BaudPresets.Contains(selected))
                baud.SelectedItem = selected;
            else if (baud.Items.Count > 0) baud.SelectedIndex = 0;
        }

        void ShowSerialSettings()
        {
            using (var dialog = new SerialSettingsDialog(serialSettings))
            {
                settingsDialog = dialog;
                dialog.ThemeChanged += (s, e) => ApplyTheme();
                try
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    CaptureView();
                    dialog.Settings.CopyViewFrom(serialSettings);
                    dialog.Settings.NormalizeBaudSelection();
                    if (persistSettings) dialog.Settings.Save();
                    serialSettings.CopyFrom(dialog.Settings);
                    serialSettings.CurrentBaud = dialog.Settings.CurrentBaud;
                    ApplyCacheBudget();
                    RebuildView();
                }
                catch (Exception error)
                {
                    MessageBox.Show(this, "设置保存失败，程序不会重启：" + error.Message, "保存设置失败",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                finally
                {
                    settingsDialog = null;
                    ApplyTheme();
                }
            }
            PopulateBaudRates();
        }

        bool OpenPort(bool automatic = false, PortChoice target = null)
        {
            PortChoice selected = target ?? ports.SelectedItem as PortChoice;
            if (selected == null) return false;
            if (baud.SelectedItem == null) return false;
            int baudRate = (int)baud.SelectedItem;
            string name = selected.Name;
            var next = new SerialPort(name, baudRate, serialSettings.Parity, serialSettings.DataBits, serialSettings.StopBits)
            {
                Encoding = serialSettings.TextEncoding, Handshake = serialSettings.Handshake, DtrEnable = false, RtsEnable = false,
                ReadBufferSize = 65536, ReadTimeout = 100, WriteTimeout = 500
            };
            try
            {
                next.Open();
                session = new SerialSession(next, StoragePaths.Root);
                archiveError = null;
                skippedDisplayBytes = 0;
                connectionEncoding = serialSettings.TextEncoding;
                receiveDecoder = connectionEncoding.GetDecoder();
                serial = next;
                keepConnected = true;
                reconnecting = false;
                reconnectTries = 0;
                presenceTicks = 0;
                reconnect.Stop();
                reconnectPort = selected.Name;
                reconnectLabel = selected.Label;
                // 自动重连命中的端口如果刚从设备列表恢复，重新选中它，保持界面一致。
                PortChoice match = ports.Items.OfType<PortChoice>().FirstOrDefault(choice => choice.Name == selected.Name);
                if (match == null)
                {
                    ports.Items.Add(selected);
                    ports.SelectedItem = selected;
                }
                else if (match != ports.SelectedItem) ports.SelectedItem = match;
                follow.Checked = true;
                ScrollToEnd();
                poll.Start();
                SetStatus(ConnectionSummary(automatic ? "已自动重连  " : "已连接  ", baudRate, selected), false);
            }
            catch (Exception error)
            {
                next.Dispose();
                if (!automatic)
                    SetStatus("无法打开 " + name + "。请检查连接或关闭占用串口的程序。 " + error.Message, true);
                UpdateControls();
                return false;
            }
            UpdateControls();
            return true;
        }

        string ConnectionSummary(string prefix, int baudRate, PortChoice port)
        {
            string name = port != null ? port.Name : reconnectPort.Length > 0 ? reconnectPort : serialSettings.PortName;
            string label = port != null ? port.Label : reconnectLabel;
            return prefix + name + (label.Length == 0 ? "" : "（" + label + "）") + "  ·  " + baudRate + "  ·  " + serialSettings.DataBits +
                ParityLabel(serialSettings.Parity) + StopBitsLabel(serialSettings.StopBits) +
                "  ·  " + HandshakeLabel(serialSettings.Handshake) + "  ·  " + serialSettings.TextEncodingName;
        }

        static string ParityLabel(Parity parity)
        {
            switch (parity)
            {
                case Parity.Even: return "E";
                case Parity.Odd: return "O";
                case Parity.Mark: return "M";
                case Parity.Space: return "S";
                default: return "N";
            }
        }

        static string StopBitsLabel(StopBits stopBits)
        {
            return stopBits == StopBits.One ? "1" : stopBits == StopBits.Two ? "2" : "1.5";
        }

        static string HandshakeLabel(Handshake handshake)
        {
            switch (handshake)
            {
                case Handshake.XOnXOff: return "XON/XOFF";
                case Handshake.RequestToSend: return "RTS/CTS";
                case Handshake.RequestToSendXOnXOff: return "RTS/CTS + XON/XOFF";
                default: return "无流控";
            }
        }

        void SendText()
        {
            string text = sendText.Text;
            if (string.IsNullOrWhiteSpace(text)) return;
            byte[] payload;
            string parseError;
            if (!SerialData.TryBuildPayload(text, hexSend.Checked, SelectedEnding, TextEncoding, out payload, out parseError))
            {
                SetStatus(parseError, true);
                return;
            }
            if (serial == null)
            {
                SetStatus("请先连接串口，再发送数据。", true);
                return;
            }

            try
            {
                session.Send(payload, hexSend.Checked ? "[HEX] " + SerialData.ToHex(payload) : text);
                RememberSentCommand(text, hexSend.Checked);
            }
            catch (Exception error)
            {
                ClosePort("串口发送失败。 " + error.Message, true);
            }
        }

        bool TryGetInterval()
        {
            sendIntervalMs = 0;
            int value;
            if (!int.TryParse(sendInterval.Text.Trim(), out value)) return false;
            if (value < 0 || value > 3600000) return false;
            sendIntervalMs = value;
            return true;
        }

        void ApplyTimedSendSetting()
        {
            if (!TryGetInterval())
            {
                sendTimer.Stop();
                SetStatus("定时发送间隔无效：输入 0 关闭定时发送，其他 1–3600000 的数值表示间隔毫秒数。", true);
                return;
            }
            if (sendIntervalMs == 0)
            {
                if (sendTimer.Enabled) { sendTimer.Stop(); SetStatus("定时发送已关闭。", false); }
                return;
            }
            if (string.IsNullOrWhiteSpace(sendText.Text)) { sendTimer.Stop(); SetStatus("发送内容为空，定时发送未开启。", true); return; }
            sendTimer.Interval = sendIntervalMs;
            sendTimer.Start();
            SetStatus("定时发送已开启：每 " + sendIntervalMs + " ms 发送一次。", false);
        }

        void TimedSendTick()
        {
            if (serial == null || session == null || session.Stopping) return;
            if (string.IsNullOrWhiteSpace(sendText.Text)) return;
            SendText();
        }

        void AddSentLine(string text)
        {
            var line = new LogLine(text, DateTime.Now, "<-");
            UpdateHistory(history, (added, removed) => history.Add(line, added, removed));
        }

        void CheckPortPresence()
        {
            if (session == null || serial == null) return;
            string name = serial.PortName;
            try
            {
                if (SerialPort.GetPortNames().Any(port => port.Equals(name, StringComparison.OrdinalIgnoreCase))) return;
            }
            catch (Exception) { return; }
            // 个别驱动拔掉 USB 串口后读取不报错，这里每秒核对一次设备是否还在。
            session.MarkPortLost("设备已移除。");
        }

        void ReadPort()
        {
            if (session == null) return;
            if (serial != null && !session.Stopping && ++presenceTicks >= 10)
            {
                presenceTicks = 0;
                CheckPortPresence();
            }
            long skipped;
            SerialPacket packet = session.TakeDisplay(out skipped);
            if (skipped > 0)
            {
                skippedDisplayBytes += skipped;
                receiveDecoder.Reset();
                history.ResetPending();
            }
            if (packet != null)
            {
                if (packet.SentText != null) { AddSentLine(packet.SentText); RecordHex(packet.Bytes, "<-"); }
                else ReceiveBytes(packet.Bytes);
            }
            if (!session.Done) return;
            // Drain the bounded display queue before completing a normal disconnect.
            if (packet != null) return;
            string error = session.Error;
            bool portLost = session.PortLost;
            session = null;
            serial = null;
            poll.Stop();
            char[] remaining = new char[4];
            int count = receiveDecoder.GetChars(new byte[0], 0, 0, remaining, 0, true);
            if (count > 0) Receive(new string(remaining, 0, count));
            Receive("\n");
            archiveError = error;
            bool auto = !closingWindow && keepConnected && portLost;
            if (auto)
            {
                StartReconnecting();
                SetStatus("连接已断开" + (error == null ? "" : "：" + error) + " · 正在自动重连…", error != null);
            }
            else
            {
                keepConnected = false;
                SetStatus(error == null ? "已断开，日志已保存" : "通信已停止：" + error, error != null);
            }
            UpdateCount();
            UpdateControls();
            if (closingWindow) Close();
        }

        void ClosePort(string message, bool error = false)
        {
            if (!error)
            {
                keepConnected = false;
                reconnect.Stop();
                reconnecting = false;
                reconnectTries = 0;
            }
            if (session != null)
            {
                if (error) session.MarkPortLost(message);
                else session.Stop();
            }
            SetStatus(message, error);
            UpdateControls();
        }

        void ChangeBaudRate()
        {
            if (baud.SelectedItem == null) return;
            int rate = (int)baud.SelectedItem;
            serialSettings.CurrentBaud = rate;
            if (serial == null || session == null || session.Done || session.Stopping) return;
            try
            {
                serial.BaudRate = rate;
                SetStatus(ConnectionSummary("已连接  ", rate, ports.SelectedItem as PortChoice), false);
            }
            catch (Exception error)
            {
                SetStatus("连接中切换波特率失败：" + error.Message + "，请断开后重新连接。", true);
            }
        }

        void StartReconnecting()
        {
            PortChoice selected = ports.SelectedItem as PortChoice;
            if (selected != null) { reconnectPort = selected.Name; reconnectLabel = selected.Label; }
            else if (reconnectPort.Length == 0) { reconnectPort = serialSettings.PortName; reconnectLabel = ""; }
            reconnecting = true;
            reconnectTries = 0;
            reconnect.Stop();
            reconnect.Start();
            UpdateControls();
        }

        void StopReconnecting(string message = null)
        {
            reconnect.Stop();
            reconnecting = false;
            reconnectTries = 0;
            if (message != null) SetStatus(message, false);
            UpdateControls();
        }

        void CancelReconnect()
        {
            keepConnected = false;
            StopReconnecting("已停止自动重连");
        }

        void ReconnectTick()
        {
            if (closingWindow || !keepConnected || serial != null)
            {
                StopReconnecting();
                return;
            }
            PortChoice target = reconnectPort.Length > 0
                ? new PortChoice(reconnectPort, reconnectLabel)
                : ports.SelectedItem as PortChoice;
            if (target == null)
            {
                keepConnected = false;
                StopReconnecting("自动重连已停止：没有可用的串口。");
                return;
            }
            string[] names;
            try { names = SerialPort.GetPortNames(); }
            catch (Exception error) { SetStatus("自动重连读取串口列表失败：" + error.Message, true); return; }
            if (!names.Any(name => name.Equals(target.Name, StringComparison.OrdinalIgnoreCase)))
            {
                SetStatus("等待 " + target + " 重新接入…", false);
                return;
            }
            reconnectTries++;
            if (!OpenPort(true, target))
                SetStatus("自动重连中（第 " + reconnectTries + " 次）：" + target + " 打开失败，稍后重试…", true);
        }

        void Receive(string chunk)
        {
            UpdateHistory(history, (added, removed) => history.Accept(chunk, "->", added, removed));
        }

        void ReceiveBytes(byte[] bytes)
        {
            RecordHex(bytes, "->");
            char[] chars = new char[connectionEncoding.GetMaxCharCount(bytes.Length)];
            int decoded = receiveDecoder.GetChars(bytes, 0, bytes.Length, chars, 0, false);
            if (decoded > 0) Receive(new string(chars, 0, decoded));
        }

        void RecordHex(byte[] bytes, string direction)
        {
            DateTime timestamp = DateTime.Now;
            UpdateHistory(hexHistory, (added, removed) =>
            {
                for (int offset = 0; offset < bytes.Length; offset += 16)
                    hexHistory.Add(new LogLine(bytes, offset, Math.Min(16, bytes.Length - offset),
                        timestamp, direction), added, removed);
            });
        }

        void UpdateHistory(LogHistory target, Action<Action<LogLine>, Action<LogLine>> update)
        {
            if (filterDelay.Enabled) { update(line => { }, line => { }); return; }
            if (target != ViewHistory) { update(line => { }, line => { }); return; }
            var added = new StringBuilder();
            string[] query = KeywordRules.Parse(filter.Text);
            string[] collapse = KeywordRules.Parse(collapseFilter.Text);
            if (!follow.Checked)
            {
                // Keep the displayed snapshot untouched while the user reads history.
                // Reception, bounded history and disk logging continue independently.
                if (!viewDirty) pausedDisplayCount = matchCount - hiddenMatches;
                update(line => { if (PassesFilter(line.Text, query, collapse)) matchCount++; },
                    line => { if (PassesFilter(line.Text, query, collapse)) matchCount--; });
                viewDirty = true;
                UpdateCount();
                return;
            }
            int evictedMatches = 0;
            update(line =>
            {
                if (PassesFilter(line.Text, query, collapse))
                {
                    matchCount++;
                    added.AppendLine(FormatLogLine(line));
                }
            }, line => { if (PassesFilter(line.Text, query, collapse)) evictedMatches++; });
            matchCount -= evictedMatches;
            if (evictedMatches > hiddenMatches)
            {
                RebuildView(false);
                return;
            }
            hiddenMatches -= evictedMatches;
            if (output.TextLength + added.Length > DisplayLimit)
            {
                RebuildView(false);
                return;
            }
            if (added.Length > 0) output.AppendLogText(added.ToString(), follow.Checked && output.SelectionLength == 0);
            UpdateCount();
        }

        void RebuildView(bool recount = true)
        {
            filterDelay.Stop();
            string[] query = KeywordRules.Parse(filter.Text);
            string[] collapse = KeywordRules.Parse(collapseFilter.Text);
            if (recount) matchCount = ViewHistory.Lines.Count(line => PassesFilter(line.Text, query, collapse));
            var visible = new List<string>();
            int chars = 0;
            foreach (LogLine line in ViewHistory.NewestFirst)
            {
                if (!PassesFilter(line.Text, query, collapse)) continue;
                string formatted = FormatLogLine(line);
                int length = formatted.Length + Environment.NewLine.Length;
                if (chars + length > DisplayLimit * 3 / 4) break;
                chars += length;
                visible.Add(formatted);
            }
            visible.Reverse();
            hiddenMatches = matchCount - visible.Count;
            viewDirty = false;
            output.ReplaceLogText(visible.Count == 0 ? "" : string.Join(Environment.NewLine, visible) + Environment.NewLine, follow.Checked);
            UpdateCount();
        }

        bool PassesFilter(string line, string[] query, string[] collapse)
        {
            StringComparison comparison = hexDisplay.Checked ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return (query.Length == 0 || query.Any(word => line.IndexOf(word, comparison) >= 0)) &&
                !collapse.Any(word => line.IndexOf(word, comparison) >= 0);
        }

        string FormatLogLine(LogLine line)
        {
            string prefix = showTimestamps.Checked
                ? "[" + line.Timestamp.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) + "]"
                : "";
            return prefix + line.Direction + " " + line.Text;
        }

        void ScrollToEnd()
        {
            output.ScrollToLogEnd();
        }

        void UpdateControls()
        {
            bool idle = session == null;
            bool stopping = session != null && session.Stopping;
            ports.Enabled = refresh.Enabled = settingsButton.Enabled = idle;
            // 波特率在连接期间仍可切换，直接作用于当前串口。
            baud.Enabled = !stopping;
            send.Enabled = !idle && !stopping;
            connect.Enabled = !stopping && (reconnecting || !idle || ports.SelectedItem != null);
            connect.Text = stopping ? "正在断开…" : idle ? (reconnecting ? "停止重连" : "连接串口") : "断开串口";
        }

        void SetStatus(string message, bool error)
        {
            statusError = error;
            status.ForeColor = error ? Palette.Error : Muted;
            status.Text = message;
        }

        void UpdateCount()
        {
            count.Text = "显示 " + (viewDirty ? pausedDisplayCount : matchCount - hiddenMatches).ToString("N0") + " / 筛选后 " + matchCount.ToString("N0") +
                " / 缓存 " + ViewHistory.Count.ToString("N0") + " 行 · RAM≈" +
                ((history.EstimatedBytes + hexHistory.EstimatedBytes) / 1048576.0).ToString("F1") + "/" + serialSettings.LogRamMB + " MB · " +
                (archiveError == null ? "原始日志自动保存" : "通信/日志错误：" + archiveError) +
                (skippedDisplayBytes == 0 ? "" : " · 界面已跳过 " + (skippedDisplayBytes / 1024) + " KB（接收日志仍保存）");
            count.ForeColor = archiveError == null ? Muted : Palette.Error;
        }

        void ApplyCacheBudget()
        {
            long perHistory = serialSettings.LogRamMB * 1048576L / 2;
            history.SetBudget(perHistory);
            hexHistory.SetBudget(perHistory);
        }
    }

    static class StoragePaths
    {
        internal static readonly string Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SerialCom");
    }

    sealed class SerialPacket
    {
        internal readonly byte[] Bytes;
        internal readonly DateTime Timestamp;
        internal readonly string SentText;
        internal SerialPacket(byte[] bytes, string sentText = null)
        { Bytes = bytes; SentText = sentText; Timestamp = DateTime.Now; }
    }

    // 接收队列满与串口掉线要区别处理：前者不自动重连，避免磁盘异常时反复重开端口。
    sealed class ReceiveQueueFullException : IOException
    {
        internal ReceiveQueueFullException(string message) : base(message) { }
    }

    interface ISerialTransport : IDisposable
    {
        int BytesToRead { get; }
        int Read(byte[] bytes, int offset, int count);
        void Write(byte[] bytes, int offset, int count);
    }
    sealed class SerialTransport : ISerialTransport
    {
        readonly SerialPort port;
        internal SerialTransport(SerialPort port) { this.port = port; }
        public int BytesToRead { get { return port.BytesToRead; } }
        public int Read(byte[] bytes, int offset, int count) { return port.Read(bytes, offset, count); }
        public void Write(byte[] bytes, int offset, int count) { port.Write(bytes, offset, count); }
        public void Dispose() { port.Dispose(); }
    }

    // Only the reader owns the port; only the writer owns the archive.
    // Neither worker invokes or waits for the UI thread.
    sealed class SerialSession
    {
        readonly ISerialTransport port;
        readonly Encoding logEncoding;
        readonly string root;
        readonly object gate = new object();
        readonly Queue<SerialPacket> disk = new Queue<SerialPacket>();
        readonly Queue<SerialPacket> display = new Queue<SerialPacket>();
        readonly Queue<SerialPacket> sends = new Queue<SerialPacket>();
        int diskBytes, displayBytes, sendBytes;
        long skipped;
        volatile bool stopping, readerDone, done, portLost;
        string error;
        internal bool Done { get { return done; } }
        internal bool Stopping { get { return stopping; } }
        internal bool PortLost { get { return portLost; } }
        internal string Error { get { lock (gate) return error; } }
        internal SerialSession(SerialPort port, string root)
            : this(new SerialTransport(port), root, port.Encoding) { }
        internal SerialSession(ISerialTransport port, string root, Encoding encoding = null)
        {
            this.port = port; this.root = root;
            logEncoding = encoding ?? Encoding.UTF8;
            new System.Threading.Thread(WriteLoop) { IsBackground = true, Name = "SerialCom log" }.Start();
        }
        internal void Stop(string reason = null)
        {
            stopping = true;
            lock (gate) { if (reason != null && error == null) error = reason; System.Threading.Monitor.PulseAll(gate); }
        }

        // 设备已从系统移除但读取没有报错时，由界面线程标记掉线，走同一套收尾流程。
        internal void MarkPortLost(string reason)
        {
            portLost = true;
            Stop(reason);
        }
        void Fail(Exception ex) { lock (gate) { if (error == null) error = ex.Message; } Stop(); }
        internal void Send(byte[] bytes, string text)
        {
            lock (gate)
            {
                if (stopping) throw new IOException("串口正在关闭。");
                if (sends.Count >= 32 || sendBytes + bytes.Length > 262144)
                    throw new IOException("发送队列已满。");
                sends.Enqueue(new SerialPacket(bytes, text)); sendBytes += bytes.Length;
            }
        }
        void Display(SerialPacket packet)
        {
            lock (gate)
            {
                while (display.Count > 0 && (displayBytes + packet.Bytes.Length > 262144 || display.Count >= 1024))
                { var old = display.Dequeue(); displayBytes -= old.Bytes.Length; skipped += old.Bytes.Length; }
                display.Enqueue(packet); displayBytes += packet.Bytes.Length;
            }
        }
        internal SerialPacket TakeDisplay(out long dropped)
        {
            lock (gate)
            {
                dropped = skipped; skipped = 0;
                if (display.Count == 0) return null;
                SerialPacket first = display.Dequeue(); displayBytes -= first.Bytes.Length;
                if (first.SentText != null || display.Count == 0) return first;
                // Coalesce reception into one UI update, bounded to 64 KB per tick.
                using (var batch = new MemoryStream(65536))
                {
                    batch.Write(first.Bytes, 0, first.Bytes.Length);
                    while (display.Count > 0 && display.Peek().SentText == null && batch.Length + display.Peek().Bytes.Length <= 65536)
                    { var p = display.Dequeue(); displayBytes -= p.Bytes.Length; batch.Write(p.Bytes, 0, p.Bytes.Length); }
                    return new SerialPacket(batch.ToArray());
                }
            }
        }
        // The port worker orders successful writes and reads for both consumers.
        void Record(SerialPacket packet)
        {
            lock (gate)
            {
                if (diskBytes + packet.Bytes.Length > 4194304 || disk.Count >= 4096)
                    throw new ReceiveQueueFullException("日志写入队列已满，已停止通信，末尾收发记录可能不完整。");
                disk.Enqueue(packet);
                diskBytes += packet.Bytes.Length;
                System.Threading.Monitor.PulseAll(gate);
            }
            Display(packet);
        }

        void ReadLoop()
        {
            try
            {
                while (!stopping)
                {
                    SerialPacket tx = null;
                    lock (gate) if (sends.Count > 0) { tx = sends.Dequeue(); sendBytes -= tx.Bytes.Length; }
                    if (tx != null)
                    {
                        port.Write(tx.Bytes, 0, tx.Bytes.Length);
                        // Timestamp the completed write, not the earlier UI request.
                        Record(new SerialPacket(tx.Bytes, tx.SentText));
                    }
                    int available = Math.Min(port.BytesToRead, 16384);
                    if (available == 0) { System.Threading.Thread.Sleep(5); continue; }
                    byte[] bytes = new byte[available];
                    int read = port.Read(bytes, 0, bytes.Length);
                    if (read != bytes.Length) Array.Resize(ref bytes, read);
                    Record(new SerialPacket(bytes));
                }
            }
            catch (Exception ex)
            {
                // 仅串口读写异常标记为掉线；日志/缓存错误不触发自动重连。
                if (!(ex is ReceiveQueueFullException)) portLost = true;
                Fail(ex);
            }
            finally
            {
                try { port.Dispose(); } catch (Exception ex) { Fail(ex); }
                readerDone = true;
                lock (gate) System.Threading.Monitor.PulseAll(gate);
            }
        }
        void WriteLoop()
        {
            bool started = false;
            try
            {
                using (var archive = new SessionLogArchive(root, () => DateTime.Now))
                {
                    archive.StartSession();
                    new System.Threading.Thread(ReadLoop) { IsBackground = true, Name = "SerialCom receive" }.Start();
                    started = true;
                    var flushClock = Stopwatch.StartNew();
                    while (true)
                    {
                        SerialPacket packet = null;
                        lock (gate)
                        {
                            if (disk.Count == 0 && !readerDone) System.Threading.Monitor.Wait(gate, 100);
                            if (disk.Count > 0) { packet = disk.Dequeue(); diskBytes -= packet.Bytes.Length; }
                            else if (readerDone) break;
                        }
                        if (packet != null)
                        {
                            if (packet.SentText == null) archive.Write(packet.Bytes, packet.Timestamp);
                            else archive.WriteSent(packet.SentText, packet.Timestamp, logEncoding);
                        }
                        if (flushClock.ElapsedMilliseconds >= 1000) { archive.Flush(); flushClock.Restart(); }
                    }
                    archive.Flush();
                }
            }
            catch (Exception ex) { Fail(ex); }
            finally
            {
                Stop();
                if (!started) { try { port.Dispose(); } catch (Exception ex) { Fail(ex); } }
                else { lock (gate) while (!readerDone) System.Threading.Monitor.Wait(gate, 100); }
                done = true;
            }
        }
    }

    // Each successful port connection fixes its folder and files until disconnect.
    // Add line timestamps without decoding or filtering the received payload.
    sealed class SessionLogArchive : IDisposable
    {
        readonly string root;
        readonly Func<DateTime> clock;
        FileStream received;
        bool atLineStart;
        byte pendingNewline;
        bool dirty;

        internal SessionLogArchive(string root, Func<DateTime> clock)
        {
            this.root = root;
            this.clock = clock;
        }

        internal void StartSession()
        {
            Dispose();
            DateTime opened = clock();
            string session = opened.ToString("HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture);
            string folder = Path.Combine(root, opened.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(folder);
            try
            {
                string path = Path.Combine(folder, session + ".log");
                received = Open(path);
                // A reconnect in the same second must not join two partial lines.
                if (received.Length > 0)
                {
                    using (var previous = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        previous.Seek(-1, SeekOrigin.End);
                        int last = previous.ReadByte();
                        if (last != '\r' && last != '\n')
                        {
                            byte[] newline = Encoding.ASCII.GetBytes(Environment.NewLine);
                            received.Write(newline, 0, newline.Length);
                            dirty = true;
                        }
                    }
                }
                atLineStart = true;
                pendingNewline = 0;
            }
            catch { Dispose(); throw; }
        }

        static FileStream Open(string path)
        {
            return new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 65536, FileOptions.SequentialScan);
        }

        internal void WriteSent(string text, DateTime timestamp, Encoding encoding)
        {
            if (received == null) throw new IOException("日志会话尚未打开。");
            string prefix = "[" + timestamp.ToString("HH:mm:ss.fff",
                System.Globalization.CultureInfo.InvariantCulture) + "]<- ";
            // Keep each command on one line, even after a device prompt without a newline.
            string command = text.Replace("\r", "\\r").Replace("\n", "\\n");
            byte[] line = encoding.GetBytes((atLineStart ? "" : Environment.NewLine)
                + prefix + command + Environment.NewLine);
            received.Write(line, 0, line.Length);
            atLineStart = true;
            pendingNewline = 0;
            dirty = true;
        }

        internal void Write(byte[] bytes)
        { Write(bytes, clock()); }

        internal void Write(byte[] bytes, DateTime timestamp)
        {
            if (received == null) throw new IOException("日志会话尚未打开。");
            byte[] prefix = null;
            int start = 0;
            for (int i = 0; i < bytes.Length; i++)
            {
                byte value = bytes[i];
                bool newline = value == '\r' || value == '\n';
                // Keep CRLF / LFCR together, even across separate reads.
                if (pendingNewline != 0 && newline && value != pendingNewline)
                {
                    pendingNewline = 0;
                    continue;
                }
                pendingNewline = 0;
                if (atLineStart)
                {
                    if (i > start) received.Write(bytes, start, i - start);
                    if (prefix == null)
                        prefix = Encoding.ASCII.GetBytes("[" + timestamp.ToString("HH:mm:ss.fff",
                            System.Globalization.CultureInfo.InvariantCulture) + "]-> ");
                    received.Write(prefix, 0, prefix.Length);
                    start = i;
                    atLineStart = false;
                }
                if (newline)
                {
                    atLineStart = true;
                    pendingNewline = value;
                }
            }
            if (bytes.Length > start) received.Write(bytes, start, bytes.Length - start);
            dirty |= bytes.Length > 0;
        }

        internal void Flush()
        {
            if (received != null && dirty) { received.Flush(true); dirty = false; }
        }

        public void Dispose()
        {
            FileStream rx = received;
            received = null;
            if (rx != null) { try { if (dirty) rx.Flush(true); } finally { dirty = false; rx.Dispose(); } }
        }
    }

    sealed class KeywordRule
    {
        public readonly string Text;
        public bool Enabled;
        public KeywordRule(string text, bool enabled) { Text = text; Enabled = enabled; }
    }

    static class KeywordRules
    {
        public static string[] Parse(string text)
        {
            return text.Split(new[] { '|', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(word => word.Trim()).Where(word => word.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        }

        public static string Expression(IEnumerable<KeywordRule> rules)
        {
            return string.Join(" | ", rules.Where(rule => rule.Enabled).Select(rule => rule.Text));
        }

        public static void Sync(List<KeywordRule> rules, string expression)
        {
            string[] active = Parse(expression);
            rules.RemoveAll(rule => rule.Enabled && !active.Contains(rule.Text));
            foreach (string text in active)
            {
                KeywordRule rule = rules.FirstOrDefault(item => item.Text == text);
                if (rule == null) rules.Add(new KeywordRule(text, true));
                else rule.Enabled = true;
            }
        }

    }

    enum SendEnding { None, CR, CRLF, LF, LFCR }

    static class SerialData
    {
        public static string ToHex(byte[] bytes) { return ToHexSlice(bytes, 0, bytes.Length); }
        internal static string ToHexSlice(byte[] bytes, int offset, int count)
        {
            if (count == 0) return "";
            const string digits = "0123456789ABCDEF";
            var chars = new char[count * 3 - 1];
            for (int i = 0; i < count; i++)
            {
                byte value = bytes[offset + i];
                chars[i * 3] = digits[value >> 4]; chars[i * 3 + 1] = digits[value & 15];
                if (i + 1 < count) chars[i * 3 + 2] = ' ';
            }
            return new string(chars);
        }

        public static bool TryBuildPayload(string text, bool hex, SendEnding ending, out byte[] bytes, out string error)
        {
            return TryBuildPayload(text, hex, ending, Encoding.UTF8, out bytes, out error);
        }

        public static bool TryBuildPayload(string text, bool hex, SendEnding ending, Encoding encoding, out byte[] bytes, out string error)
        {
            error = null;
            bytes = null;
            if (!Enum.IsDefined(typeof(SendEnding), ending)) { error = "请选择有效的发送结束符。"; return false; }
            if (hex)
            {
                if (!TryBuildPayload(text, true, out bytes, out error)) return false;
            }
            else
            {
                try { bytes = StrictEncoding(encoding).GetBytes(text); }
                catch (EncoderFallbackException) { error = "内容包含当前编码无法表示的字符，请更换编码或修改内容。"; return false; }
            }
            int length = bytes.Length;
            if (ending != SendEnding.None)
            {
                Array.Resize(ref bytes, length + (ending == SendEnding.CR || ending == SendEnding.LF ? 1 : 2));
                bytes[length] = ending == SendEnding.LF || ending == SendEnding.LFCR ? (byte)0x0A : (byte)0x0D;
                if (ending == SendEnding.CRLF) bytes[length + 1] = 0x0A;
                if (ending == SendEnding.LFCR) bytes[length + 1] = 0x0D;
            }
            return true;
        }

        public static bool TryConvertInput(string text, bool toHex, out string converted, out string error)
        {
            return TryConvertInput(text, toHex, Encoding.UTF8, out converted, out error);
        }

        static Encoding StrictEncoding(Encoding encoding)
        {
            return Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }

        public static bool TryConvertInput(string text, bool toHex, Encoding encoding, out string converted, out string error)
        {
            converted = text;
            error = null;
            if (text.Length == 0) return true;
            if (toHex)
            {
                byte[] encoded;
                if (!TryBuildPayload(text, false, SendEnding.None, encoding, out encoded, out error)) return false;
                converted = ToHex(encoded);
                return true;
            }
            byte[] bytes;
            if (!TryBuildPayload(text, true, out bytes, out error)) return false;
            try
            {
                string decoded = StrictEncoding(encoding).GetString(bytes);
                if (decoded.Any(char.IsControl))
                {
                    error = "内容含有换行或不可显示的控制字节，已保持 HEX 模式，避免内容丢失。";
                    return false;
                }
                converted = decoded;
                return true;
            }
            catch (DecoderFallbackException)
            {
                error = "这些字节不是当前编码的有效文本，已保持 HEX 模式，避免内容丢失。";
                return false;
            }
        }

        public static bool TryBuildPayload(string text, bool hex, out byte[] bytes, out string error)
        {
            bytes = null;
            error = null;
            if (!hex) { bytes = Encoding.UTF8.GetBytes(text + "\r\n"); return true; }
            if (string.IsNullOrWhiteSpace(text)) { error = "请输入 HEX 字节，例如 01 02 FF。"; return false; }
            var result = new List<byte>();
            foreach (string part in Regex.Split(text.Trim(), @"\s+"))
            {
                if (part.Length % 2 != 0)
                {
                    error = "HEX 格式错误：每个字节需要两位，例如 01 02 FF 或 0102FF。";
                    return false;
                }
                for (int i = 0; i < part.Length; i += 2)
                {
                    byte value;
                    if (!byte.TryParse(part.Substring(i, 2), System.Globalization.NumberStyles.AllowHexSpecifier,
                        System.Globalization.CultureInfo.InvariantCulture, out value))
                    {
                        error = "HEX 格式错误：仅支持 0–9、A–F 和空白分隔符。";
                        return false;
                    }
                    result.Add(value);
                }
            }
            bytes = result.ToArray();
            return true;
        }
    }

    sealed class SentCommand
    {
        public readonly string Text;
        public readonly bool Hex;
        public readonly SendEnding Ending;
        public SentCommand(string text, bool hex) : this(text, hex, hex ? SendEnding.None : SendEnding.CRLF) { }
        public SentCommand(string text, bool hex, SendEnding ending) { Text = text; Hex = hex; Ending = ending; }
    }

    sealed class SerialSettings
    {
        internal static readonly int[] LogRamChoices = { 8, 16, 32, 64, 128, 256 };
        public int LogRamMB = 16;
        public string Theme = "System";
        public string TextEncodingName = "UTF-8";
        public Encoding TextEncoding { get { return TextEncodingName == "GBK" ? Encoding.GetEncoding(936) : Encoding.UTF8; } }
        internal static readonly string SettingsFile = Path.Combine(StoragePaths.Root, "SerialCom.ini");
        static readonly string PortableSettingsFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SerialCom.ini");
        static readonly string PreviousSettingsFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SerialLog.ini");
        static readonly string LegacySettingsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KuyiSerialLog", "serial.txt");
        static readonly int[] DefaultRates = { 9600, 115200, 460800, 921600, 1000000, 2000000, 3000000 };
        static readonly int[] PreviousDefaultRates = { 110, 150, 300, 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400, 256000, 460800, 576000, 921600, 1000000, 2000000, 3000000 };

        public List<int> BaudPresets { get; set; }
        public Parity Parity { get; set; }
        public int DataBits { get; set; }
        public StopBits StopBits { get; set; }
        public Handshake Handshake { get; set; }
        public string FilterText = "", CollapseText = "", SendText = "", PortName = "";
        public bool ShowTime = true, Maximized, HexDisplay, HexSend;
        public int SendIntervalMs;
        public int CurrentBaud, WindowWidth = 1060, WindowHeight = 710;
        public List<SentCommand> SendHistory = new List<SentCommand>();
        public List<KeywordRule> FilterRules = new List<KeywordRule>(), CollapseRules = new List<KeywordRule>();
        public SendEnding LineEnding = SendEnding.CRLF;

        public void RememberCommand(string text, bool hex, SendEnding ending)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (hex)
            {
                byte[] bytes; string error;
                if (!SerialData.TryBuildPayload(text, true, out bytes, out error)) return;
                text = SerialData.ToHex(bytes);
            }
            SendHistory.RemoveAll(command => command.Hex == hex && command.Text == text && command.Ending == ending);
            SendHistory.Insert(0, new SentCommand(text, hex, ending));
            if (SendHistory.Count > 50) SendHistory.RemoveRange(50, SendHistory.Count - 50);
        }

        public static SerialSettings Defaults()
        {
            return new SerialSettings
            {
                CurrentBaud = 921600,
                BaudPresets = new List<int>(DefaultRates),
                Parity = Parity.None,
                DataBits = 8,
                StopBits = StopBits.One,
                Handshake = Handshake.None
            };
        }

        public static SerialSettings Load(string source = null)
        {
            SerialSettings settings = Defaults();
            bool endingLoaded = false;
            bool currentBaudLoaded = false;
            int legacyBaud = settings.CurrentBaud;
            try
            {
                if (source == null) source = File.Exists(SettingsFile) ? SettingsFile :
                    File.Exists(PortableSettingsFile) ? PortableSettingsFile :
                    File.Exists(PreviousSettingsFile) ? PreviousSettingsFile : LegacySettingsFile;
                foreach (string line in File.ReadAllLines(source, Encoding.UTF8))
                {
                    int separator = line.IndexOf('=');
                    if (separator <= 0) continue;
                    string key = line.Substring(0, separator).Trim();
                    string value = line.Substring(separator + 1).Trim();
                    int number;
                    bool flag;
                    if (key == "baud" && int.TryParse(value, out number) && number > 0) legacyBaud = number;
                    else if (key == "presets")
                    {
                        List<int> parsed = ParseRates(value);
                        if (parsed.Count > 0) settings.BaudPresets = parsed;
                    }
                    else if (key == "dataBits" && int.TryParse(value, out number) && number >= 5 && number <= 8) settings.DataBits = number;
                    else if (key == "logRamMB" && int.TryParse(value, out number) && LogRamChoices.Contains(number)) settings.LogRamMB = number;
                    else if (key == "theme" && (value == "System" || value == "Light" || value == "Dark")) settings.Theme = value;
                    else if (key == "textEncoding" && (value == "UTF-8" || value == "GBK")) settings.TextEncodingName = value;
                    else if (key == "parity")
                    {
                        Parity parsed;
                        if (TryParseEnum(value, out parsed)) settings.Parity = parsed;
                    }
                    else if (key == "stopBits")
                    {
                        StopBits parsed;
                        if (TryParseEnum(value, out parsed) && parsed != StopBits.None) settings.StopBits = parsed;
                    }
                    else if (key == "handshake")
                    {
                        Handshake parsed;
                        if (TryParseEnum(value, out parsed)) settings.Handshake = parsed;
                    }
                    else if (key == "filter") settings.FilterText = Decode(line.Substring(separator + 1));
                    else if (key == "collapse") settings.CollapseText = Decode(line.Substring(separator + 1));
                    else if (key == "filterRule" || key == "collapseRule")
                    {
                        string entry = line.Substring(separator + 1);
                        if (entry.StartsWith("1:") || entry.StartsWith("0:"))
                        {
                            string word = Decode(entry.Substring(2));
                            var rules = key == "filterRule" ? settings.FilterRules : settings.CollapseRules;
                            if (!string.IsNullOrWhiteSpace(word) && !rules.Any(rule => rule.Text == word))
                                rules.Add(new KeywordRule(word, entry[0] == '1'));
                        }
                    }
                    else if (key == "send") settings.SendText = Decode(line.Substring(separator + 1));
                    else if (key == "sendIntervalMs" && int.TryParse(value, out number) && number >= 0 && number <= 3600000) settings.SendIntervalMs = number;
                    else if (key == "sendEnding")
                    {
                        SendEnding parsed;
                        if (TryParseEnum(value, out parsed)) { settings.LineEnding = parsed; endingLoaded = true; }
                    }
                    else if (key == "history2" && settings.SendHistory.Count < 50)
                    {
                        string[] entry = line.Substring(separator + 1).Split(new[] { ':' }, 3);
                        SendEnding ending;
                        if (entry.Length == 3 && (entry[0] == "T" || entry[0] == "H") && TryParseEnum(entry[1], out ending))
                        {
                            string command = Decode(entry[2]);
                            if (!string.IsNullOrWhiteSpace(command)) settings.SendHistory.Add(new SentCommand(command, entry[0] == "H", ending));
                        }
                    }
                    else if (key == "history" && settings.SendHistory.Count < 50)
                    {
                        string entry = line.Substring(separator + 1);
                        if (entry.StartsWith("T:") || entry.StartsWith("H:"))
                        {
                            string command = Decode(entry.Substring(2));
                            if (!string.IsNullOrWhiteSpace(command)) settings.SendHistory.Add(new SentCommand(command, entry[0] == 'H'));
                        }
                    }
                    else if (key == "port") settings.PortName = Decode(line.Substring(separator + 1));
                    else if (key == "showTime" && bool.TryParse(value, out flag)) settings.ShowTime = flag;
                    else if (key == "hexDisplay" && bool.TryParse(value, out flag)) settings.HexDisplay = flag;
                    else if (key == "hexSend" && bool.TryParse(value, out flag)) settings.HexSend = flag;
                    else if (key == "maximized" && bool.TryParse(value, out flag)) settings.Maximized = flag;
                    else if (key == "currentBaud" && int.TryParse(value, out number) && number > 0) { settings.CurrentBaud = number; currentBaudLoaded = true; }
                    else if (key == "windowWidth" && int.TryParse(value, out number) && number >= 854 && number <= 10000) settings.WindowWidth = number;
                    else if (key == "windowHeight" && int.TryParse(value, out number) && number >= 461 && number <= 10000) settings.WindowHeight = number;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            if (!endingLoaded) settings.LineEnding = settings.HexSend ? SendEnding.None : SendEnding.CRLF;
            if (settings.FilterRules.Count == 0) KeywordRules.Sync(settings.FilterRules, settings.FilterText);
            else settings.FilterText = KeywordRules.Expression(settings.FilterRules);
            if (settings.CollapseRules.Count == 0) KeywordRules.Sync(settings.CollapseRules, settings.CollapseText);
            else settings.CollapseText = KeywordRules.Expression(settings.CollapseRules);
            if (settings.BaudPresets.SequenceEqual(PreviousDefaultRates))
                settings.BaudPresets = new List<int>(DefaultRates);
            if (!currentBaudLoaded) settings.CurrentBaud = legacyBaud;
            if (!settings.BaudPresets.Contains(settings.CurrentBaud))
                settings.BaudPresets.Insert(0, settings.CurrentBaud);
            return settings;
        }

        public void NormalizeBaudSelection()
        {
            if (!BaudPresets.Contains(CurrentBaud)) CurrentBaud = BaudPresets[0];
        }

        public void Save()
        {
            Directory.CreateDirectory(StoragePaths.Root);
            string temporary = SettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, "; SerialCom 配置，自动保存。\n" + Serialize(), new UTF8Encoding(true));
                if (File.Exists(SettingsFile)) File.Replace(temporary, SettingsFile, null);
                else File.Move(temporary, SettingsFile);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal string Serialize()
        {
            return string.Join("\n", new[]
                {
                "logRamMB=" + LogRamMB,
                "theme=" + Theme,
                "textEncoding=" + TextEncodingName,
                "presets=" + string.Join(",", BaudPresets),
                "parity=" + Parity,
                "dataBits=" + DataBits,
                "stopBits=" + StopBits,
                "handshake=" + Handshake,
                "currentBaud=" + CurrentBaud,
                "port=" + Encode(PortName),
                "filter=" + Encode(FilterText),
                "collapse=" + Encode(CollapseText),
                "send=" + Encode(SendText),
                "sendIntervalMs=" + SendIntervalMs,
                "showTime=" + ShowTime,
                "hexDisplay=" + HexDisplay,
                "hexSend=" + HexSend,
                "sendEnding=" + LineEnding,
                "windowWidth=" + WindowWidth,
                "windowHeight=" + WindowHeight,
                "maximized=" + Maximized
                }.Concat(SendHistory.Take(50).Select(command => "history2=" + (command.Hex ? "H:" : "T:") + command.Ending + ":" + Encode(command.Text)))
                .Concat(FilterRules.Select(rule => "filterRule=" + (rule.Enabled ? "1:" : "0:") + Encode(rule.Text)))
                .Concat(CollapseRules.Select(rule => "collapseRule=" + (rule.Enabled ? "1:" : "0:") + Encode(rule.Text))));
        }

        static string Encode(string text)
        {
            return text.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n");
        }

        static string Decode(string text)
        {
            var result = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length)
                {
                    char next = text[i + 1];
                    if (next == 'n' || next == 'r' || next == '\\')
                    {
                        result.Append(next == 'n' ? '\n' : next == 'r' ? '\r' : '\\');
                        i++;
                        continue;
                    }
                }
                result.Append(text[i]);
            }
            return result.ToString();
        }

        public void CopyViewFrom(SerialSettings other)
        {
            FilterText = other.FilterText; CollapseText = other.CollapseText;
            FilterRules = other.FilterRules.Select(rule => new KeywordRule(rule.Text, rule.Enabled)).ToList();
            CollapseRules = other.CollapseRules.Select(rule => new KeywordRule(rule.Text, rule.Enabled)).ToList();
            SendText = other.SendText; PortName = other.PortName;
            ShowTime = other.ShowTime;
            HexDisplay = other.HexDisplay; HexSend = other.HexSend;
            LineEnding = other.LineEnding;
            SendHistory = new List<SentCommand>(other.SendHistory);
            CurrentBaud = other.CurrentBaud;
            WindowWidth = other.WindowWidth; WindowHeight = other.WindowHeight; Maximized = other.Maximized;
        }

        public void CopyFrom(SerialSettings other)
        {
            LogRamMB = other.LogRamMB;
            Theme = other.Theme;
            TextEncodingName = other.TextEncodingName;
            BaudPresets = new List<int>(other.BaudPresets);
            Parity = other.Parity;
            DataBits = other.DataBits;
            StopBits = other.StopBits;
            Handshake = other.Handshake;
        }

        public static List<int> ParseRates(string value)
        {
            var rates = new List<int>();
            foreach (string part in value.Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int rate;
                if (!int.TryParse(part, out rate) || rate <= 0) return new List<int>();
                if (!rates.Contains(rate)) rates.Add(rate);
            }
            return rates;
        }

        static bool TryParseEnum<T>(string value, out T result) where T : struct
        {
            return Enum.TryParse<T>(value, true, out result) && Enum.IsDefined(typeof(T), result);
        }
    }

    sealed class SerialSettingsDialog : Form
    {
        readonly TextBox presetsText = new TextBox { BorderStyle = BorderStyle.None, Dock = DockStyle.Fill };
        readonly ComboBox parity = new ThemeCombo();
        readonly ComboBox dataBits = new ThemeCombo();
        readonly ComboBox stopBits = new ThemeCombo();
        readonly ComboBox handshake = new ThemeCombo();
        readonly ComboBox logRam = new ThemeCombo { AccessibleName = "日志 RAM 缓存" };
        readonly ComboBox textEncoding = new ThemeCombo { AccessibleName = "编码方式" };
        readonly ComboBox theme = new ThemeCombo { AccessibleName = "主题" };
        public event EventHandler ThemeChanged;
        public string SelectedTheme { get { return theme.SelectedIndex == 2 ? "Dark" : theme.SelectedIndex == 1 ? "Light" : "System"; } }
        public SerialSettings Settings { get; private set; }

        public SerialSettingsDialog(SerialSettings current)
        {
            Text = "串口设置";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 10);
            BackColor = Palette.Canvas;
            ForeColor = Palette.Ink;
            ClientSize = new Size(520, 576);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20, 16, 20, 14), ColumnCount = 2, RowCount = 10 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 8; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            presetsText.Text = string.Join(", ", current.BaudPresets);
            presetsText.AccessibleName = "波特率预设，以逗号分隔";
            var presetInput = new ThemeInput(presetsText) { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
            AddRow(layout, 0, "波特率预设", presetInput);

            parity.Items.AddRange(new object[] { "无 (None)", "奇 (Odd)", "偶 (Even)", "标记 (Mark)", "空格 (Space)" });
            parity.SelectedIndex = (int)current.Parity;
            dataBits.Items.AddRange(new object[] { 5, 6, 7, 8 });
            dataBits.SelectedItem = current.DataBits;
            stopBits.Items.AddRange(new object[] { "1", "1.5", "2" });
            stopBits.SelectedIndex = current.StopBits == StopBits.One ? 0 : current.StopBits == StopBits.OnePointFive ? 1 : 2;
            handshake.Items.AddRange(new object[] { "无 (None)", "软件 (XON/XOFF)", "硬件 (RTS/CTS)", "硬件 + 软件" });
            handshake.SelectedIndex = (int)current.Handshake;
            AddRow(layout, 1, "奇偶校验", parity);
            AddRow(layout, 2, "数据位", dataBits);
            AddRow(layout, 3, "停止位", stopBits);
            AddRow(layout, 4, "流控", handshake);
            foreach (int mb in SerialSettings.LogRamChoices) logRam.Items.Add(mb + " MB" + (mb == 16 ? "（默认）" : ""));
            logRam.SelectedIndex = Array.IndexOf(SerialSettings.LogRamChoices, current.LogRamMB);
            AddRow(layout, 5, "日志 RAM", logRam);
            textEncoding.Items.AddRange(new object[] { "UTF-8", "GBK" });
            textEncoding.SelectedItem = current.TextEncodingName;
            AddRow(layout, 6, "编码方式", textEncoding);
            theme.Items.AddRange(new object[] { "跟随系统", "浅色", "深色" });
            theme.SelectedIndex = current.Theme == "Dark" ? 2 : current.Theme == "Light" ? 1 : 0;
            AddRow(layout, 7, "主题", theme);
            var cacheNote = new Label { Dock = DockStyle.Fill, Text = "RAM 为文本与 HEX 缓存合计估算预算，各占一半；不含程序及界面内存，保存后立即生效。原始日志不受 RAM 限制。\n编码需与设备一致，用于文本收发及读取原始日志。\n连接期间修改编码，下次连接生效。", AutoSize = false };
            layout.Controls.Add(cacheNote, 0, 8);
            layout.SetColumnSpan(cacheNote, 2);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(0, 7, 0, 0) };
            var save = new LogButton("保存", true) { Width = 84 };
            var cancel = new LogButton("取消", false) { Width = 84, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(save);
            layout.Controls.Add(buttons, 0, 9);
            layout.SetColumnSpan(buttons, 2);
            Controls.Add(layout);
            MonitorWindow.ApplyColors(this, Palette.Canvas);
            Shown += (s, e) => Palette.TitleBar(this);
            theme.SelectedIndexChanged += (s, e) =>
            {
                var handler = ThemeChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            };

            save.Click += (s, e) => SaveSettings();
            AcceptButton = save;
            CancelButton = cancel;
        }

        internal void ApplyTheme()
        {
            BackColor = Palette.Canvas;
            ForeColor = Palette.Ink;
            MonitorWindow.ApplyColors(this, Palette.Canvas);
            Palette.TitleBar(this);
            Invalidate(true);
        }

        static void AddRow(TableLayoutPanel layout, int row, string label, Control control)
        {
            layout.Controls.Add(new Label
            {
                Text = label,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Palette.Muted,
                Margin = new Padding(0, 0, 8, 0)
            }, 0, row);
            control.Dock = DockStyle.None;
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            control.Margin = new Padding(0, 4, 0, 4);
            layout.Controls.Add(control, 1, row);
        }

        void SaveSettings()
        {
            List<int> rates = SerialSettings.ParseRates(presetsText.Text);
            if (rates.Count == 0)
            {
                MessageBox.Show(this, "请输入至少一个有效的正整数波特率，用逗号分隔。", "波特率预设无效",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Settings = new SerialSettings
            {
                BaudPresets = rates,
                Parity = (Parity)parity.SelectedIndex,
                DataBits = (int)dataBits.SelectedItem,
                StopBits = stopBits.SelectedIndex == 0 ? StopBits.One : stopBits.SelectedIndex == 1 ? StopBits.OnePointFive : StopBits.Two,
                Handshake = (Handshake)handshake.SelectedIndex,
                LogRamMB = SerialSettings.LogRamChoices[logRam.SelectedIndex],
                Theme = SelectedTheme,
                TextEncodingName = (string)textEncoding.SelectedItem
            };
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    sealed class LogOutput : RichTextBox
    {
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        static extern IntPtr SendPoint(IntPtr hwnd, uint message, IntPtr wParam, ref Point point);
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool RedrawWindow(IntPtr hwnd, IntPtr updateRect, IntPtr updateRegion, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        struct ScrollInfo
        {
            public uint Size, Mask;
            public int Min, Max;
            public uint Page;
            public int Position, TrackPosition;
        }
        [DllImport("user32.dll")]
        static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref ScrollInfo info);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetWindowStyle(IntPtr hwnd, int index);

        public event EventHandler UserScrolled;
        bool updating;

        internal void ApplyInk(Color color)
        {
            if (ForeColor == color) return;
            if (!IsHandleCreated || TextLength == 0) { ForeColor = color; return; }

            int start = SelectionStart;
            int length = SelectionLength;
            Point scroll = Point.Empty;
            SendPoint(Handle, 0x4DD, IntPtr.Zero, ref scroll); // EM_GETSCROLLPOS
            ForeColor = color;
            SelectAll();
            SelectionColor = color;
            Select(start, length);
            SendPoint(Handle, 0x4DE, IntPtr.Zero, ref scroll); // EM_SETSCROLLPOS
            ClearUndo();
        }

        public void AppendLogText(string text, bool followTail = true)
        {
            if (text.Length == 0) return;
            UpdateLog(text, false, followTail);
        }

        public void ReplaceLogText(string text, bool followTail = true)
        {
            UpdateLog(text, true, followTail);
        }

        public void AppendPreservingView(string text)
        {
            AppendLogText(text, false);
        }

        public void ScrollToLogEnd()
        {
            bool wasUpdating = updating;
            updating = true;
            try
            {
                Select(TextLength, 0);
                ScrollToCaret();
                SendMessage(Handle, 0x0115, new IntPtr(7), IntPtr.Zero); // SB_BOTTOM
            }
            finally { updating = wasUpdating; }
        }

        void UpdateLog(string text, bool replace, bool followTail)
        {
            int selectionStart = SelectionStart;
            int selectionLength = SelectionLength;
            Point scrollPosition = Point.Empty;
            IntPtr hwnd = Handle;
            if (!followTail) SendPoint(hwnd, 0x4DD, IntPtr.Zero, ref scrollPosition);
            // WM_SETREDRAW affects native visibility; do not send it to a hidden control.
            bool suspendRedraw = Visible;
            updating = true;
            if (suspendRedraw) SendMessage(hwnd, 0x000B, IntPtr.Zero, IntPtr.Zero);
            try
            {
                int start = replace ? 0 : TextLength;
                if (replace) Text = text;
                else
                {
                    Select(start, 0);
                    SelectedText = text;
                }
                // Format only the new range, while selection highlights are not painted.
                Select(start, TextLength - start);
                SelectionFont = Font;
                SelectionColor = ForeColor;
                if (followTail)
                {
                    Select(TextLength, 0);
                    ScrollToCaret();
                }
                else
                {
                    int restoredStart = Math.Min(selectionStart, TextLength);
                    Select(restoredStart, Math.Min(selectionLength, TextLength - restoredStart));
                    SendPoint(hwnd, 0x4DE, IntPtr.Zero, ref scrollPosition);
                }
                ClearUndo();
            }
            finally
            {
                if (suspendRedraw)
                {
                    SendMessage(hwnd, 0x000B, new IntPtr(1), IntPtr.Zero);
                    if (followTail) ScrollToLogEnd();
                    // Repaint content and scrollbars together, without erasing the background
                    // or forcing a synchronous paint between serial batches.
                    RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0080 | 0x0400);
                }
                updating = false;
            }
        }

        public void CheckScrollPosition()
        {
            if (IsDisposed || !IsHandleCreated || updating) return;
            EventHandler handler = UserScrolled;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        public bool IsAtBottom
        {
            get
            {
                if (!IsHandleCreated || TextLength == 0) return true;
                if ((GetWindowStyle(Handle, -16) & 0x00200000) == 0) return true; // No WS_VSCROLL.
                var info = new ScrollInfo { Size = (uint)Marshal.SizeOf(typeof(ScrollInfo)), Mask = 0x0001 | 0x0002 | 0x0004 };
                if (!GetScrollInfo(Handle, 1, ref info)) return false;
                int bottom = Math.Max(info.Min, info.Max - (int)info.Page + 1);
                // RichEdit can leave a few pixels of bottom padding after ScrollToCaret.
                return info.Position >= bottom - 4;
            }
        }

        protected override void WndProc(ref Message message)
        {
            bool scrollInput = message.Msg == 0x0115 || message.Msg == 0x020A;
            if (message.Msg == 0x0100)
            {
                int key = message.WParam.ToInt32();
                scrollInput = key == 0x21 || key == 0x22 || key == 0x23 || key == 0x24 || key == 0x26 || key == 0x28;
            }

            base.WndProc(ref message);
            if (scrollInput && !updating) CheckScrollPosition();
        }

    }

    sealed class LogLine
    {
        string text;
        byte[] raw;
        internal readonly int TextLength;
        public string Text
        {
            get { if (text == null) { text = SerialData.ToHex(raw); raw = null; } return text; }
        }
        public readonly DateTime Timestamp;
        public readonly string Direction;

        public LogLine(string text, DateTime timestamp, string direction)
        {
            this.text = text;
            TextLength = text.Length;
            Timestamp = timestamp;
            Direction = direction;
        }
        public LogLine(byte[] bytes, int offset, int count, DateTime timestamp, string direction)
        {
            raw = new byte[count];
            Buffer.BlockCopy(bytes, offset, raw, 0, count);
            TextLength = count == 0 ? 0 : count * 3 - 1;
            Timestamp = timestamp;
            Direction = direction;
        }
    }

    sealed class LogHistory
    {
        const int LineLimit = 8000;
        long budget = 8 * 1048576L;
        static readonly Regex Ansi = new Regex(@"\x1B\[[0-?]*[ -/]*[@-~]");
        readonly LinkedList<LogLine> lines = new LinkedList<LogLine>();
        readonly StringBuilder pending = new StringBuilder();
        bool truncated;
        long estimatedBytes;
        public long EstimatedBytes { get { return estimatedBytes; } }

        // Conservative allowance for a LogLine, its UTF-16 string, alignment and
        // queue references. This is a cache estimate, not a process working-set cap.
        static long Cost(LogLine line) { return 144L + ((line.TextLength * 2L + 7) / 8 * 8); }

        public void SetBudget(long bytes)
        {
            if (bytes <= 0) throw new ArgumentOutOfRangeException("bytes");
            budget = bytes;
            Trim(line => { });
        }

        void Trim(Action<LogLine> evicted)
        {
            while (estimatedBytes > budget && lines.Count > 0)
            {
                LogLine removed = lines.First.Value;
                lines.RemoveFirst();
                estimatedBytes -= Cost(removed);
                evicted(removed);
            }
        }

        public int Count { get { return lines.Count; } }
        public IEnumerable<LogLine> Lines { get { return lines; } }
        public IEnumerable<LogLine> NewestFirst
        {
            get { for (var node = lines.Last; node != null; node = node.Previous) yield return node.Value; }
        }
        public void ResetPending() { pending.Clear(); truncated = false; }

        public int Accept(string chunk, string direction, Action<LogLine> completed, Action<LogLine> evicted)
        {
            int count = 0;
            foreach (char ch in chunk)
            {
                if (ch == '\r' || ch == '\n')
                {
                    if (pending.Length == 0) continue;
                    string text = Ansi.Replace(pending.ToString(), "");
                    if (truncated) text += " …（单行已截断）";
                    pending.Clear();
                    truncated = false;
                    if (text.Length == 0) continue;
                    Add(new LogLine(text, DateTime.Now, direction), completed, evicted);
                    count++;
                }
                else if (ch != '\0')
                {
                    if (pending.Length < LineLimit) pending.Append(ch);
                    else truncated = true;
                }
            }
            return count;
        }

        public void Add(LogLine line, Action<LogLine> added, Action<LogLine> evicted)
        {
            lines.AddLast(line);
            estimatedBytes += Cost(line);
            added(line);
            Trim(evicted);
        }

        public void Clear()
        {
            lines.Clear();
            pending.Clear();
            truncated = false;
            estimatedBytes = 0;
        }

        public static bool Matches(string line, string filter)
        {
            return line.IndexOf(filter, StringComparison.Ordinal) >= 0;
        }
    }

    static class Palette
    {
        internal static bool Dark;
        internal static void SetTheme(string theme)
        {
            bool systemDark = false;
            if (theme == "System")
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                        systemDark = key != null && Convert.ToInt32(key.GetValue("AppsUseLightTheme", 1)) == 0;
                }
                catch { }
            }
            Dark = theme == "Dark" || (theme == "System" && systemDark);
        }
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        internal static void TitleBar(Form form)
        {
            try { int value = Dark ? 1 : 0; DwmSetWindowAttribute(form.Handle, 20, ref value, 4); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        public static Color Canvas { get { return Dark ? Color.FromArgb(20, 24, 32) : Color.FromArgb(243, 246, 252); } }
        public static Color Surface { get { return Dark ? Color.FromArgb(29, 35, 46) : Color.White; } }
        public static Color Input { get { return Dark ? Color.FromArgb(23, 29, 39) : Color.FromArgb(248, 250, 254); } }
        public static Color Ink { get { return Dark ? Color.FromArgb(229, 235, 245) : Color.FromArgb(23, 37, 62); } }
        public static Color Muted { get { return Dark ? Color.FromArgb(160, 175, 196) : Color.FromArgb(85, 104, 133); } }
        public static Color Edge { get { return Dark ? Color.FromArgb(57, 69, 88) : Color.FromArgb(210, 220, 237); } }
        public static Color Hover { get { return Dark ? Color.FromArgb(43, 56, 78) : Color.FromArgb(235, 241, 255); } }
        public static Color Disabled { get { return Dark ? Color.FromArgb(48, 57, 72) : Color.FromArgb(224, 230, 240); } }
        public static Color Error { get { return Dark ? Color.FromArgb(255, 139, 135) : Color.FromArgb(177, 54, 53); } }
    }

    sealed class KeywordInput : ThemeInput
    {
        readonly TextBox editor;
        readonly Button arrow;
        readonly List<KeywordRule> rules;
        readonly Action changed;
        readonly ContextMenuStrip menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = false };

        public KeywordInput(TextBox editor, string placeholder, List<KeywordRule> rules, Action changed) : base(editor, placeholder)
        {
            this.editor = editor; this.rules = rules; this.changed = changed;
            Padding = new Padding(10, 0, 42, 0);
            arrow = new CommandInput.HistoryArrow { AccessibleName = editor.AccessibleName + "关键词列表" };
            arrow.Click += (s, e) => ShowRules();
            Controls.Add(arrow);
            editor.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    KeywordRules.Sync(rules, editor.Text);
                    ApplyRules();
                }
                else if (e.KeyCode == Keys.F4 || (e.Alt && e.KeyCode == Keys.Down))
                {
                    e.SuppressKeyPress = true;
                    ShowRules();
                }
            };
            menu.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Delete) return;
                var item = menu.Items.OfType<CommandInput.HistoryMenuItem>().FirstOrDefault(row => row.Selected);
                if (item != null) { e.SuppressKeyPress = true; item.DeleteEntry(); }
            };
        }

        void ApplyRules()
        {
            editor.Text = KeywordRules.Expression(rules);
            changed();
        }

        void ShowRules()
        {
            KeywordRules.Sync(rules, editor.Text);
            while (menu.Items.Count > 0) menu.Items[0].Dispose();
            menu.Font = Font; menu.BackColor = Palette.Surface; menu.ForeColor = Palette.Ink;
            int width = Math.Min(800, Math.Max(300, Width));
            menu.MinimumSize = new Size(width + menu.Padding.Horizontal, 0);
            foreach (KeywordRule rule in rules)
            {
                KeywordRule entry = rule;
                var item = new CommandInput.HistoryMenuItem(entry.Text,
                    () => { menu.Close(); entry.Enabled = !entry.Enabled; ApplyRules(); },
                    () => { menu.Close(); rules.Remove(entry); ApplyRules(); })
                {
                    AutoSize = false, Size = new Size(width, Font.Height + 16),
                    ShowCheckbox = true, Checked = entry.Enabled, ToolTipText = entry.Text,
                    AccessibleDescription = "点击勾选或取消启用；右侧垃圾桶删除关键词。"
                };
                menu.Items.Add(item);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new ToolStripMenuItem("输入关键词，可以用|分割") { Enabled = false });
            menu.Show(this, new Point(0, Height));
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (arrow != null) arrow.SetBounds(Width - Padding.Right + 4, 4, Math.Max(20, Padding.Right - 12), Math.Max(1, Height - 8));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) menu.Dispose();
            base.Dispose(disposing);
        }
    }

    sealed class CommandInput : ThemeInput
    {
        readonly Button arrow;
        readonly HistoryMenu menu = new HistoryMenu { ShowImageMargin = false, ShowCheckMargin = false };
        readonly Func<IEnumerable<SentCommand>> commands;
        readonly Action<SentCommand> selected;
        readonly Action<SentCommand> deleted;

        public CommandInput(TextBox editor, Func<IEnumerable<SentCommand>> commands, Action<SentCommand> selected, Action<SentCommand> deleted)
            : base(editor, "输入命令，或从右侧下拉选择历史")
        {
            this.commands = commands;
            this.selected = selected;
            this.deleted = deleted;
            Padding = new Padding(10, 0, 42, 0);
            arrow = new HistoryArrow { AccessibleName = "发送历史", TabStop = true };
            arrow.Click += (s, e) => ShowHistory();
            Controls.Add(arrow);
            menu.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Delete) return;
                var item = menu.Items.OfType<HistoryMenuItem>().FirstOrDefault(candidate => candidate.Selected);
                if (item == null) return;
                e.SuppressKeyPress = true;
                item.DeleteEntry();
                menu.Close();
            };
            editor.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.F4 || (e.Alt && e.KeyCode == Keys.Down))
                {
                    e.SuppressKeyPress = true;
                    ShowHistory();
                }
            };
        }

        void ShowHistory()
        {
            while (menu.Items.Count > 0) menu.Items[0].Dispose();
            menu.Font = Font;
            menu.BackColor = Palette.Surface;
            menu.ForeColor = Palette.Ink;
            int width = Math.Min(800, Math.Max(300, Width));
            menu.MinimumSize = new Size(width + menu.Padding.Horizontal, 0);
            foreach (SentCommand command in commands())
            {
                SentCommand entry = command;
                string preview = entry.Text.Replace("\r", "\\r").Replace("\n", "\\n");
                if (preview.Length > 90) preview = preview.Substring(0, 90) + "…";
                var item = new HistoryMenuItem("[" + (entry.Hex ? "HEX" : "文本") + "]  " + preview,
                    () => { menu.Close(); selected(entry); }, () => { menu.Close(); deleted(entry); })
                {
                    AutoSize = false, Size = new Size(width, Font.Height + 16),
                    TextAlign = ContentAlignment.MiddleLeft, ToolTipText = entry.Text
                };
                menu.Items.Add(item);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new ToolStripMenuItem("暂无发送历史，成功发送后自动记录") { Enabled = false });
            menu.Show(this, new Point(0, Height));
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (arrow != null) arrow.SetBounds(Width - Padding.Right + 4, 4,
                Math.Max(20, Padding.Right - 12), Math.Max(1, Height - 8));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) menu.Dispose();
            base.Dispose(disposing);
        }

        // Wheel messages may go to the focused editor instead of the popup.
        internal sealed class HistoryMenu : ContextMenuStrip, IMessageFilter
        {
            int wheelDelta;

            public HistoryMenu()
            {
                Opened += (s, e) => { wheelDelta = 0; Application.AddMessageFilter(this); };
                Closed += (s, e) => Application.RemoveMessageFilter(this);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) Application.RemoveMessageFilter(this);
                base.Dispose(disposing);
            }

            public bool PreFilterMessage(ref Message m)
            {
                const int WM_MOUSEWHEEL = 0x020A;
                if (m.Msg != WM_MOUSEWHEEL || !Visible) return false;
                int pos = unchecked((int)m.LParam.ToInt64());
                if (!Bounds.Contains((short)pos, pos >> 16)) return false;

                wheelDelta += (short)(m.WParam.ToInt64() >> 16);
                int detent = SystemInformation.MouseWheelScrollDelta;
                int steps = wheelDelta / detent;
                wheelDelta %= detent;
                if (steps == 0 || Items.Count < 2) return true;

                Rectangle view = DisplayRectangle;
                int lines = SystemInformation.MouseWheelScrollLines;
                if (lines < 0) lines = Math.Max(1, view.Height / Items[0].Height);
                bool down = steps < 0;
                int edge = down ? Items.Count - 1 : 0;
                int direction = down ? 1 : -1;
                while (edge >= 0 && edge < Items.Count && (Items[edge].Bounds.Top < view.Top || Items[edge].Bounds.Bottom > view.Bottom))
                    edge -= direction;
                if (edge < 0 || edge >= Items.Count) return true;
                int target = Math.Max(0, Math.Min(Items.Count - 1, edge - steps * lines));
                if (target != edge)
                {
                    Items[edge].Select();
                    for (int i = edge; i != target; i += direction)
                        ProcessDialogKey(down ? Keys.Down : Keys.Up);
                    var hovered = GetItemAt(PointToClient(new Point((short)pos, pos >> 16))) as HistoryMenuItem;
                    if (hovered != null) hovered.Select();
                }
                return true;
            }
        }

        internal sealed class HistoryMenuItem : ToolStripMenuItem
        {
            public bool ShowCheckbox;
            readonly Action selectEntry, deleteEntry;
            bool deletePressed, deleteHovered;
            internal Rectangle DeleteBounds { get { return new Rectangle(Width - 38, 0, 38, Height); } }

            public HistoryMenuItem(string text, Action selectEntry, Action deleteEntry) : base(text)
            {
                this.selectEntry = selectEntry;
                this.deleteEntry = deleteEntry;
                AccessibleName = text;
                AccessibleDescription = "选择以填入发送框；点击右侧垃圾桶或按 Delete 删除此条历史。";
            }

            internal void DeleteEntry() { deleteEntry(); }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                deletePressed = e.Button == MouseButtons.Left && DeleteBounds.Contains(e.Location);
                base.OnMouseDown(e);
            }

            protected override void OnClick(EventArgs e)
            {
                try { if (deletePressed) DeleteEntry(); else selectEntry(); }
                finally { deletePressed = false; }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                bool hovered = DeleteBounds.Contains(e.Location);
                if (deleteHovered != hovered) { deleteHovered = hovered; Invalidate(); }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                deleteHovered = false;
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Selected ? Palette.Hover : Palette.Surface);
                int left = ShowCheckbox ? 34 : 10;
                if (ShowCheckbox)
                {
                    int checkY = (Height - 18) / 2;
                    LogStyle.Paint(e.Graphics, new Rectangle(9, checkY, 18, 18), 5,
                        Checked ? MonitorWindow.Blue : Palette.Input, Checked ? MonitorWindow.Blue : Palette.Edge);
                    if (Checked) using (var pen = new Pen(Color.White, 2))
                        e.Graphics.DrawLines(pen, new[] { new Point(13, checkY + 8), new Point(16, checkY + 11), new Point(22, checkY + 5) });
                }
                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(left, 0, Math.Max(1, Width - left - 42), Height), Palette.Ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                Rectangle hit = DeleteBounds;
                if (deleteHovered)
                    using (var brush = new SolidBrush(Color.FromArgb(255, 232, 232))) e.Graphics.FillRectangle(brush, hit);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float x = hit.Left + hit.Width / 2f, y = Height / 2f;
                using (var pen = new Pen(deleteHovered ? Palette.Error : Palette.Muted, 1.4f))
                {
                    e.Graphics.DrawLine(pen, x - 7, y - 5, x + 7, y - 5);
                    e.Graphics.DrawLines(pen, new[] { new PointF(x - 3, y - 5), new PointF(x - 3, y - 8), new PointF(x + 3, y - 8), new PointF(x + 3, y - 5) });
                    e.Graphics.DrawLines(pen, new[] { new PointF(x - 5, y - 3), new PointF(x - 4, y + 7), new PointF(x + 4, y + 7), new PointF(x + 5, y - 3) });
                    e.Graphics.DrawLine(pen, x - 2, y - 2, x - 2, y + 4);
                    e.Graphics.DrawLine(pen, x + 2, y - 2, x + 2, y + 4);
                }
            }
        }

        internal sealed class HistoryArrow : Button
        {
            public HistoryArrow()
            {
                FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(ClientRectangle.Contains(PointToClient(Cursor.Position)) ? Palette.Hover : Palette.Input);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int x = Width / 2, y = Height / 2;
                using (var pen = new Pen(Palette.Muted, 1.5f))
                    e.Graphics.DrawLines(pen, new[] { new Point(x - 4, y - 2), new Point(x, y + 2), new Point(x + 4, y - 2) });
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -2, -2));
            }
        }
    }

    class ThemeInput : Panel
    {
        readonly TextBox editor;
        [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, string lParam);

        public ThemeInput(TextBox text) : this(text, null) { }

        public ThemeInput(TextBox text, string placeholder)
        {
            editor = text;
            Size = new Size(220, 36);
            Padding = new Padding(10, 0, 10, 0);
            DoubleBuffered = true;
            ResizeRedraw = true;
            text.Dock = DockStyle.None;
            // The native borderless single-line preferred height can be smaller
            // than the rendered CJK font, clipping Latin descenders and IME text.
            text.AutoSize = false;
            text.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            if (!string.IsNullOrEmpty(placeholder))
                text.HandleCreated += (s, e) => SendMessage(text.Handle, 0x1501, new IntPtr(1), placeholder);
            Controls.Add(text);
            text.GotFocus += (s, e) => Invalidate();
            text.LostFocus += (s, e) => Invalidate();
            text.FontChanged += (s, e) => PerformLayout();
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (editor == null) return;
            int height = Math.Max(editor.PreferredHeight,
                TextRenderer.MeasureText("国Agjpqy", editor.Font).Height + 2);
            editor.SetBounds(Padding.Left, Math.Max(0, (ClientSize.Height - height) / 2),
                Math.Max(0, ClientSize.Width - Padding.Horizontal), height);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Palette.Surface : Parent.BackColor);
            LogStyle.Paint(e.Graphics, ClientRectangle, 12, Palette.Input, ContainsFocus ? MonitorWindow.Blue : Palette.Edge);
        }
    }

    // 下拉框条目：保留纯端口名给 SerialPort，描述只用于界面显示。
    sealed class PortChoice
    {
        public readonly string Name;
        public readonly string Label;
        public PortChoice(string name, string label)
        {
            Name = name;
            Label = label ?? "";
        }
        public override string ToString() { return Label.Length == 0 ? Name : Name + "  " + Label; }
    }

    // 从设备管理器“端口 (COM 和 LPT)”读取设备描述，如 COM3 -> USB UART。
    static class PortCatalog
    {
        static readonly Guid PortsClass = new Guid("4d36e978-e325-11ce-bfc1-08002be10318");
        const uint DIGCF_PRESENT = 0x00000002;
        const uint SPDRP_DEVICEDESC = 0x00000000;
        const uint SPDRP_FRIENDLYNAME = 0x0000000C;

        [StructLayout(LayoutKind.Sequential)]
        struct DeviceInfo
        {
            public uint Size;
            public Guid ClassGuid;
            public uint Instance;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DeviceInfo info);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceRegistryProperty(IntPtr set, ref DeviceInfo info, uint property,
            out uint propertyType, byte[] buffer, uint bufferSize, out uint required);

        [DllImport("setupapi.dll")]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        // 返回 端口名 -> 描述；取不到描述或调用失败时返回空表，界面只显示端口名。
        public static Dictionary<string, string> Descriptions()
        {
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Guid portsClass = PortsClass;
            IntPtr set = SetupDiGetClassDevs(ref portsClass, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT);
            if (set == IntPtr.Zero) return labels;
            try
            {
                var info = new DeviceInfo();
                info.Size = (uint)Marshal.SizeOf(typeof(DeviceInfo));
                for (uint index = 0; SetupDiEnumDeviceInfo(set, index, ref info); index++)
                {
                    string friendly = ReadProperty(set, ref info, SPDRP_FRIENDLYNAME);
                    if (friendly == null) friendly = ReadProperty(set, ref info, SPDRP_DEVICEDESC);
                    if (friendly == null) continue;
                    // 设备名末尾带端口号，中文系统也可能用全角括号。
                    Match match = Regex.Match(friendly, @"[（(]\s*(COM\d+)\s*[)）]", RegexOptions.IgnoreCase);
                    if (!match.Success) continue;
                    string port = match.Groups[1].Value.ToUpperInvariant();
                    string label = friendly.Substring(0, match.Index).Trim();
                    if (label.Length > 0 && !labels.ContainsKey(port)) labels[port] = label;
                }
            }
            catch (Exception) { }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return labels;
        }

        static string ReadProperty(IntPtr set, ref DeviceInfo info, uint property)
        {
            uint type, required = 0;
            byte[] buffer = new byte[1024];
            if (!SetupDiGetDeviceRegistryProperty(set, ref info, property, out type, buffer, (uint)buffer.Length, out required))
            {
                if (required <= 2 || required > 8192) return null;
                buffer = new byte[required];
                if (!SetupDiGetDeviceRegistryProperty(set, ref info, property, out type, buffer, required, out required)) return null;
            }
            return Encoding.Unicode.GetString(buffer).TrimEnd('\0');
        }
    }

    sealed class ThemeCombo : ComboBox
    {
        public ThemeCombo()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            ItemHeight = 28;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Palette.Surface : Parent.BackColor);
            LogStyle.Paint(e.Graphics, ClientRectangle, 12, Palette.Input, Focused ? MonitorWindow.Blue : Palette.Edge);
            // Editable combos have a native edit child for text, caret and selection.
            if (DropDownStyle == ComboBoxStyle.DropDownList)
                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(8, 0, Width - 30, Height), Enabled ? Palette.Ink : Palette.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            int x = Width - 16, y = Height / 2;
            using (var pen = new Pen(Palette.Muted, 1.5f))
                e.Graphics.DrawLines(pen, new[] { new Point(x - 4, y - 2), new Point(x, y + 2), new Point(x + 4, y - 2) });
        }
        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var brush = new SolidBrush(selected ? Palette.Hover : Palette.Input)) e.Graphics.FillRectangle(brush, e.Bounds);
            if (e.Index >= 0) TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, Rectangle.Inflate(e.Bounds, -6, 0), Palette.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            e.DrawFocusRectangle();
        }
        protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }

    sealed class ThemeCheck : CheckBox
    {
        public ThemeCheck() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); Cursor = Cursors.Hand; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            int y = (Height - 17) / 2;
            LogStyle.Paint(e.Graphics, new Rectangle(1, y, 18, 18), 5, Checked ? MonitorWindow.Blue : Palette.Input, Checked ? MonitorWindow.Blue : Palette.Edge);
            if (Checked) using (var pen = new Pen(Color.White, 2)) e.Graphics.DrawLines(pen, new[] { new Point(5, y + 8), new Point(8, y + 11), new Point(14, y + 5) });
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(25, 0, Width - 25, Height), Palette.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -1, -2), Palette.Ink, BackColor);
        }
    }

    static class LogStyle
    {
        public static GraphicsPath Rounded(Rectangle rect, int diameter)
        {
            var shape = new GraphicsPath();
            int d = Math.Min(diameter, Math.Min(rect.Width, rect.Height));
            if (d < 2) return shape;
            shape.AddArc(rect.X, rect.Y, d, d, 180, 90);
            shape.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            shape.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            shape.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            shape.CloseFigure();
            return shape;
        }

        public static void Paint(Graphics g, Rectangle bounds, int diameter, Color fill, Color edge)
        {
            // Keep the entire stroke inside the client area, including its antialiased edge.
            if (bounds.Width < 4 || bounds.Height < 4) return;
            bounds.Width--;
            bounds.Height--;
            bounds.Inflate(-1, -1);
            GraphicsState state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.None;
                using (var shape = Rounded(bounds, diameter))
                using (var brush = new SolidBrush(fill))
                using (var border = new Pen(edge, 1f))
                {
                    g.FillPath(brush, shape);
                    g.DrawPath(border, shape);
                }
            }
            finally { g.Restore(state); }
        }
    }

    sealed class LogCard : Panel
    {
        public LogCard() { DoubleBuffered = true; ResizeRedraw = true; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Palette.Canvas : Parent.BackColor);
            LogStyle.Paint(e.Graphics, ClientRectangle, 20, Palette.Surface, MonitorWindow.Edge);
        }
    }

    sealed class LogButton : Button
    {
        readonly bool primary;

        public LogButton(string label, bool primary)
        {
            Text = label;
            this.primary = primary;
            Size = new Size(primary ? 108 : 92, 36);
            Margin = new Padding(3, 0, 3, 0);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool hover = Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));
            e.Graphics.Clear(Parent == null ? Palette.Surface : Parent.BackColor);
            Color fill = primary ? (Enabled ? (hover ? Color.FromArgb(65, 110, 245) : MonitorWindow.Blue) : Palette.Disabled)
                : (hover ? Palette.Hover : Palette.Surface);
            LogStyle.Paint(e.Graphics, ClientRectangle, 12, fill, primary ? fill : MonitorWindow.Edge);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, !Enabled ? Palette.Muted : primary ? Color.White : Palette.Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4));
        }
    }
}
