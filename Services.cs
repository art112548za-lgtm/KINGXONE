using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;

namespace XoneUncrownedKings;

public static class Logger
{
    public static ObservableCollection<string> Entries { get; } = new();
    public static string DataDir { get; } =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XoneUncrownedKings");
    public static string LogFile => System.IO.Path.Combine(DataDir, "activity.log");
    static readonly object Gate = new();

    public static void Info(string m) => Write("INFO", m);
    public static void Ok(string m) => Write("OK", m);
    public static void Warn(string m) => Write("WARN", m);
    public static void Error(string m) => Write("ERROR", m);

    static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {level,-5} {message}";
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(LogFile, line + Environment.NewLine);
            }
        }
        catch { }
        var d = Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) Add(line);
        else d.BeginInvoke(new Action(() => Add(line)));
    }

    static void Add(string line)
    {
        Entries.Add(line);
        while (Entries.Count > 300) Entries.RemoveAt(0);
    }
}

[StructLayout(LayoutKind.Sequential)]
struct MEMORYSTATUSEX
{
    public uint dwLength;
    public uint dwMemoryLoad;
    public ulong ullTotalPhys;
    public ulong ullAvailPhys;
    public ulong ullTotalPageFile;
    public ulong ullAvailPageFile;
    public ulong ullTotalVirtual;
    public ulong ullAvailVirtual;
    public ulong ullAvailExtendedVirtual;
}

public static class Sys
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("psapi.dll")]
    static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    public static DateTime BootTimeUtc() => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    public static (double UsedPct, double UsedGb, double TotalGb, double AvailMb) Memory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return (0, 0, 0, 0);
        double total = m.ullTotalPhys, avail = m.ullAvailPhys;
        return ((total - avail) / total * 100.0, (total - avail) / 1073741824.0, total / 1073741824.0, avail / 1048576.0);
    }

    public static bool IsAdmin()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    public static string CpuName()
    {
        try
        {
            var v = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
                "ProcessorNameString", null) as string;
            return string.IsNullOrWhiteSpace(v) ? "Processor" : Regex.Replace(v.Trim(), @"\s+", " ");
        }
        catch { return "Processor"; }
    }

    public static async Task<(int Code, string Output)> RunAsync(string file, string args)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + file);
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, (await o) + (await e));
    }

    public static Task<(int Code, string Output)> PsAsync(string script)
    {
        var enc = Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference='Stop'; " + script));
        return RunAsync("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " + enc);
    }

    public static void Ensure((int Code, string Output) r, string what)
    {
        if (r.Code != 0)
            throw new InvalidOperationException($"{what} failed (exit {r.Code}): {r.Output.Trim()}");
    }

    /// <summary>Runs a command; logs a warning instead of throwing when it fails.</summary>
    public static async Task TryAsync(string file, string args, string what)
    {
        try
        {
            var r = await RunAsync(file, args);
            if (r.Code != 0) Logger.Warn($"{what}: skipped (exit {r.Code}).");
        }
        catch (Exception ex) { Logger.Warn($"{what}: skipped ({ex.Message})."); }
    }

    /// <summary>Deletes files inside a folder (keeps the folder itself). Returns bytes freed.</summary>
    public static long CleanDir(string dir)
    {
        long freed = 0;
        if (!Directory.Exists(dir)) return 0;
        var opt = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", opt))
            {
                try { var fi = new FileInfo(f); long len = fi.Length; fi.Delete(); freed += len; } catch { }
            }
            foreach (var d in Directory.EnumerateDirectories(dir))
            {
                try { Directory.Delete(d, true); } catch { }
            }
        }
        catch { }
        return freed;
    }

    public static string FiveMAppDir =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiveM", "FiveM.app");

    public static async Task<long> DeepCleanAsync()
    {
        long freed = 0;
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        freed += CleanDir(System.IO.Path.GetTempPath());
        freed += CleanDir(System.IO.Path.Combine(win, "Temp"));
        freed += CleanDir(System.IO.Path.Combine(win, "Minidump"));
        freed += CleanDir(System.IO.Path.Combine(local, "CrashDumps"));
        freed += CleanDir(System.IO.Path.Combine(common, @"Microsoft\Windows\WER\ReportArchive"));
        freed += CleanDir(System.IO.Path.Combine(common, @"Microsoft\Windows\WER\ReportQueue"));

        await TryAsync("net.exe", "stop wuauserv", "Stop Windows Update service");
        await TryAsync("net.exe", "stop bits", "Stop BITS service");
        freed += CleanDir(System.IO.Path.Combine(win, @"SoftwareDistribution\Download"));
        await TryAsync("net.exe", "start bits", "Start BITS service");
        await TryAsync("net.exe", "start wuauserv", "Start Windows Update service");

        try { SHEmptyRecycleBin(IntPtr.Zero, null, 7); } catch { }
        return freed;
    }

    public static (int Count, double FreedMb) ClearRam()
    {
        double before = Memory().AvailMb;
        int n = 0;
        foreach (var p in Process.GetProcesses())
        {
            try { if (p.Id > 4 && EmptyWorkingSet(p.Handle)) n++; }
            catch { }
            finally { p.Dispose(); }
        }
        Thread.Sleep(600);
        return (n, Math.Max(0, Memory().AvailMb - before));
    }

    public static async Task PingTestAsync()
    {
        foreach (var host in new[] { "1.1.1.1", "8.8.8.8", "google.com" })
        {
            var times = new List<long>();
            int lost = 0;
            using var p = new Ping();
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    var r = await p.SendPingAsync(host, 1500);
                    if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime); else lost++;
                }
                catch { lost++; }
            }
            Logger.Info(times.Count > 0
                ? $"Ping {host}: min {times.Min()} / avg {times.Average():0} / max {times.Max()} ms, lost {lost}/4"
                : $"Ping {host}: no reply");
        }
    }
}

public static class RegistryTools
{
    static RegistryKey Root(string hive) => RegistryKey.OpenBaseKey(
        hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);

    /// <summary>Backs up original values (first time only) then writes the new ones.</summary>
    public static void Apply(string id, List<RegOp> ops, AppState st)
    {
        if (!st.Backups.ContainsKey(id))
        {
            var list = new List<RegBackup>();
            foreach (var op in ops)
            {
                var b = new RegBackup { Hive = op.Hive, Path = op.Path, Name = op.Name };
                using var root = Root(op.Hive);
                using var k = root.OpenSubKey(op.Path);
                if (k != null)
                {
                    var v = k.GetValue(op.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (v != null)
                    {
                        b.Existed = true;
                        b.Kind = k.GetValueKind(op.Name).ToString();
                        b.Value = Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                    }
                }
                list.Add(b);
            }
            st.Backups[id] = list;
            st.Save();
        }

        foreach (var op in ops)
        {
            using var root = Root(op.Hive);
            using var k = root.CreateSubKey(op.Path, true);
            k.SetValue(op.Name, op.Value, op.Kind == RegKind.DWord ? RegistryValueKind.DWord : RegistryValueKind.String);
        }
    }

    public static void Restore(string id, AppState st)
    {
        if (!st.Backups.TryGetValue(id, out var list)) return;
        foreach (var b in list)
        {
            using var root = Root(b.Hive);
            if (b.Existed)
            {
                var kind = Enum.Parse<RegistryValueKind>(b.Kind);
                object val = kind == RegistryValueKind.DWord ? int.Parse(b.Value) : b.Value;
                using var k = root.CreateSubKey(b.Path, true);
                k.SetValue(b.Name, val, kind);
            }
            else
            {
                using var k = root.OpenSubKey(b.Path, true);
                k?.DeleteValue(b.Name, false);
            }
        }
        st.Backups.Remove(id);
        st.Save();
    }
}

/// <summary>Enable/disable startup apps using the same switch Task Manager uses (StartupApproved).</summary>
public static class StartupManager
{
    const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    static RegistryKey Root(string hive) => RegistryKey.OpenBaseKey(
        hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);

    public static List<StartupItem> Load()
    {
        var list = new List<StartupItem>();
        foreach (var hive in new[] { "HKCU", "HKLM" })
        {
            try
            {
                using var root = Root(hive);
                using var run = root.OpenSubKey(RunPath);
                if (run == null) continue;
                using var ap = root.OpenSubKey(ApprPath);
                foreach (var name in run.GetValueNames())
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var cmd = run.GetValue(name)?.ToString() ?? "";
                    bool enabled = true;
                    if (ap?.GetValue(name) is byte[] b && b.Length > 0 && (b[0] & 1) == 1) enabled = false;
                    list.Add(new StartupItem(name, cmd, hive, enabled));
                }
            }
            catch { }
        }
        return list;
    }

    public static void Set(StartupItem item, bool enabled)
    {
        using var root = Root(item.Hive);
        using var k = root.CreateSubKey(ApprPath, true);
        var data = new byte[12];
        if (enabled) data[0] = 2;
        else
        {
            data[0] = 3;
            BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        }
        k.SetValue(item.Name, data, RegistryValueKind.Binary);
    }
}

/// <summary>Curated list of background apps the user can close (only what they select).</summary>
public static class Boost
{
    public static List<AppItem> Apps { get; } = new()
    {
        new AppItem("OneDrive", "Cloud sync client", new[] { "OneDrive" }, true),
        new AppItem("Microsoft Teams", "Chat & meetings", new[] { "ms-teams", "Teams" }, true),
        new AppItem("Skype", "Messaging", new[] { "Skype", "SkypeApp", "SkypeBackgroundHost" }, true),
        new AppItem("Phone Link", "Android/iPhone link", new[] { "PhoneExperienceHost", "YourPhone" }, true),
        new AppItem("Widgets", "Windows 11 widgets", new[] { "Widgets", "WidgetService" }, true),
        new AppItem("Updaters", "Google / Edge background updaters", new[] { "GoogleUpdate", "MicrosoftEdgeUpdate" }, true),
        new AppItem("Adobe background", "Creative Cloud helpers", new[] { "AdobeIPCBroker", "Adobe Desktop Service", "CCXProcess", "Creative Cloud Helper" }, true),
        new AppItem("Dropbox / Google Drive", "File sync", new[] { "Dropbox", "GoogleDriveFS" }, false),
        new AppItem("Discord", "Voice chat (close only if you don't need it)", new[] { "Discord" }, false),
        new AppItem("Spotify", "Music player", new[] { "Spotify" }, false),
        new AppItem("Steam", "Launcher & web helper", new[] { "steam", "steamwebhelper" }, false),
        new AppItem("Epic Games Launcher", "Launcher & web helper", new[] { "EpicGamesLauncher", "EpicWebHelper" }, false),
        new AppItem("Wallpaper Engine", "Animated wallpaper", new[] { "wallpaper32", "wallpaper64", "wallpaperservice32" }, false),
    };

    public static Dictionary<string, int> GetRunningCounts()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var n = p.ProcessName;
                counts[n] = counts.TryGetValue(n, out var c) ? c + 1 : 1;
            }
            catch { }
            finally { p.Dispose(); }
        }
        return counts;
    }

    public static int Close(IEnumerable<AppItem> items)
    {
        int n = 0;
        foreach (var name in items.SelectMany(i => i.Procs).Distinct())
        {
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try { proc.Kill(true); n++; }
                catch { }
                finally { proc.Dispose(); }
            }
        }
        return n;
    }
}

public static class GameTools
{
    static readonly object Gate = new();

    /// <summary>Sets High priority on running FiveM / GTA V processes. Pass a set to only boost each PID once.</summary>
    public static int BoostRunningGames(HashSet<int>? seen)
    {
        int n = 0;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var name = p.ProcessName;
                bool game = name.Equals("GTA5", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("FiveM", StringComparison.OrdinalIgnoreCase)
                    || (name.StartsWith("FiveM", StringComparison.OrdinalIgnoreCase)
                        && name.Contains("GTAProcess", StringComparison.OrdinalIgnoreCase));
                if (!game) continue;
                if (seen != null) { lock (Gate) { if (!seen.Add(p.Id)) continue; } }
                if (p.PriorityClass != ProcessPriorityClass.High)
                {
                    p.PriorityClass = ProcessPriorityClass.High;
                    n++;
                    Logger.Ok($"Game detected: {name} -> High priority.");
                }
            }
            catch { }
            finally { p.Dispose(); }
        }
        return n;
    }
}

public static class Engine
{
    public static bool RestartPending => Catalog.All.Any(m => m.RestartPending);
    public static event Action? Changed;
    static bool _restorePointTried;

    static async Task EnsureRestorePointAsync()
    {
        if (_restorePointTried || !AppState.Current.RestorePointEnabled) return;
        _restorePointTried = true;
        Logger.Info("Creating system restore point (this can take a moment)...");
        try
        {
            var r = await Sys.PsAsync("Checkpoint-Computer -Description 'XONE UNCROWNED KINGS' -RestorePointType MODIFY_SETTINGS");
            if (r.Code == 0) Logger.Ok("Restore point created.");
            else Logger.Warn("Restore point skipped (System Protection off, or one was created in the last 24h).");
        }
        catch (Exception ex) { Logger.Warn("Restore point skipped: " + ex.Message); }
    }

    public static async Task ApplyManyAsync(IEnumerable<TweakModule> modules)
    {
        foreach (var m in modules.ToList()) await ApplyAsync(m);
    }

    public static async Task ApplyAsync(TweakModule m)
    {
        if (m.IsBusy) return;
        m.IsBusy = true;
        bool wasActive = m.IsActive;
        try
        {
            await EnsureRestorePointAsync();
            Logger.Info($"Applying: {m.Title}...");
            var st = AppState.Current;
            await Task.Run(async () =>
            {
                var ops = m.GetRegOps();
                if (ops.Count > 0) RegistryTools.Apply(m.Id, ops, st);
                if (m.ApplyAction != null) await m.ApplyAction(st);
            });
            if (!m.OneShot)
            {
                if (!st.Active.Contains(m.Id)) st.Active.Add(m.Id);
                m.IsActive = true;
                m.MarkApplied();
            }
            st.Save();
            Logger.Ok($"{m.Title}: done" + (m.NeedsRestart && !m.OneShot ? " (restart required to take full effect)" : "."));
        }
        catch (Exception ex)
        {
            Logger.Error($"{m.Title}: {ex.Message}");
            if (!wasActive)
            {
                try { await Task.Run(() => RegistryTools.Restore(m.Id, AppState.Current)); } catch { }
            }
        }
        finally
        {
            m.IsBusy = false;
            Changed?.Invoke();
        }
    }

    public static async Task RevertAsync(TweakModule m)
    {
        if (m.IsBusy) return;
        m.IsBusy = true;
        try
        {
            Logger.Info($"Reverting: {m.Title}...");
            var st = AppState.Current;
            await Task.Run(async () =>
            {
                RegistryTools.Restore(m.Id, st);
                if (m.RevertAction != null) await m.RevertAction(st);
            });
            st.Active.Remove(m.Id);
            m.IsActive = false;
            m.ClearApplied();
            st.Save();
            Logger.Ok($"{m.Title}: reverted to previous settings.");
        }
        catch (Exception ex) { Logger.Error($"{m.Title} revert failed: {ex.Message}"); }
        finally
        {
            m.IsBusy = false;
            Changed?.Invoke();
        }
    }

    public static async Task RevertAllAsync()
    {
        var active = Catalog.All.Where(m => m.IsActive).ToList();
        if (active.Count == 0) { Logger.Info("Restore defaults: nothing to restore."); return; }
        Logger.Info($"Restore defaults: reverting {active.Count} module(s)...");
        foreach (var m in active) await RevertAsync(m);
        Logger.Ok("Restore defaults finished.");
    }
}

public sealed record Snapshot(double Cpu, double RamPct, double UsedGb, double TotalGb, double? Gpu,
                              double DownMbps, double UpMbps, double LinkMbps, long? PingMs);

public sealed class SystemMonitor
{
    PerformanceCounter? _cpu;
    readonly List<PerformanceCounter> _gpu = new();
    DateTime _gpuRefresh = DateTime.MinValue;
    long _rx, _tx;
    DateTime _netTime = DateTime.MinValue;
    long? _ping;
    bool _pinging;

    public SystemMonitor()
    {
        try { _cpu = new PerformanceCounter("Processor", "% Processor Time", "_Total"); _cpu.NextValue(); }
        catch { _cpu = null; }
    }

    public Snapshot Sample()
    {
        double cpu = 0;
        try { cpu = Math.Clamp(_cpu?.NextValue() ?? 0, 0, 100); } catch { }
        var mem = Sys.Memory();
        var (down, up, link) = Net();
        return new Snapshot(cpu, mem.UsedPct, mem.UsedGb, mem.TotalGb, Gpu(), down, up, link, _ping);
    }

    double? Gpu()
    {
        if (DateTime.UtcNow - _gpuRefresh > TimeSpan.FromSeconds(15))
        {
            _gpuRefresh = DateTime.UtcNow;
            foreach (var c in _gpu) c.Dispose();
            _gpu.Clear();
            try
            {
                var cat = new PerformanceCounterCategory("GPU Engine");
                foreach (var inst in cat.GetInstanceNames())
                {
                    if (!inst.Contains("engtype_3D")) continue;
                    var c = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true);
                    try { c.NextValue(); _gpu.Add(c); } catch { c.Dispose(); }
                }
            }
            catch { }
        }
        if (_gpu.Count == 0) return null;
        double sum = 0;
        foreach (var c in _gpu) { try { sum += c.NextValue(); } catch { } }
        return Math.Clamp(sum, 0, 100);
    }

    (double Down, double Up, double Link) Net()
    {
        long rx = 0, tx = 0;
        double link = 0;
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                try
                {
                    var s = n.GetIPv4Statistics();
                    rx += s.BytesReceived; tx += s.BytesSent;
                    link = Math.Max(link, n.Speed / 1e6);
                }
                catch { }
            }
        }
        catch { }
        var now = DateTime.UtcNow;
        double down = 0, up = 0;
        if (_netTime != DateTime.MinValue && rx >= _rx && tx >= _tx)
        {
            double dt = (now - _netTime).TotalSeconds;
            if (dt > 0.2) { down = (rx - _rx) * 8 / 1e6 / dt; up = (tx - _tx) * 8 / 1e6 / dt; }
        }
        _rx = rx; _tx = tx; _netTime = now;
        return (down, up, link);
    }

    public async Task PingAsync()
    {
        if (_pinging) return;
        _pinging = true;
        try
        {
            using var p = new Ping();
            var r = await p.SendPingAsync("1.1.1.1", 1500);
            _ping = r.Status == IPStatus.Success ? (long?)r.RoundtripTime : null;
        }
        catch { _ping = null; }
        finally { _pinging = false; }
    }
}
