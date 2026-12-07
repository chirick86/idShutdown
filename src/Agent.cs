// idShutdown Agent — фоновая часть: трей + контроль бездействия + выключение
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using WinTimer = System.Windows.Forms.Timer;

namespace IdShutdown
{
    static class AgentProgram
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool created;
            using (var mutex = new Mutex(true, AppInfo.AgentMutex, out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Lang.Init();
                bool dryRun = args.Any(a => a.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
                              || Environment.GetEnvironmentVariable("IDSHUTDOWN_DRYRUN") == "1";
                var agent = new Agent(dryRun);
                if (args.Any(a => a.Equals("--show-menu", StringComparison.OrdinalIgnoreCase))) agent.ShowMenuForTest();
                Application.Run(agent);
                GC.KeepAlive(mutex);
            }
        }
    }

    class Agent : ApplicationContext
    {
        const int TickMs = 2000;
        const int LogEverySec = 30;
        const int EvalCacheSec = 10;

        readonly bool _dryRun;
        Settings _s;
        DateTime _stamp;
        readonly NotifyIcon _tray;
        readonly WinTimer _timer;
        readonly Icon _icoActive, _icoPaused, _icoOff, _icoAlert;
        readonly EventWaitHandle _stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, AppInfo.AgentStopEvent);
        readonly DateTime _started = DateTime.Now;
        bool _promoteDone;

        // Состояние (в памяти — сбрасывается при перезагрузке)
        bool _disabledUntilReboot;
        DateTime _postponeUntil = DateTime.MinValue;

        // Отсчёт перед выключением
        bool _countdown;
        DateTime _deadline;
        NotifyForm _notify;
        double _lastIdle;

        // Результат последней проверки блокировок
        DateTime _lastEval = DateTime.MinValue, _lastLog = DateTime.MinValue;
        bool _blocked;
        string _blockInfo = "";
        List<PowerRequest> _blockingRequests = new List<PowerRequest>();
        bool _powercfgErrorLogged;

        ContextMenuStrip _menu;
        ToolStripLabel _miStatus;
        ToolStripMenuItem _miDisable, _miPostponeCancel, _miSleep;
        bool? _sleepWasOn;
        DateTime _lastSleepCheck = DateTime.MinValue;
        ToolStripSeparator _sepPcfgTop, _sepPcfgBottom;

        public Agent(bool dryRun)
        {
            _dryRun = dryRun;
            Paths.EnsureData();
            _s = Settings.Load();
            _stamp = Settings.FileStamp();
            if (_stamp == DateTime.MinValue) { _s.Save(); _stamp = Settings.FileStamp(); }

            _icoActive = Icons.MakeIcon(32, Icons.Active);
            _icoPaused = Icons.MakeIcon(32, Icons.Paused);
            _icoOff = Icons.MakeIcon(32, Icons.Off);
            _icoAlert = Icons.MakeIcon(32, Icons.Alert);

            _tray = new NotifyIcon { Icon = _icoActive, Text = AppInfo.Name, ContextMenuStrip = BuildMenu() };
            _tray.DoubleClick += (s, e) => OpenGui();
            _tray.Visible = _s.ShowTray;

            Log.Write(_s, Lang.T("log.start", AppInfo.Version,
                          " " + (Native.IsElevated() ? Lang.T("log.admin") : Lang.T("log.noadmin")),
                          _dryRun ? " " + Lang.T("log.dryrun") : "", _s.TimeoutMinutes));

            _timer = new WinTimer { Interval = TickMs };
            _timer.Tick += (s, e) => { try { Tick(); } catch (Exception ex) { Log.Write(_s, "[ERROR] " + ex.Message); } };
            _timer.Start();
            UpdateTray(0);
        }

        // ---------- Меню трея ----------
        ContextMenuStrip BuildMenu()
        {
            _menu = new TrayMenu { Renderer = new MenuRenderer(), ShowItemToolTips = true };
            _menu.Font = new Font("Segoe UI", 9.75f);
            _miStatus = new ToolStripLabel("…") { Tag = "muted" };

            _miSleep = new ToolStripMenuItem("") { Tag = "warn", Visible = false };
            _miSleep.Click += (s, e) => FixSleep();

            var miPostpone = new ToolStripMenuItem(Lang.T("menu.postpone"));
            foreach (int h in new[] { 1, 2, 4, 8 })
            {
                int hours = h;
                miPostpone.DropDownItems.Add(new ToolStripMenuItem(Lang.T("menu.hours", h), null, (s, e) => Postpone(hours)));
            }
            _miDisable = new ToolStripMenuItem(Lang.T("menu.disable"));
            _miDisable.Click += (s, e) =>
            {
                _disabledUntilReboot = !_disabledUntilReboot;
                if (_disabledUntilReboot) CancelCountdown(Lang.T("reason.disabled"));
                Log.Write(_s, Lang.T(_disabledUntilReboot ? "log.disabled" : "log.enabled"));
                UpdateTray(Native.IdleSeconds());
            };
            miPostpone.DropDownItems.Add(_miDisable);
            miPostpone.DropDownItems.Add(new ToolStripSeparator());
            _miPostponeCancel = new ToolStripMenuItem(Lang.T("menu.postpone.cancel"), null, (s, e) =>
            {
                bool wasPostponed = IsPostponed;
                _postponeUntil = DateTime.MinValue;
                if (wasPostponed) Log.Write(_s, Lang.T("log.postcancel"));
                if (_disabledUntilReboot)
                {
                    _disabledUntilReboot = false;
                    Log.Write(_s, Lang.T("log.enabled"));
                }
                UpdateTray(Native.IdleSeconds());
            });
            miPostpone.DropDownItems.Add(_miPostponeCancel);
            miPostpone.DropDown.Renderer = _menu.Renderer;
            miPostpone.DropDown.HandleCreated += (s, e) => Theme.RoundCornersSmall(miPostpone.DropDown.Handle);

            _sepPcfgTop = new ToolStripSeparator();
            _sepPcfgBottom = new ToolStripSeparator();
            var miLog = new ToolStripMenuItem(Lang.T("menu.openlog"), null, (s, e) => OpenLog());
            var miHide = new ToolStripMenuItem(Lang.T("menu.hide"), null, (s, e) => HideTrayForever());
            var miOpen = new ToolStripMenuItem(Lang.T("menu.open"), null, (s, e) => OpenGui());
            miOpen.Font = new Font(_menu.Font, FontStyle.Bold);
            var miShutdown = new ToolStripMenuItem(Lang.T("menu.shutdown"), Icons.Draw(Theme.S(16), Icons.Alert), (s, e) => ForceShutdown());

            _menu.Items.AddRange(new ToolStripItem[] {
                _miStatus, _miSleep, new ToolStripSeparator(),
                miPostpone,
                _sepPcfgTop, /* блок POWERCFG вставляется здесь */ _sepPcfgBottom,
                miLog, miHide, new ToolStripSeparator(), miOpen,
                new ToolStripSeparator(), miShutdown });

            _menu.Opening += (s, e) =>
            {
                try { Evaluate(true); } catch { }
                RebuildPowerCfgBlock();
                _miStatus.Text = StatusText(Native.IdleSeconds());
                CheckSleep();
                _miDisable.Checked = _disabledUntilReboot;
                _miPostponeCancel.Enabled = IsPostponed || _disabledUntilReboot;
            };
            return _menu;
        }

        /// Для тестов (--show-menu): открыть меню трея в центре экрана.
        public void ShowMenuForTest()
        {
            var t = new WinTimer { Interval = 1500 };
            t.Tick += (s, e) =>
            {
                t.Stop();
                var b = Screen.PrimaryScreen.Bounds;
                var m = typeof(ContextMenuStrip).GetMethod("ShowInTaskbar", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                m.Invoke(_menu, new object[] { b.Right - Theme.S(330), b.Bottom - Theme.S(20) });
            };
            t.Start();
        }

        /// Блок между разделителями: заголовок POWERCFG + текущие блокирующие процессы (клик — в игнор).
        void RebuildPowerCfgBlock()
        {
            int top = _menu.Items.IndexOf(_sepPcfgTop), bottom = _menu.Items.IndexOf(_sepPcfgBottom);
            for (int i = bottom - 1; i > top; i--) _menu.Items.RemoveAt(i);

            var items = new List<ToolStripItem>();
            items.Add(new ToolStripLabel("POWERCFG") { Font = new Font(_menu.Font, FontStyle.Bold), Tag = "header" });
            var procs = _blockingRequests.Where(r => r.Type == "PROCESS")
                .GroupBy(r => r.Exe, StringComparer.OrdinalIgnoreCase).ToList();
            if (procs.Count == 0)
                items.Add(new ToolStripLabel(Lang.T("menu.pcfg.none")) { Tag = "muted" });
            foreach (var g in procs)
            {
                string exe = g.Key;
                var mi = new ToolStripMenuItem(exe)
                {
                    ToolTipText = Lang.T("menu.pcfg.tip") + "\n" + string.Join("\n", g.Select(r => r.Name + (string.IsNullOrEmpty(r.Details) ? "" : " — " + r.Details)).Distinct())
                };
                mi.Click += (s, e) => AddIgnore(exe);
                items.Add(mi);
            }
            int at = top + 1;
            foreach (var it in items) _menu.Items.Insert(at++, it);
        }

        void AddIgnore(string exe)
        {
            if (_s.AddIgnore(exe))
            {
                try { _s.Save(); _stamp = Settings.FileStamp(); } catch (Exception ex) { Log.Write(_s, "[ERROR] save: " + ex.Message); }
                Log.Write(_s, Lang.T("log.ignored", exe));
            }
            Evaluate(true);
            UpdateTray(Native.IdleSeconds());
        }

        /// Сон/гибернация в схеме питания: пункт-предупреждение в меню + запись в лог при изменении.
        void CheckSleep()
        {
            _lastSleepCheck = DateTime.Now;
            var st = PowerPlan.Read();
            _miSleep.Text = Lang.T(st.SleepOn ? "sleep.on" : "hibernate.on");
            _miSleep.Visible = st.Any;
            if (_sleepWasOn != st.Any)
            {
                if (st.Any) Log.Write(_s, "[WARNING] " + _miSleep.Text);
                else if (_sleepWasOn == true) Log.Write(_s, Lang.T("log.sleepoff"));
                _sleepWasOn = st.Any;
            }
        }

        void FixSleep()
        {
            string err = PowerPlan.DisableAll();
            if (err != null) Log.Write(_s, "[ERROR] " + err);
            CheckSleep();
        }

        bool IsPostponed => DateTime.Now < _postponeUntil;

        void Postpone(int hours)
        {
            _postponeUntil = DateTime.Now.AddHours(hours);
            CancelCountdown(Lang.T("reason.postponed"));
            Log.Write(_s, Lang.T("log.postponed", hours, _postponeUntil.ToString("HH:mm")));
            UpdateTray(Native.IdleSeconds());
        }

        void HideTrayForever()
        {
            var r = MessageBox.Show(Lang.T("hide.confirm", AppInfo.GuiExe), AppInfo.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (r != DialogResult.OK) return;
            _s.ShowTray = false;
            try { _s.Save(); _stamp = Settings.FileStamp(); } catch (Exception ex) { Log.Write(_s, "[ERROR] save: " + ex.Message); }
            _tray.Visible = false;
            Log.Write(_s, Lang.T("log.trayhidden"));
        }

        void OpenLog()
        {
            try
            {
                Paths.EnsureData();
                if (!File.Exists(Paths.LogFile)) File.WriteAllText(Paths.LogFile, "");
                Process.Start(new ProcessStartInfo(Paths.LogFile) { UseShellExecute = true });
            }
            catch
            {
                try { Process.Start("notepad.exe", "\"" + Paths.LogFile + "\""); } catch { }
            }
        }

        void OpenGui()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(AppInfo.GuiExe)))
                    if (p.MainWindowHandle != IntPtr.Zero) { Native.ActivateWindow(p.MainWindowHandle); return; }
                Process.Start(new ProcessStartInfo(Paths.GuiPath) { WorkingDirectory = Paths.Root, UseShellExecute = true });
            }
            catch (Exception ex) { Log.Write(_s, "[ERROR] GUI: " + ex.Message); }
        }

        // ---------- Основной цикл ----------
        void Tick()
        {
            if (_stopEvent.WaitOne(0))
            {
                Log.Write(_s, Lang.T("log.stop"));
                ExitThread();
                return;
            }
            ReloadIfChanged();
            Theme.Poll();
            if ((DateTime.Now - _lastSleepCheck).TotalSeconds >= 10) CheckSleep();
            if (!_promoteDone && _tray.Visible && (DateTime.Now - _started).TotalSeconds > 4) PromoteTrayIcon();

            double idle = Native.IdleSeconds();
            DateTime now = DateTime.Now;

            if (_countdown && idle + 0.5 < _lastIdle)
                CancelCountdown(Lang.T("reason.activity"));
            _lastIdle = idle;

            if (_postponeUntil != DateTime.MinValue && now >= _postponeUntil)
            {
                _postponeUntil = DateTime.MinValue;
                Log.Write(_s, Lang.T("log.postexpired"));
            }

            bool suspended = _disabledUntilReboot || IsPostponed;

            if ((now - _lastLog).TotalSeconds >= LogEverySec)
            {
                _lastLog = now;
                Evaluate(true);
                string tag = suspended ? "[PAUSE]" : (_blocked ? "[BLOCK]" : "[OK]");
                Log.Write(_s, tag + " " + Lang.T("log.idle", Math.Round(idle / 60.0, 2)) + (_blocked ? " " + _blockInfo : ""));
            }

            if (suspended)
            {
                if (_countdown) CancelCountdown(Lang.T("reason.pause"));
                UpdateTray(idle);
                return;
            }

            double timeoutSec = _s.TimeoutMinutes * 60.0;
            double warnSec = _s.NotifyEnabled ? Math.Min(_s.NotifySeconds, timeoutSec) : 0;

            if (!_countdown && idle >= timeoutSec - warnSec)
            {
                Evaluate(false);
                if (!_blocked) StartCountdown(Math.Max(0, timeoutSec - idle));
            }

            if (_countdown && now >= _deadline)
            {
                Evaluate(true);
                if (_blocked) CancelCountdown(Lang.T("reason.block", _blockInfo));
                else if (Native.IdleSeconds() >= timeoutSec - 1) { DoShutdown(); return; }
                else CancelCountdown(Lang.T("reason.activity"));
            }

            UpdateTray(idle);
        }

        void ReloadIfChanged()
        {
            var st = Settings.FileStamp();
            if (st == _stamp) return;
            _stamp = st;
            bool hadFile = st != DateTime.MinValue;
            _s = Settings.Load();
            if (!hadFile) { try { _s.Save(); _stamp = Settings.FileStamp(); } catch { } }
            _tray.Visible = _s.ShowTray;
            _lastEval = DateTime.MinValue;
            Log.Write(_s, Lang.T("log.reloaded", _s.TimeoutMinutes,
                _s.NotifyEnabled ? _s.NotifySeconds + " s" : Lang.T("word.off"),
                Lang.T(_s.PowerCfgFilter ? "word.on" : "word.off")));
        }

        /// Проверка блокировок: powercfg + процессы-блокираторы.
        void Evaluate(bool force)
        {
            if (!force && (DateTime.Now - _lastEval).TotalSeconds < EvalCacheSec) return;
            _lastEval = DateTime.Now;
            var parts = new List<string>();

            string err;
            var all = PowerCfg.Query(out err);
            if (err != null)
            {
                _blockingRequests = new List<PowerRequest>();
                parts.Add(Lang.T("log.pcfgerr", err.Replace("\r", " ").Replace("\n", " ").Trim()));
                if (!_powercfgErrorLogged) { _powercfgErrorLogged = true; Log.Write(_s, "[ERROR] powercfg: " + err.Trim()); }
            }
            else
            {
                _blockingRequests = PowerCfg.Blocking(all, _s);
                if (_blockingRequests.Count > 0) parts.Add("POWERCFG: " + string.Join(" | ", _blockingRequests.Select(r => r.ToString())));
            }

            if (_s.KeepAwakeEnabled && _s.KeepAwakeProcs.Count > 0)
            {
                var running = Procs.RunningFrom(_s.KeepAwakeProcs);
                if (running.Count > 0) parts.Add(Lang.T("log.procs") + ": " + string.Join(", ", running));
            }

            _blocked = parts.Count > 0;
            _blockInfo = string.Join(" || ", parts);
        }

        void StartCountdown(double seconds)
        {
            _countdown = true;
            _deadline = DateTime.Now.AddSeconds(seconds);
            Log.Write(_s, "[WARNING] " + Lang.T("log.countdown", Math.Round(seconds)));
            if (_s.NotifyEnabled && seconds >= 1)
            {
                _notify = new NotifyForm(Lang.T("notify.title"), Lang.T("notify.text"), (int)Math.Ceiling(seconds));
                _notify.FormClosed += (s, e) => _notify = null;
                _notify.Show();
            }
            _tray.Icon = _icoAlert;
        }

        void CancelCountdown(string reason)
        {
            if (!_countdown) return;
            _countdown = false;
            Log.Write(_s, Lang.T("log.cancel", reason));
            var n = _notify;
            _notify = null;
            if (n != null && !n.IsDisposed) n.Close();
        }

        void DoShutdown()
        {
            Log.Write(_s, _dryRun ? "[DRY-RUN] " + Lang.T("log.dryshutdown") : Lang.T("log.shutdown"));
            _countdown = false;
            if (_notify != null && !_notify.IsDisposed) _notify.Close();
            if (_dryRun) return;
            try
            {
                Process.Start(new ProcessStartInfo("shutdown.exe", "/s /f /t 0") { UseShellExecute = false, CreateNoWindow = true });
            }
            catch (Exception ex) { Log.Write(_s, "[ERROR] shutdown: " + ex.Message); }
        }

        /// Пункт трея «Shutdown PC»: немедленное принудительное выключение, без отсчёта и без ожидания программ.
        void ForceShutdown()
        {
            Log.Write(_s, (_dryRun ? "[DRY-RUN] " : "") + Lang.T("log.forceshutdown"));
            if (_dryRun) return;
            try
            {
                Process.Start(new ProcessStartInfo("shutdown.exe", "/s /f /t 0") { UseShellExecute = false, CreateNoWindow = true });
            }
            catch (Exception ex) { Log.Write(_s, "[ERROR] shutdown: " + ex.Message); }
        }

        /// Windows 11 прячет новые иконки в «^». При первом появлении закрепляем иконку на панели.
        /// Если пользователь потом сам уберёт её в настройках Windows (IsPromoted=0) — не трогаем.
        void PromoteTrayIcon()
        {
            _promoteDone = true;
            try
            {
                using (var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings"))
                {
                    if (root == null) return;
                    foreach (var name in root.GetSubKeyNames())
                        using (var k = root.OpenSubKey(name, true))
                        {
                            var path = k?.GetValue("ExecutablePath") as string;
                            if (path == null || !string.Equals(path, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) continue;
                            if (k.GetValue("IsPromoted") == null)
                            {
                                k.SetValue("IsPromoted", 1, Microsoft.Win32.RegistryValueKind.DWord);
                                Log.Write(_s, Lang.T("log.promoted"));
                            }
                        }
                }
            }
            catch (Exception ex) { Log.Write(_s, "[ERROR] tray promote: " + ex.Message); }
        }

        // ---------- Трей ----------
        string StatusText(double idle)
        {
            if (_disabledUntilReboot) return Lang.T("tray.disabled");
            if (IsPostponed) return Lang.T("tray.postponed", _postponeUntil.ToString("HH:mm"));
            if (_countdown) return Lang.T("tray.countdown", Math.Max(0, (int)(_deadline - DateTime.Now).TotalSeconds));
            string s = Lang.T("tray.idle", (int)(idle / 60), _s.TimeoutMinutes);
            if (_blocked) s += " " + Lang.T("tray.blocked");
            return s;
        }

        void UpdateTray(double idle)
        {
            Icon ico = _disabledUntilReboot ? _icoOff : IsPostponed ? _icoPaused : _countdown ? _icoAlert : _icoActive;
            if (_tray.Icon != ico) _tray.Icon = ico;
            string text = AppInfo.Name + ": " + StatusText(idle);
            if (text.Length > 63) text = text.Substring(0, 63);
            if (_tray.Text != text) _tray.Text = text;
        }

        protected override void ExitThreadCore()
        {
            _timer.Stop();
            _tray.Visible = false;
            _tray.Dispose();
            base.ExitThreadCore();
        }
    }
}
