// idShutdown — окно настроек (GUI)
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using WinTimer = System.Windows.Forms.Timer;

namespace IdShutdown
{
    static class GuiProgram
    {
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Lang.Init();

            // Служебные режимы (запускаются с повышением прав из GUI)
            if (args.Length > 0)
            {
                string a = args[0].ToLowerInvariant();
                if (a == "--fix-sleep")
                    return PowerPlan.DisableAll() == null ? 0 : 1;
                if (a == "--install" || a == "--uninstall")
                {
                    string err;
                    try { err = a == "--install" ? Service.Install() : Service.Uninstall(); }
                    catch (Exception ex) { err = ex.Message; }
                    if (err != null && !args.Contains("--quiet"))
                        MessageBox.Show(err, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return err == null ? 0 : 1;
                }
            }

            bool created;
            using (var mutex = new Mutex(true, AppInfo.GuiMutex, out created))
            {
                if (!created)
                {
                    int me = Process.GetCurrentProcess().Id;
                    foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(AppInfo.GuiExe)))
                        if (p.Id != me && p.MainWindowHandle != IntPtr.Zero) Native.ActivateWindow(p.MainWindowHandle);
                    return 0;
                }
                Paths.EnsureData();
                if (!File.Exists(Paths.SettingsFile)) new Settings().Save();
                Application.Run(new MainForm());
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        public static int S(int px) => Theme.S(px);
    }

    /// Базовая форма: без AutoScale (размеры через Theme.S), тема и тёмный заголовок.
    class ThemedForm : Form
    {
        public ThemedForm()
        {
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 9.75f);
            Icon = Icons.AppIcon();
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.Apply(this);
        }
    }

    // ---------------- Спойлер: чекбокс-заголовок + содержимое ----------------
    class Spoiler : FlowLayoutPanel
    {
        public readonly TCheckBox Header;
        public readonly FlowLayoutPanel Body;
        public event EventHandler Toggled;

        public Spoiler(string title, int width)
        {
            FlowDirection = FlowDirection.TopDown;
            WrapContents = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Margin = new Padding(0, Theme.S(8), 0, 0);
            Header = new TCheckBox { Text = title, AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), Margin = new Padding(Theme.S(3), Theme.S(3), Theme.S(3), 0) };
            Body = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(Theme.S(22), 0, 0, Theme.S(4)),
                Margin = new Padding(0), Visible = false, MinimumSize = new Size(width, 0)
            };
            Header.CheckedChanged += (s, e) => { Body.Visible = Header.Checked; Toggled?.Invoke(this, EventArgs.Empty); };
            Controls.Add(Header);
            Controls.Add(Body);
        }
    }

    // ---------------- Редактор списка процессов ----------------
    class ProcessListEditor : Panel
    {
        readonly TextField _tb;
        readonly TListBox _list;
        public event EventHandler Changed;

        public ProcessListEditor(int width)
        {
            Func<int, int> S = Theme.S;
            Margin = new Padding(S(3), S(4), S(3), S(4));
            Font = new Font("Segoe UI", 9.75f); // явно, чтобы размеры полей были известны сразу
            int bw = S(140), gap = S(6), lw = width - bw - gap;

            _tb = new TextField { Location = new Point(0, 0), Width = lw };
            _tb.SetCue(Lang.T("list.placeholder"));
            Controls.Add(_tb); // шрифт назначается при добавлении — высота поля становится известна
            int rowH = _tb.Height;

            var bAdd = new TButton { Text = Lang.T("list.add"), Location = new Point(lw + gap, 0), Size = new Size(bw, rowH) };
            _list = new TListBox { SelectionMode = SelectionMode.MultiExtended, Sorted = true };
            var listBox = new RoundBox(_list, S(4), S(4)) { Location = new Point(0, rowH + gap), Size = new Size(lw, S(124)) };
            int by = rowH + gap, bh = S(30);
            var bRun = new TButton { Text = Lang.T("list.running"), Location = new Point(lw + gap, by), Size = new Size(bw, bh) };
            var bBrowse = new TButton { Text = Lang.T("list.browse"), Location = new Point(lw + gap, by + bh + gap), Size = new Size(bw, bh) };
            var bDel = new TButton { Text = Lang.T("list.remove"), Location = new Point(lw + gap, by + 2 * (bh + gap)), Size = new Size(bw, bh) };
            Size = new Size(width, listBox.Bottom);

            bAdd.Click += (s, e) => AddFromText();
            _tb.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddFromText(); } };
            bRun.Click += (s, e) =>
            {
                using (var dlg = new ProcessPickerForm())
                    if (dlg.ShowDialog(FindForm()) == DialogResult.OK) AddRange(dlg.Selected);
            };
            bBrowse.Click += (s, e) =>
            {
                using (var ofd = new OpenFileDialog { Filter = Lang.T("list.filter") + " (*.exe)|*.exe", Multiselect = true, Title = Lang.T("list.browse.title") })
                    if (ofd.ShowDialog(FindForm()) == DialogResult.OK) AddRange(ofd.FileNames);
            };
            bDel.Click += (s, e) => RemoveSelected();
            _list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };

            Controls.AddRange(new Control[] { bAdd, listBox, bRun, bBrowse, bDel });
        }

        void AddFromText()
        {
            AddRange(_tb.Box.Text.Split(new[] { ';', ',', '|' }, StringSplitOptions.RemoveEmptyEntries));
            _tb.Box.Clear();
        }

        public void AddRange(IEnumerable<string> items)
        {
            bool changed = false;
            foreach (var raw in items)
            {
                string n = Procs.NormalizeExe(raw);
                if (n.Length == 0 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                if (_list.Items.Cast<string>().Any(x => x.Equals(n, StringComparison.OrdinalIgnoreCase))) continue;
                _list.Items.Add(n);
                changed = true;
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        void RemoveSelected()
        {
            var sel = _list.SelectedItems.Cast<string>().ToList();
            if (sel.Count == 0) return;
            foreach (var s in sel) _list.Items.Remove(s);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public List<string> Items
        {
            get { return _list.Items.Cast<string>().ToList(); }
            set { _list.Items.Clear(); foreach (var v in value) _list.Items.Add(v); }
        }
    }

    // ---------------- Выбор из запущенных процессов ----------------
    class ProcessPickerForm : ThemedForm
    {
        readonly ListView _lv;
        readonly TextField _filter;
        readonly List<Tuple<string, string>> _all;
        readonly HashSet<string> _checked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool _filling;
        public List<string> Selected => _checked.ToList();

        public ProcessPickerForm()
        {
            Func<int, int> S = Theme.S;
            Text = Lang.T("picker.title");
            ClientSize = new Size(S(540), S(540));
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false; ShowInTaskbar = false;
            MinimumSize = new Size(S(420), S(320));
            int m = S(12);

            _filter = new TextField { Location = new Point(m, m), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            _filter.SetCue(Lang.T("picker.filter"));
            Controls.Add(_filter);
            _filter.Width = ClientSize.Width - 2 * m;

            _lv = new ListView { View = View.Details, CheckBoxes = true, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable };
            ListViewTheme.Setup(_lv);
            _lv.Columns.Add(Lang.T("picker.col.process"), S(200));
            _lv.Columns.Add(Lang.T("picker.col.window"), S(290));
            int bh = S(32);
            var lvBox = new RoundBox(_lv, S(2), S(2))
            {
                Location = new Point(m, _filter.Bottom + S(8)),
                Size = new Size(ClientSize.Width - 2 * m, ClientSize.Height - _filter.Bottom - S(8) - bh - 2 * m),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            int by = ClientSize.Height - m - bh;
            var cancel = new TButton { Text = Lang.T("btn.cancel"), Size = new Size(S(110), bh), DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
            cancel.Location = new Point(ClientSize.Width - m - cancel.Width, by);
            var ok = new TButton { Text = Lang.T("list.add"), Accent = true, Size = new Size(S(110), bh), DialogResult = DialogResult.OK, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
            ok.Location = new Point(cancel.Left - S(8) - ok.Width, by);
            var onlyWnd = new TCheckBox { Text = Lang.T("picker.onlywnd"), AutoSize = true, Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
            Controls.AddRange(new Control[] { lvBox, ok, cancel, onlyWnd });
            onlyWnd.Location = new Point(m, by + (bh - onlyWnd.Height) / 2);
            AcceptButton = ok; CancelButton = cancel;

            _all = Process.GetProcesses()
                .Select(p => { string n = "", t = ""; try { n = p.ProcessName; t = p.MainWindowTitle; } catch { } return Tuple.Create(n, t); })
                .Where(x => x.Item1.Length > 0 && x.Item1 != "Idle" && x.Item1 != "System")
                .GroupBy(x => x.Item1, StringComparer.OrdinalIgnoreCase)
                .Select(g => Tuple.Create(g.Key + ".exe", g.Select(x => x.Item2).FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? ""))
                .OrderBy(x => x.Item2.Length == 0).ThenBy(x => x.Item1, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _lv.ItemChecked += (s, e) =>
            {
                if (_filling) return;
                if (e.Item.Checked) _checked.Add(e.Item.Text); else _checked.Remove(e.Item.Text);
            };
            _filter.Box.TextChanged += (s, e) => Fill(onlyWnd.Checked);
            onlyWnd.CheckedChanged += (s, e) => Fill(onlyWnd.Checked);
            Fill(false);
        }

        void Fill(bool onlyWindows)
        {
            _filling = true;
            _lv.BeginUpdate();
            _lv.Items.Clear();
            string f = _filter.Box.Text.Trim();
            foreach (var x in _all)
            {
                if (onlyWindows && x.Item2.Length == 0) continue;
                if (f.Length > 0 && x.Item1.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0 &&
                    x.Item2.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0) continue;
                _lv.Items.Add(new ListViewItem(new[] { x.Item1, x.Item2 }) { Checked = _checked.Contains(x.Item1) });
            }
            _lv.EndUpdate();
            _filling = false;
        }
    }

    // ---------------- Просмотр текущих запросов powercfg ----------------
    class RequestsForm : ThemedForm
    {
        readonly ListView _lv;
        readonly List<PowerRequest> _all;
        Settings _s;
        readonly Func<string, Settings> _addIgnore;

        /// addIgnore: добавляет exe в игнор и возвращает обновлённые настройки.
        public RequestsForm(List<PowerRequest> all, Settings s, Func<string, Settings> addIgnore)
        {
            Func<int, int> S = Theme.S;
            _all = all; _s = s; _addIgnore = addIgnore;
            Text = Lang.T("req.title");
            ClientSize = new Size(S(820), S(400));
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false; MinimizeBox = false;
            Padding = new Padding(S(12));

            var hint = new HintLabel { Text = Lang.T("req.hint"), Dock = DockStyle.Bottom, Height = S(28), TextAlign = ContentAlignment.BottomLeft };
            _lv = new ListView { View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable };
            ListViewTheme.Setup(_lv);
            _lv.Columns.Add(Lang.T("req.col.status"), S(120));
            _lv.Columns.Add(Lang.T("req.col.section"), S(120));
            _lv.Columns.Add(Lang.T("req.col.type"), S(85));
            _lv.Columns.Add(Lang.T("req.col.source"), S(460));
            var box = new RoundBox(_lv, S(2), S(2)) { Dock = DockStyle.Fill };
            Controls.Add(box);
            Controls.Add(hint);

            // ПКМ (или клавиша Menu) по строке [PROCESS] — добавить exe в игнорируемые
            var menu = new ContextMenuStrip { Renderer = new MenuRenderer(), Font = Font };
            menu.Opening += (o, e) =>
            {
                menu.Items.Clear();
                var item = _lv.SelectedItems.Count > 0 ? _lv.SelectedItems[0] : _lv.FocusedItem;
                var r = item?.Tag as PowerRequest;
                if (r == null) { e.Cancel = true; return; }
                if (r.Type == "PROCESS")
                {
                    string exe = r.Exe;
                    bool already = _s.IgnoreProcEnabled && _s.IgnoreProcs.Any(x => x.Equals(exe, StringComparison.OrdinalIgnoreCase));
                    var mi = new ToolStripMenuItem(Lang.T("req.addignore", exe)) { Enabled = !already };
                    mi.Click += (o2, e2) => { _s = _addIgnore(exe); Fill(); };
                    menu.Items.Add(mi);
                }
                else menu.Items.Add(new ToolStripMenuItem(Lang.T("req.onlyprocess")) { Enabled = false });
                e.Cancel = false; // пустое меню WinForms открывает с Cancel=true
            };
            _lv.ContextMenuStrip = menu;
            Fill();
        }

        void Fill()
        {
            var blocking = new HashSet<PowerRequest>(PowerCfg.Blocking(_all, _s));
            _lv.BeginUpdate();
            _lv.Items.Clear();
            foreach (var r in _all)
            {
                bool b = blocking.Contains(r);
                var it = new ListViewItem(new[] { Lang.T(b ? "req.blocking" : "req.ignored"), r.Section, r.Type, r.Name + (string.IsNullOrEmpty(r.Details) ? "" : " — " + r.Details) })
                {
                    ForeColor = b ? Color.FromArgb(Theme.P.Dark ? 255 : 190, Theme.P.Dark ? 110 : 30, Theme.P.Dark ? 110 : 30) : Theme.P.SubText,
                    Tag = r
                };
                _lv.Items.Add(it);
            }
            if (_all.Count == 0) _lv.Items.Add(new ListViewItem(new[] { "—", "", "", Lang.T("req.none") }));
            _lv.EndUpdate();
        }
    }

    // ---------------- Главное окно ----------------
    class MainForm : ThemedForm
    {
        readonly int W = Theme.S(470); // ширина содержимого

        readonly FlowLayoutPanel _root;
        TButton _btnService;
        Label _lblStatus;
        WarnLink _lblSleep;
        NumberBox _numTimeout, _numNotify, _numLog;
        TCheckBox _chkTray;
        Spoiler _spNotify, _spPower, _spIgnore, _spKeep, _spLog;
        readonly Dictionary<string, TCheckBox> _chkTypes = new Dictionary<string, TCheckBox>();
        readonly Dictionary<string, TCheckBox> _chkSections = new Dictionary<string, TCheckBox>();
        ProcessListEditor _ignoreList, _keepList;

        Settings _s;
        DateTime _stamp;
        bool _loading, _dirty, _serviceOn;
        readonly WinTimer _saveTimer, _statusTimer;
        readonly ToolTip _tips = new ToolTip { AutoPopDelay = 15000 };

        static int S(int v) => Theme.S(v);

        public MainForm()
        {
            Text = Lang.T("main.title", AppInfo.Name);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            _root = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                AutoScroll = true, Padding = new Padding(S(16), S(14), S(16), S(8))
            };
            Controls.Add(_root);
            BuildUi();

            _saveTimer = new WinTimer { Interval = 400 };
            _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); SaveNow(); };
            _statusTimer = new WinTimer { Interval = 2000 };
            _statusTimer.Tick += (s, e) =>
            {
                RefreshRunState();
                UpdateSleepWarning();
                ReloadIfExternal();
                if (Theme.Poll()) { Theme.Apply(this); UpdateServiceButton(); }
            };

            LoadSettings();
            RefreshServiceState();
            ClientSize = new Size(W + S(32) + SystemInformation.VerticalScrollBarWidth, S(200));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            UpdateSleepWarning();
            FitHeight();
            _statusTimer.Start();
        }

        // ---------- построение интерфейса ----------
        void BuildUi()
        {
            _btnService = new TButton
            {
                Size = new Size(W, S(64)), Font = new Font("Segoe UI", 18f, FontStyle.Bold), Margin = new Padding(0, 0, 0, S(4))
            };
            _btnService.Click += (s, e) => ToggleService();
            _root.Controls.Add(_btnService);

            _lblSleep = new WarnLink
            {
                Size = new Size(W, S(26)),
                Font = new Font("Segoe UI Semibold", 9.75f), Margin = new Padding(0, 0, 0, S(2)), Visible = false
            };
            _lblSleep.Click += (s, e) => FixSleep();
            _root.Controls.Add(_lblSleep);

            _lblStatus = new HintLabel { AutoSize = false, Size = new Size(W, S(22)), TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(0, 0, 0, S(10)) };
            _root.Controls.Add(_lblStatus);

            _numTimeout = Num(1, 1440);
            _root.Controls.Add(Row(_numTimeout, Lbl(Lang.T("main.timeout"))));

            _chkTray = new TCheckBox { Text = Lang.T("main.tray"), AutoSize = true, Margin = new Padding(S(3), S(8), S(3), 0) };
            _chkTray.CheckedChanged += Changed;
            _root.Controls.Add(_chkTray);

            // УВЕДОМЛЕНИЯ
            _spNotify = AddSpoiler(Lang.T("notify.header"));
            _numNotify = Num(5, 3600);
            _spNotify.Body.Controls.Add(Row(_numNotify, Lbl(Lang.T("notify.seconds"))));
            var bTest = new TButton { Text = Lang.T("notify.test"), AutoSize = true, Margin = new Padding(S(3), S(6), S(3), S(3)) };
            bTest.Click += (s, e) => TestNotify();
            _spNotify.Body.Controls.Add(bTest);

            // POWERCFG
            _spPower = AddSpoiler("POWERCFG");
            _tips.SetToolTip(_spPower.Header, Lang.T("pcfg.tip"));
            _spPower.Body.Controls.Add(Hint(Lang.T("pcfg.types")));
            var rowT = Row();
            foreach (var t in Settings.RequestTypes) { var c = Chk(t); _chkTypes[t] = c; rowT.Controls.Add(c); }
            _spPower.Body.Controls.Add(rowT);
            _spPower.Body.Controls.Add(Hint(Lang.T("pcfg.sections")));
            var rowS = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0), MaximumSize = new Size(W - S(24), 0), WrapContents = true };
            foreach (var sct in Settings.Sections) { var c = Chk(sct); _chkSections[sct] = c; rowS.Controls.Add(c); }
            _spPower.Body.Controls.Add(rowS);
            var bReq = new TButton { Text = Lang.T("pcfg.show"), AutoSize = true, Margin = new Padding(S(3), S(6), S(3), S(3)) };
            bReq.Click += (s, e) => ShowRequests();
            _spPower.Body.Controls.Add(bReq);

            _spIgnore = new Spoiler(Lang.T("ignore.header"), W - S(24));
            _spIgnore.Toggled += (s, e) => { Changed(s, e); FitHeight(); };
            _spIgnore.Body.Controls.Add(Hint(Lang.T("ignore.hint")));
            _ignoreList = new ProcessListEditor(W - S(52));
            _ignoreList.Changed += Changed;
            _spIgnore.Body.Controls.Add(_ignoreList);
            _spPower.Body.Controls.Add(_spIgnore);

            // ПРОЦЕССЫ-БЛОКИРАТОРЫ
            _spKeep = AddSpoiler(Lang.T("keep.header"));
            _spKeep.Body.Controls.Add(Hint(Lang.T("keep.hint")));
            _keepList = new ProcessListEditor(W - S(28));
            _keepList.Changed += Changed;
            _spKeep.Body.Controls.Add(_keepList);

            // ЛОГ
            _spLog = AddSpoiler(Lang.T("log.header"));
            _numLog = Num(1, 1024);
            _spLog.Body.Controls.Add(Row(_numLog, Lbl(Lang.T("log.size"))));
            var bOpen = new TButton { Text = Lang.T("log.open"), AutoSize = true };
            bOpen.Click += (s, e) => OpenLog();
            var bClear = new TButton { Text = Lang.T("log.clear"), AutoSize = true };
            bClear.Click += (s, e) => ClearLog();
            _spLog.Body.Controls.Add(Row(bOpen, bClear));

            // Подвал
            var footer = new Panel { Size = new Size(W, S(26)), Margin = new Padding(0, S(16), 0, 0) };
            var ver = new HintLabel { Text = "ver. " + AppInfo.Version, AutoSize = true, Location = new Point(0, S(5)) };
            var data = new LinkLabel { Text = Lang.T("main.datafolder"), AutoSize = true, LinkBehavior = LinkBehavior.HoverUnderline };
            data.LinkClicked += (s, e) => { Paths.EnsureData(); Process.Start("explorer.exe", "\"" + Paths.DataDir + "\""); };
            footer.Controls.Add(ver);
            footer.Controls.Add(data);
            footer.Layout += (s, e) => data.Location = new Point(footer.Width - data.Width, S(5));
            _root.Controls.Add(footer);
        }

        Spoiler AddSpoiler(string title)
        {
            var sp = new Spoiler(title, W);
            sp.Toggled += (s, e) => { Changed(s, e); FitHeight(); };
            _root.Controls.Add(sp);
            return sp;
        }

        NumberBox Num(int min, int max)
        {
            var n = new NumberBox(min, max) { Margin = new Padding(S(3), S(3), S(8), S(3)) };
            n.ValueChanged += Changed;
            return n;
        }
        TCheckBox Chk(string text)
        {
            var c = new TCheckBox { Text = text, AutoSize = true, Margin = new Padding(S(3), S(3), S(12), S(3)) };
            c.CheckedChanged += Changed;
            return c;
        }
        static Label Lbl(string text) => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, S(3), S(3), 0) };
        static Label Hint(string text) => new HintLabel { Text = text, AutoSize = true, Margin = new Padding(S(3), S(8), S(3), S(3)) };
        static FlowLayoutPanel Row(params Control[] items)
        {
            var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, S(2), 0, S(2)) };
            p.Controls.AddRange(items);
            return p;
        }

        void FitHeight()
        {
            if (!IsHandleCreated) return;
            int pref = _root.Controls.Cast<Control>().Where(c => c.Visible)
                .Sum(c => c.Height + c.Margin.Vertical) + _root.Padding.Vertical + S(4);
            var wa = Screen.FromControl(this).WorkingArea;
            int maxClient = wa.Height - (Height - ClientSize.Height) - S(20);
            ClientSize = new Size(ClientSize.Width, Math.Min(pref, maxClient));
            if (Bottom > wa.Bottom) Top = Math.Max(wa.Top, wa.Bottom - Height);
        }

        // ---------- настройки ----------
        void LoadSettings()
        {
            _loading = true;
            _s = Settings.Load();
            _stamp = Settings.FileStamp();
            _numTimeout.Value = _s.TimeoutMinutes;
            _chkTray.Checked = _s.ShowTray;
            _spNotify.Header.Checked = _s.NotifyEnabled;
            _numNotify.Value = _s.NotifySeconds;
            _spPower.Header.Checked = _s.PowerCfgFilter;
            foreach (var kv in _chkTypes) kv.Value.Checked = _s.IgnoreTypes.Contains(kv.Key);
            foreach (var kv in _chkSections) kv.Value.Checked = _s.IgnoreSections.Contains(kv.Key);
            _spIgnore.Header.Checked = _s.IgnoreProcEnabled;
            _ignoreList.Items = _s.IgnoreProcs;
            _spKeep.Header.Checked = _s.KeepAwakeEnabled;
            _keepList.Items = _s.KeepAwakeProcs;
            _spLog.Header.Checked = _s.LogEnabled;
            _numLog.Value = _s.LogSizeMB;
            _loading = false;
            FitHeight();
        }

        void Changed(object sender, EventArgs e)
        {
            if (_loading) return;
            _dirty = true;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        void SaveNow()
        {
            if (!_dirty) return;
            _s.TimeoutMinutes = _numTimeout.Value;
            _s.ShowTray = _chkTray.Checked;
            _s.NotifyEnabled = _spNotify.Header.Checked;
            _s.NotifySeconds = _numNotify.Value;
            _s.PowerCfgFilter = _spPower.Header.Checked;
            _s.IgnoreTypes = new HashSet<string>(_chkTypes.Where(k => k.Value.Checked).Select(k => k.Key), StringComparer.OrdinalIgnoreCase);
            _s.IgnoreSections = new HashSet<string>(_chkSections.Where(k => k.Value.Checked).Select(k => k.Key), StringComparer.OrdinalIgnoreCase);
            _s.IgnoreProcEnabled = _spIgnore.Header.Checked;
            _s.IgnoreProcs = _ignoreList.Items;
            _s.KeepAwakeEnabled = _spKeep.Header.Checked;
            _s.KeepAwakeProcs = _keepList.Items;
            _s.LogEnabled = _spLog.Header.Checked;
            _s.LogSizeMB = _numLog.Value;
            try
            {
                _s.Save();
                _stamp = Settings.FileStamp();
                _dirty = false;
            }
            catch (Exception ex) { _lblStatus.Text = Lang.T("status.saveerr", ex.Message); }
        }

        /// Настройки изменены извне (агент скрыл иконку или добавил процесс в игнор из трея).
        void ReloadIfExternal()
        {
            if (_dirty || _saveTimer.Enabled) return;
            if (Settings.FileStamp() != _stamp) LoadSettings();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _saveTimer.Stop();
            SaveNow();
            base.OnFormClosing(e);
        }

        // ---------- служба ----------
        void RefreshServiceState()
        {
            _serviceOn = Service.IsInstalled();
            if (_serviceOn && !Service.IsRunning())
            {
                int code; string o;
                try { Service.Run("schtasks.exe", "/run /tn \"" + AppInfo.TaskName + "\"", out code, out o); } catch { }
            }
            UpdateServiceButton();
            RefreshRunState();
        }

        void UpdateServiceButton()
        {
            _btnService.Text = _serviceOn ? "Service on" : "Service off";
            _btnService.Fill = _serviceOn ? Color.FromArgb(46, 160, 67) : Color.FromArgb(205, 45, 45);
            _btnService.Invalidate();
        }

        void RefreshRunState()
        {
            var procs = Service.AgentProcesses();
            if (_serviceOn)
                _lblStatus.Text = procs.Length > 0 ? Lang.T("status.running", procs[0].Id) : Lang.T("status.notrunning");
            else
                _lblStatus.Text = Lang.T(procs.Length > 0 ? "status.manual" : "status.off");
        }

        void ToggleService()
        {
            SaveNow();
            _btnService.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try
            {
                string verb = _serviceOn ? "--uninstall" : "--install";
                if (Native.IsElevated())
                {
                    string err = _serviceOn ? Service.Uninstall() : Service.Install();
                    if (err != null) MessageBox.Show(this, err, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                else
                {
                    var psi = new ProcessStartInfo(Application.ExecutablePath, verb) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Paths.Root };
                    using (var p = Process.Start(psi)) p.WaitForExit(60000);
                }
            }
            catch (Win32Exception) { /* UAC отклонён */ }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally
            {
                Cursor = Cursors.Default;
                _btnService.Enabled = true;
                _serviceOn = Service.IsInstalled();
                UpdateServiceButton();
                RefreshRunState();
            }
        }

        // ---------- спящий режим / гибернация ----------
        void UpdateSleepWarning()
        {
            var st = PowerPlan.Read();
            _lblSleep.Text = Lang.T(st.SleepOn ? "sleep.on" : "hibernate.on");
            if (_lblSleep.Visible != st.Any) { _lblSleep.Visible = st.Any; FitHeight(); }
        }

        void FixSleep()
        {
            string err = PowerPlan.DisableAll();
            if (err != null && !Native.IsElevated())
            {
                // нет прав на изменение схемы — повторяем с повышением
                try
                {
                    var psi = new ProcessStartInfo(Application.ExecutablePath, "--fix-sleep") { UseShellExecute = true, Verb = "runas" };
                    using (var p = Process.Start(psi)) p.WaitForExit(30000);
                    err = PowerPlan.Read().Any ? err : null;
                }
                catch (Win32Exception) { }
            }
            if (err != null) MessageBox.Show(this, err, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            UpdateSleepWarning();
        }

        // ---------- действия ----------
        void TestNotify()
        {
            var f = new NotifyForm(Lang.T("notify.test.title"), Lang.T("notify.test.text"), _numNotify.Value);
            f.Expired += () => f.Close();
            f.Show();
        }

        void ShowRequests()
        {
            SaveNow();
            if (!Native.IsElevated())
            {
                MessageBox.Show(this, Lang.T("req.needadmin", AppInfo.GuiExe), AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string err;
            var all = PowerCfg.Query(out err);
            if (err != null) { MessageBox.Show(this, err, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            using (var f = new RequestsForm(all, _s, AddIgnoreFromRequests)) f.ShowDialog(this);
        }

        /// Из окна запросов: добавить exe в игнорируемые (включает фильтр и список).
        Settings AddIgnoreFromRequests(string exe)
        {
            _ignoreList.AddRange(new[] { exe });
            _spIgnore.Header.Checked = true;
            _spPower.Header.Checked = true;
            _dirty = true;
            SaveNow();
            return _s;
        }

        void OpenLog()
        {
            Paths.EnsureData();
            if (!File.Exists(Paths.LogFile)) File.WriteAllText(Paths.LogFile, "");
            try { Process.Start(new ProcessStartInfo(Paths.LogFile) { UseShellExecute = true }); }
            catch { Process.Start("notepad.exe", "\"" + Paths.LogFile + "\""); }
        }

        void ClearLog()
        {
            if (MessageBox.Show(this, Lang.T("log.clearq"), AppInfo.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            try { Log.Clear(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }
}
