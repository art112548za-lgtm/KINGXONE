using System.Collections.Specialized;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace XoneUncrownedKings;

public partial class MainWindow : Window
{
    readonly MainViewModel _vm = new();
    readonly SystemMonitor _monitor = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Dictionary<string, FrameworkElement> _pages;
    readonly List<double> _cpuHist = new();
    readonly List<double> _ramHist = new();
    readonly HashSet<int> _seenGames = new();
    int _tick;
    bool _sampling;
    bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;

        PagePcTweaks.DataContext = new TweakPageModel("PC Tweaks",
            $"Input · CPU · Timer · Power · Devices · GPU · Background  ·  {Catalog.PcTweaks.Count} modules", Catalog.PcTweaks);
        PageNetwork.DataContext = new TweakPageModel("Network",
            $"TCP · Nagle · DNS · QoS · Updates  ·  {Catalog.Network.Count} modules", Catalog.Network);
        PageSystemTools.DataContext = new TweakPageModel("System Tools",
            $"Cleaning · Services · Storage · Repair  ·  {Catalog.SystemTools.Count} modules", Catalog.SystemTools);
        PageFiveM.DataContext = new TweakPageModel("FiveM",
            $"Priority · Fullscreen · Cache  ·  {Catalog.FiveM.Count} modules", Catalog.FiveM);

        _pages = new Dictionary<string, FrameworkElement>
        {
            ["Dashboard"] = PageDashboard,
            ["PcTweaks"] = PagePcTweaks,
            ["Network"] = PageNetwork,
            ["SystemTools"] = PageSystemTools,
            ["FiveM"] = PageFiveM,
            ["Boost"] = PageBoost,
            ["Settings"] = PageSettings,
        };

        LogList.ItemsSource = Logger.Entries;
        ((INotifyCollectionChanged)Logger.Entries).CollectionChanged += (_, _) =>
        {
            if (LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]);
        };

        RestorePointToggle.IsChecked = AppState.Current.RestorePointEnabled;
        GameWatcherToggle.IsChecked = AppState.Current.GameWatcher;
        Engine.Changed += _vm.Refresh;

        Logger.Info($"engine ready · {Catalog.All.Count()} modules loaded");
        if (!Sys.IsAdmin()) Logger.Warn("not running as administrator; most tweaks will fail.");

        Loaded += (_, _) => RootBorder.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(380)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        _timer.Tick += Timer_Tick;
        _timer.Start();
        _ = _monitor.PingAsync();
    }

    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Nav_Click(object sender, RoutedEventArgs e)
    {
        var rb = (RadioButton)sender;
        Navigate(rb.Name.Substring(3), rb.Content?.ToString() ?? "");
    }

    void Navigate(string key, string label)
    {
        foreach (var kv in _pages)
            if (kv.Key != key) kv.Value.Visibility = Visibility.Collapsed;

        var page = _pages[key];
        var slide = new TranslateTransform(0, 14);
        page.RenderTransform = slide;
        page.Opacity = 0;
        page.Visibility = Visibility.Visible;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });

        _vm.Breadcrumb = "SYSTEM CONTROL / " + label.ToUpperInvariant();
    }

    async void Timer_Tick(object? sender, EventArgs e)
    {
        if (_tick % 3 == 2 && AppState.Current.GameWatcher)
            _ = Task.Run(() => GameTools.BoostRunningGames(_seenGames));

        if (_sampling) return;
        _sampling = true;
        try
        {
            _tick++;
            if (_tick % 5 == 0) _ = _monitor.PingAsync();
            var snap = await Task.Run(_monitor.Sample);
            _vm.Apply(snap);
            Push(_cpuHist, snap.Cpu);
            Push(_ramHist, snap.RamPct);
            UpdateChart();
        }
        catch { }
        finally { _sampling = false; }
    }

    static void Push(List<double> list, double v)
    {
        list.Add(v);
        if (list.Count > 90) list.RemoveAt(0);
    }

    void Chart_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateChart();

    void UpdateChart()
    {
        double w = Chart.ActualWidth, h = Chart.ActualHeight;
        if (w < 10 || h < 10) return;
        CpuLine.Points = BuildPoints(_cpuHist, w, h);
        MemLine.Points = BuildPoints(_ramHist, w, h);
    }

    static PointCollection BuildPoints(List<double> data, double w, double h)
    {
        var pc = new PointCollection();
        double step = w / 89.0;
        int offset = 90 - data.Count;
        for (int i = 0; i < data.Count; i++)
            pc.Add(new Point((offset + i) * step, h - 2 - Math.Clamp(data[i], 0, 100) / 100.0 * (h - 4)));
        return pc;
    }

    async void Quick_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) { Logger.Warn("Another operation is still running."); return; }
        _busy = true;
        try
        {
            switch ((string)((FrameworkElement)sender).Tag)
            {
                case "OptimizeAll":
                {
                    Logger.Info("Optimize All: applying recommended modules...");
                    await Engine.ApplyManyAsync(Catalog.All.Where(m => m.InOptimizeAll));
                    Logger.Ok("Optimize All finished.");
                    break;
                }
                case "GameBoost":
                {
                    Logger.Info("Game Boost: starting...");
                    try
                    {
                        using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar", true);
                        k.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord);
                        k.SetValue("AllowAutoGameMode", 1, RegistryValueKind.DWord);
                        Logger.Ok("Windows Game Mode enabled.");
                    }
                    catch (Exception ex) { Logger.Warn("Game Mode: " + ex.Message); }
                    var defaults = Boost.Apps.Where(a => a.DefaultChecked).ToList();
                    int closed = await Task.Run(() => Boost.Close(defaults));
                    Logger.Ok($"Closed {closed} background process(es).");
                    var ram = await Task.Run(Sys.ClearRam);
                    Logger.Ok($"RAM trimmed: {ram.Item1} processes, ~{ram.Item2:0} MB made available.");
                    int boosted = await Task.Run(() => GameTools.BoostRunningGames(null));
                    Logger.Info(boosted > 0 ? $"{boosted} game process(es) set to High priority." : "No running game found (start FiveM/GTA V, then press Game Boost again).");
                    break;
                }
                case "NetBoost":
                {
                    Logger.Info("Net Boost: applying network modules and flushing DNS...");
                    await Engine.ApplyManyAsync(Catalog.Network);
                    await FlushDns();
                    break;
                }
                case "FiveMBoost":
                {
                    Logger.Info("FiveM Boost: applying FiveM priority and fullscreen modules...");
                    await Engine.ApplyManyAsync(Catalog.FiveM.Where(m => m.InOptimizeAll));
                    break;
                }
                case "CleanJunk":
                {
                    await Engine.ApplyAsync(Catalog.SystemTools.First(m => m.Id == "sys.clean"));
                    break;
                }
                case "ClearRam":
                {
                    Logger.Info("Trimming process working sets...");
                    var r = await Task.Run(Sys.ClearRam);
                    Logger.Ok($"Trimmed {r.Item1} processes; ~{r.Item2:0} MB made available.");
                    break;
                }
                case "PingTest":
                {
                    Logger.Info("Ping test: 4 packets each to 1.1.1.1, 8.8.8.8 and google.com...");
                    await Sys.PingTestAsync();
                    break;
                }
                case "FlushDns":
                {
                    await FlushDns();
                    break;
                }
            }
        }
        finally { _busy = false; }
    }

    static async Task FlushDns()
    {
        try
        {
            var r = await Sys.RunAsync("ipconfig.exe", "/flushdns");
            if (r.Code == 0) Logger.Ok("DNS cache flushed.");
            else Logger.Error("Flush DNS failed: " + r.Output.Trim());
        }
        catch (Exception ex) { Logger.Error("Flush DNS: " + ex.Message); }
    }

    void RestorePoint_Click(object sender, RoutedEventArgs e)
    {
        AppState.Current.RestorePointEnabled = RestorePointToggle.IsChecked == true;
        AppState.Current.Save();
        Logger.Info("Restore point before apply: " + (AppState.Current.RestorePointEnabled ? "ON" : "OFF"));
    }

    void GameWatcher_Click(object sender, RoutedEventArgs e)
    {
        AppState.Current.GameWatcher = GameWatcherToggle.IsChecked == true;
        AppState.Current.Save();
        Logger.Info("Game watcher: " + (AppState.Current.GameWatcher ? "ON" : "OFF"));
    }

    async void RestoreDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var res = MessageBox.Show("Revert all active modules to their original settings?", "Restore defaults",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (res != MessageBoxResult.Yes) return;
        _busy = true;
        try { await Engine.RevertAllAsync(); }
        finally { _busy = false; }
    }

    void OpenData_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Logger.DataDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Logger.DataDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Logger.Error(ex.Message); }
    }

    void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(Logger.LogFile))
                Process.Start(new ProcessStartInfo(Logger.LogFile) { UseShellExecute = true });
            else Logger.Info("No log file yet.");
        }
        catch (Exception ex) { Logger.Error(ex.Message); }
    }

    async void RestartExplorer_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await Sys.RunAsync("taskkill.exe", "/f /im explorer.exe");
            Logger.Ok("Explorer restarted (Windows relaunches it automatically).");
        }
        catch (Exception ex) { Logger.Error("Explorer: " + ex.Message); }
    }

    void RestartPc_Click(object sender, RoutedEventArgs e)
    {
        var res = MessageBox.Show("Restart this PC in 10 seconds? Save your work first.", "Restart PC",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (res == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 10") { CreateNoWindow = true, UseShellExecute = false });
    }
}
