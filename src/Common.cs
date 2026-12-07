// idShutdown — общий код (GUI + агент)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Media;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace IdShutdown
{
    public static class AppInfo
    {
        public const string Version = "26.12.6";
        public const string Name = "idShutdown";
        public const string TaskName = @"\idShutdown\idShutdown Agent";
        public const string AgentExe = "idShutdownAgent.exe";
        public const string GuiExe = "idShutdown.exe";
        public const string GuiMutex = @"Local\idShutdown.GUI";
        public const string AgentMutex = @"Local\idShutdown.Agent";
        public const string AgentStopEvent = @"Local\idShutdown.AgentStop";
    }

    // ---------------- Пути ----------------
    public static class Paths
    {
        static string _root;

        /// Корень приложения: папка, где лежит idShutdown.exe (агент лежит в Root\App).
        public static string Root
        {
            get
            {
                if (_root == null)
                {
                    string dir = Path.GetDirectoryName(Application.ExecutablePath);
                    if (string.Equals(Path.GetFileName(dir), "App", StringComparison.OrdinalIgnoreCase)
                        && File.Exists(Path.Combine(Path.GetDirectoryName(dir), AppInfo.GuiExe)))
                        dir = Path.GetDirectoryName(dir);
                    _root = dir;
                }
                return _root;
            }
        }
        public static string AppDir => Path.Combine(Root, "App");
        public static string DataDir => Path.Combine(Root, "Data");
        public static string SettingsFile => Path.Combine(DataDir, "settings.ini");
        public static string LogFile => Path.Combine(DataDir, "idShutdown.log");
        public static string GuiPath => Path.Combine(Root, AppInfo.GuiExe);
        public static string AgentPath => Path.Combine(AppDir, AppInfo.AgentExe);

        public static void EnsureData()
        {
            if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
        }
    }

    // ---------------- Настройки ----------------
    public class Settings
    {
        public static readonly string[] RequestTypes = { "PROCESS", "SERVICE", "DRIVER" };
        public static readonly string[] Sections = { "DISPLAY", "SYSTEM", "AWAYMODE", "EXECUTION", "PERFBOOST", "ACTIVELOCKSCREEN" };

        public int TimeoutMinutes = 30;
        public bool ShowTray = true;

        public bool NotifyEnabled = true;
        public int NotifySeconds = 60;

        public bool PowerCfgFilter = true;
        public HashSet<string> IgnoreTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SERVICE", "DRIVER" };
        public HashSet<string> IgnoreSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool IgnoreProcEnabled = false;
        public List<string> IgnoreProcs = new List<string> { "Spotify.exe", "Code.exe", "reaper.exe" };

        public bool KeepAwakeEnabled = false;
        public List<string> KeepAwakeProcs = new List<string>();

        public bool LogEnabled = true;
        public int LogSizeMB = 10;

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(Paths.SettingsFile)) return s;
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in ReadAllLinesShared(Paths.SettingsFile))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line[0] == ';' || line[0] == '#' || line[0] == '[') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    d[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
                s.TimeoutMinutes = Clamp(GetInt(d, "TimeoutMinutes", s.TimeoutMinutes), 1, 1440);
                s.ShowTray = GetBool(d, "ShowTray", s.ShowTray);
                s.NotifyEnabled = GetBool(d, "NotifyEnabled", s.NotifyEnabled);
                s.NotifySeconds = Clamp(GetInt(d, "NotifySeconds", s.NotifySeconds), 5, 3600);
                s.PowerCfgFilter = GetBool(d, "PowerCfgFilter", s.PowerCfgFilter);
                if (d.ContainsKey("IgnoreTypes")) s.IgnoreTypes = new HashSet<string>(SplitList(d["IgnoreTypes"]), StringComparer.OrdinalIgnoreCase);
                if (d.ContainsKey("IgnoreSections")) s.IgnoreSections = new HashSet<string>(SplitList(d["IgnoreSections"]), StringComparer.OrdinalIgnoreCase);
                s.IgnoreProcEnabled = GetBool(d, "IgnoreProcEnabled", s.IgnoreProcEnabled);
                if (d.ContainsKey("IgnoreProcs")) s.IgnoreProcs = SplitList(d["IgnoreProcs"]);
                s.KeepAwakeEnabled = GetBool(d, "KeepAwakeEnabled", s.KeepAwakeEnabled);
                if (d.ContainsKey("KeepAwakeProcs")) s.KeepAwakeProcs = SplitList(d["KeepAwakeProcs"]);
                s.LogEnabled = GetBool(d, "LogEnabled", s.LogEnabled);
                s.LogSizeMB = Clamp(GetInt(d, "LogSizeMB", s.LogSizeMB), 1, 1024);
            }
            catch { }
            return s;
        }

        public void Save()
        {
            Paths.EnsureData();
            var sb = new StringBuilder();
            sb.AppendLine("; idShutdown settings (ver. " + AppInfo.Version + ")");
            sb.AppendLine("TimeoutMinutes=" + TimeoutMinutes);
            sb.AppendLine("ShowTray=" + B(ShowTray));
            sb.AppendLine("NotifyEnabled=" + B(NotifyEnabled));
            sb.AppendLine("NotifySeconds=" + NotifySeconds);
            sb.AppendLine("PowerCfgFilter=" + B(PowerCfgFilter));
            sb.AppendLine("IgnoreTypes=" + string.Join("|", IgnoreTypes));
            sb.AppendLine("IgnoreSections=" + string.Join("|", IgnoreSections));
            sb.AppendLine("IgnoreProcEnabled=" + B(IgnoreProcEnabled));
            sb.AppendLine("IgnoreProcs=" + string.Join("|", IgnoreProcs));
            sb.AppendLine("KeepAwakeEnabled=" + B(KeepAwakeEnabled));
            sb.AppendLine("KeepAwakeProcs=" + string.Join("|", KeepAwakeProcs));
            sb.AppendLine("LogEnabled=" + B(LogEnabled));
            sb.AppendLine("LogSizeMB=" + LogSizeMB);
            string tmp = Paths.SettingsFile + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(Paths.SettingsFile)) File.Replace(tmp, Paths.SettingsFile, null);
            else File.Move(tmp, Paths.SettingsFile);
        }

        /// Добавляет exe в игнорируемые и включает фильтр. true — если список изменился.
        public bool AddIgnore(string exe)
        {
            exe = Procs.NormalizeExe(exe);
            if (exe.Length == 0) return false;
            bool changed = !IgnoreProcEnabled || !PowerCfgFilter;
            IgnoreProcEnabled = true;
            PowerCfgFilter = true;
            if (!IgnoreProcs.Any(x => x.Equals(exe, StringComparison.OrdinalIgnoreCase))) { IgnoreProcs.Add(exe); changed = true; }
            return changed;
        }

        public static DateTime FileStamp()
        {
            try { return File.Exists(Paths.SettingsFile) ? File.GetLastWriteTimeUtc(Paths.SettingsFile) : DateTime.MinValue; }
            catch { return DateTime.MinValue; }
        }

        static string[] ReadAllLinesShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
                return sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        }
        static string B(bool v) => v ? "1" : "0";
        static int Clamp(int v, int min, int max) => v < min ? min : (v > max ? max : v);
        static int GetInt(Dictionary<string, string> d, string k, int def)
        {
            int v; string s;
            return d.TryGetValue(k, out s) && int.TryParse(s, out v) ? v : def;
        }
        static bool GetBool(Dictionary<string, string> d, string k, bool def)
        {
            string s;
            if (!d.TryGetValue(k, out s)) return def;
            s = s.ToLowerInvariant();
            return s == "1" || s == "true" || s == "yes" || s == "on";
        }
        static List<string> SplitList(string s) =>
            s.Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---------------- Лог ----------------
    public static class Log
    {
        static readonly object _lock = new object();

        public static void Write(Settings s, string msg)
        {
            if (s == null || !s.LogEnabled) return;
            lock (_lock)
            {
                try
                {
                    Paths.EnsureData();
                    Trim(s.LogSizeMB);
                    File.AppendAllText(Paths.LogFile,
                        "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + msg + Environment.NewLine,
                        new UTF8Encoding(false));
                }
                catch { }
            }
        }

        /// При превышении лимита оставляет последнюю половину лога.
        static void Trim(int limitMB)
        {
            var fi = new FileInfo(Paths.LogFile);
            if (!fi.Exists) return;
            long limit = (long)limitMB * 1024 * 1024;
            if (fi.Length <= limit) return;
            byte[] all = File.ReadAllBytes(Paths.LogFile);
            int start = all.Length - (int)(limit / 2);
            if (start < 0) start = 0;
            int nl = Array.IndexOf(all, (byte)'\n', start);
            start = nl < 0 ? all.Length : nl + 1;
            using (var fs = new FileStream(Paths.LogFile, FileMode.Create, FileAccess.Write, FileShare.Read))
                fs.Write(all, start, all.Length - start);
        }

        public static void Clear()
        {
            lock (_lock)
            {
                if (File.Exists(Paths.LogFile))
                    using (new FileStream(Paths.LogFile, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite)) { }
            }
        }
    }

    // ---------------- WinAPI ----------------
    public static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr handle);

        /// Время простоя пользователя в секундах.
        public static double IdleSeconds()
        {
            var li = new LASTINPUTINFO();
            li.cbSize = (uint)Marshal.SizeOf(li);
            if (!GetLastInputInfo(ref li)) return 0;
            uint now = unchecked((uint)Environment.TickCount);
            return unchecked(now - li.dwTime) / 1000.0;
        }

        public static bool IsElevated()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static void ActivateWindow(IntPtr h)
        {
            if (h == IntPtr.Zero) return;
            if (IsIconic(h)) ShowWindow(h, 9 /*SW_RESTORE*/);
            else ShowWindow(h, 5 /*SW_SHOW*/);
            SetForegroundWindow(h);
        }
    }

    // ---------------- Иконки ----------------
    public static class Icons
    {
        public static readonly Color Active = Color.FromArgb(46, 160, 67);
        public static readonly Color Paused = Color.FromArgb(230, 160, 20);
        public static readonly Color Off = Color.FromArgb(140, 140, 140);
        public static readonly Color Alert = Color.FromArgb(215, 50, 50);

        /// Символ питания на круглой подложке.
        public static Bitmap Draw(int size, Color color)
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                float pad = size * 0.04f;
                using (var b = new SolidBrush(color))
                    g.FillEllipse(b, pad, pad, size - 2 * pad, size - 2 * pad);
                float w = Math.Max(1.6f, size * 0.11f);
                using (var p = new Pen(Color.White, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    float r = size * 0.25f, c = size / 2f;
                    g.DrawArc(p, c - r, c - r + size * 0.03f, 2 * r, 2 * r, -55, 290);
                    g.DrawLine(p, c, size * 0.19f, c, size * 0.48f);
                }
            }
            return bmp;
        }

        public static Icon MakeIcon(int size, Color color)
        {
            using (var bmp = Draw(size, color))
            {
                IntPtr h = bmp.GetHicon();
                var tmp = Icon.FromHandle(h);
                var ico = (Icon)tmp.Clone();
                tmp.Dispose();
                Native.DestroyIcon(h);
                return ico;
            }
        }

        public static Icon AppIcon()
        {
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { return MakeIcon(32, Active); }
        }
    }

    // ---------------- Автозапуск (Планировщик задач) ----------------
    public static class Service
    {
        public static bool IsInstalled()
        {
            int code; string output;
            Run("schtasks.exe", "/query /tn \"" + AppInfo.TaskName + "\"", out code, out output);
            return code == 0;
        }

        public static bool IsRunning() => AgentProcesses().Length > 0;

        public static Process[] AgentProcesses() =>
            Process.GetProcessesByName(Path.GetFileNameWithoutExtension(AppInfo.AgentExe));

        /// Требует прав администратора.
        public static string Install()
        {
            if (!File.Exists(Paths.AgentPath)) return Lang.T("err.notfound", Paths.AgentPath);
            string user;
            using (var id = WindowsIdentity.GetCurrent()) user = id.User.Value;
            string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>idShutdown: выключение ПК при бездействии (ver. " + AppInfo.Version + ")</Description></RegistrationInfo>\r\n" +
"  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + user + "</UserId></LogonTrigger></Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + user + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
"    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
"    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
"    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
"    <Enabled>true</Enabled>\r\n" +
"    <Hidden>false</Hidden>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>6</Priority>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>\"" + Esc(Paths.AgentPath) + "\"</Command><WorkingDirectory>" + Esc(Paths.AppDir) + "</WorkingDirectory></Exec></Actions>\r\n" +
"</Task>\r\n";
            string tmp = Path.Combine(Path.GetTempPath(), "idShutdown_task.xml");
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            int code; string output;
            Run("schtasks.exe", "/create /f /tn \"" + AppInfo.TaskName + "\" /xml \"" + tmp + "\"", out code, out output);
            try { File.Delete(tmp); } catch { }
            if (code != 0) return "schtasks /create: " + output.Trim();
            Run("schtasks.exe", "/run /tn \"" + AppInfo.TaskName + "\"", out code, out output);
            if (code != 0) return "schtasks /run: " + output.Trim();
            return null;
        }

        /// Требует прав администратора.
        public static string Uninstall()
        {
            int code; string output;
            // Мягкая остановка через именованное событие, затем принудительно
            try
            {
                System.Threading.EventWaitHandle ev;
                if (System.Threading.EventWaitHandle.TryOpenExisting(AppInfo.AgentStopEvent, out ev))
                    using (ev) ev.Set();
            }
            catch { }
            foreach (var p in AgentProcesses())
                try { if (!p.WaitForExit(5000)) { p.Kill(); p.WaitForExit(3000); } } catch { }
            Run("schtasks.exe", "/end /tn \"" + AppInfo.TaskName + "\"", out code, out output);
            if (IsInstalled())
            {
                Run("schtasks.exe", "/delete /f /tn \"" + AppInfo.TaskName + "\"", out code, out output);
                if (code != 0) return "schtasks /delete: " + output.Trim();
            }
            // Удаляем пустую папку задач \idShutdown (ошибки игнорируем)
            try
            {
                Type t = Type.GetTypeFromProgID("Schedule.Service");
                dynamic ts = Activator.CreateInstance(t);
                ts.Connect();
                ts.GetFolder("\\").DeleteFolder("idShutdown", 0);
            }
            catch { }
            return null;
        }

        static string Esc(string s) => System.Security.SecurityElement.Escape(s);

        public static void Run(string exe, string args, out int code, out string output)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.GetEncoding(866), StandardErrorEncoding = Encoding.GetEncoding(866)
            };
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(30000);
                output += err.Result;
                code = p.HasExited ? p.ExitCode : -1;
            }
        }
    }

    // ---------------- POWERCFG ----------------
    public class PowerRequest
    {
        public string Section, Type, Name, Details;
        /// Имя файла источника (для [PROCESS] — exe).
        public string Exe { get { string n = (Name ?? "").Replace('/', '\\'); return n.Substring(n.LastIndexOf('\\') + 1); } }
        public override string ToString() =>
            Section + ":[" + Type + "] " + Name + (string.IsNullOrEmpty(Details) ? "" : " (" + Details + ")");
    }

    public static class PowerCfg
    {
        static readonly Regex SectionRx = new Regex(@"^([A-Z]+):\s*$");
        static readonly Regex EntryRx = new Regex(@"^\[([A-Z]+)\]\s*(.*)$");

        public static List<PowerRequest> Query(out string error)
        {
            error = null;
            var list = new List<PowerRequest>();
            int code; string output;
            try { Service.Run("powercfg.exe", "/requests", out code, out output); }
            catch (Exception ex) { error = ex.Message; return list; }
            if (code != 0) { error = output.Trim(); return list; }
            string section = "";
            PowerRequest last = null;
            foreach (var raw in output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                string line = raw.Trim();
                if (line.Length == 0) { last = null; continue; }
                var m = SectionRx.Match(line);
                if (m.Success) { section = m.Groups[1].Value; last = null; continue; }
                m = EntryRx.Match(line);
                if (m.Success)
                {
                    last = new PowerRequest { Section = section, Type = m.Groups[1].Value, Name = m.Groups[2].Value.Trim() };
                    list.Add(last);
                    continue;
                }
                if (last != null)
                    last.Details = string.IsNullOrEmpty(last.Details) ? line : last.Details + " " + line;
            }
            return list;
        }

        /// Отбирает запросы, которые реально блокируют выключение, по настройкам.
        public static List<PowerRequest> Blocking(List<PowerRequest> all, Settings s)
        {
            if (!s.PowerCfgFilter) return all;
            return all.Where(r =>
                !s.IgnoreTypes.Contains(r.Type) &&
                !s.IgnoreSections.Contains(r.Section) &&
                !(s.IgnoreProcEnabled && s.IgnoreProcs.Any(p => MatchesExe(r.Name, p)))).ToList();
        }

        static bool MatchesExe(string requestName, string exe)
        {
            if (string.IsNullOrWhiteSpace(exe)) return false;
            string n = requestName.Replace('/', '\\');
            string file = n.Substring(n.LastIndexOf('\\') + 1);
            string e = exe.Trim();
            if (string.Equals(file, e, StringComparison.OrdinalIgnoreCase)) return true;
            if (!e.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(file, e + ".exe", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    public static class Procs
    {
        public static string NormalizeExe(string s)
        {
            s = (s ?? "").Trim().Trim('"');
            if (s.Length == 0) return s;
            s = Path.GetFileName(s);
            if (!s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s += ".exe";
            return s;
        }

        /// Список запущенных процессов из перечня (имена .exe).
        public static List<string> RunningFrom(IEnumerable<string> exes)
        {
            var running = new HashSet<string>(
                Process.GetProcesses().Select(p => { try { return p.ProcessName; } catch { return ""; } }),
                StringComparer.OrdinalIgnoreCase);
            return exes.Where(e => running.Contains(Path.GetFileNameWithoutExtension(e))).ToList();
        }
    }

    // ---------------- Спящий режим / гибернация (таймауты активной схемы питания) ----------------
    public static class PowerPlan
    {
        static Guid SubSleep = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20");
        static Guid StandbyIdle = new Guid("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
        static Guid HibernateIdle = new Guid("9d7815a6-7ee4-497e-8888-515a05f02364");

        [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
        [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }

        public struct State
        {
            public bool SleepOn, HibernateOn;
            public bool Any => SleepOn || HibernateOn;
        }

        static bool HasBattery()
        {
            SYSTEM_POWER_STATUS s;
            return GetSystemPowerStatus(out s) && (s.BatteryFlag & 128) == 0 && s.BatteryFlag != 255;
        }

        static bool ActiveScheme(out Guid scheme)
        {
            scheme = Guid.Empty;
            IntPtr p;
            if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return false;
            scheme = (Guid)Marshal.PtrToStructure(p, typeof(Guid));
            LocalFree(p);
            return true;
        }

        /// Сон/гибернация «включены», если у активной схемы ненулевой таймаут (от сети; от батареи — только если она есть).
        /// Отключение мониторов не учитывается.
        public static State Read()
        {
            var st = new State();
            Guid scheme;
            if (!ActiveScheme(out scheme)) return st;
            bool battery = HasBattery();
            st.SleepOn = Timeout(scheme, StandbyIdle, battery) > 0;
            st.HibernateOn = Timeout(scheme, HibernateIdle, battery) > 0;
            return st;
        }

        static uint Timeout(Guid scheme, Guid setting, bool battery)
        {
            uint ac = 0, dc = 0;
            PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref SubSleep, ref setting, out ac);
            if (battery) PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref SubSleep, ref setting, out dc);
            return Math.Max(ac, dc);
        }

        /// Выставляет «никогда» для сна и гибернации (сеть и батарея). null — успех, иначе текст ошибки.
        public static string DisableAll()
        {
            Guid scheme;
            uint rc = 1;
            if (ActiveScheme(out scheme))
            {
                rc = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref SubSleep, ref StandbyIdle, 0)
                   | PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref SubSleep, ref StandbyIdle, 0)
                   | PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref SubSleep, ref HibernateIdle, 0)
                   | PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref SubSleep, ref HibernateIdle, 0);
                if (rc == 0) rc = PowerSetActiveScheme(IntPtr.Zero, ref scheme); // применить изменения
            }
            if (rc != 0)
            {
                // запасной путь — powercfg
                foreach (var a in new[] { "standby-timeout-ac 0", "standby-timeout-dc 0", "hibernate-timeout-ac 0", "hibernate-timeout-dc 0" })
                {
                    int code; string o;
                    try { Service.Run("powercfg.exe", "/change " + a, out code, out o); } catch { }
                }
            }
            return Read().Any ? "powercfg: failed to change sleep settings (code " + rc + ")" : null;
        }
    }
}