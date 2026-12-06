using System.Windows;
using System.Windows.Controls;

namespace XoneUncrownedKings;

public partial class BoostPage : UserControl
{
    readonly BoostModel _model = new();

    public BoostPage()
    {
        InitializeComponent();
        DataContext = _model;
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) _ = RefreshAsync(); };
    }

    async Task RefreshAsync()
    {
        try
        {
            var counts = await Task.Run(Boost.GetRunningCounts);
            foreach (var a in _model.Apps)
                a.RunningCount = a.Procs.Sum(p => counts.TryGetValue(p, out var c) ? c : 0);

            var items = await Task.Run(StartupManager.Load);
            _model.Startup.Clear();
            foreach (var i in items) _model.Startup.Add(i);
        }
        catch (Exception ex) { Logger.Error("Boost refresh: " + ex.Message); }
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    async void Close_Click(object sender, RoutedEventArgs e)
    {
        var sel = _model.Apps.Where(a => a.IsSelected && a.IsRunning).ToList();
        if (sel.Count == 0) { Logger.Warn("None of the selected apps are running."); return; }
        int n = await Task.Run(() => Boost.Close(sel));
        Logger.Ok($"Closed {n} process(es) from {sel.Count} app(s).");
        await Task.Delay(600);
        await RefreshAsync();
    }
}
