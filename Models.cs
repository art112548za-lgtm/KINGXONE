using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace XoneUncrownedKings;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public enum RegKind { DWord, String }

public sealed record RegOp(string Hive, string Path, string Name, object Value, RegKind Kind);

public sealed class RegBackup
{
    public string Hive { get; set; } = "";
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Existed { get; set; }
    public string Kind { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>Persistent state: active modules, registry backups for restore, settings.</summary>
public sealed class AppState
{
    public List<string> Active { get; set; } = new();
    public Dictionary<string, List<RegBackup>> Backups { get; set; } = new();
    public Dictionary<string, string> Data { get; set; } = new();
    public Dictionary<string, long> AppliedAt { get; set; } = new();
    public bool RestorePointEnabled { get; set; } = true;
    public bool GameWatcher { get; set; } = true;

    static string FilePath => System.IO.Path.Combine(Logger.DataDir, "state.json");

    public static AppState Current { get; private set; } = Load();

    static AppState Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppState>(File.ReadAllText(FilePath)) ?? new AppState();
        }
        catch { }
        return new AppState();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Logger.DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Logger.Error("Could not save state: " + ex.Message); }
    }
}

public sealed class TweakModule : ObservableObject
{
    public TweakModule(string id, string title, string description, bool needsRestart, string glyph = "\uE945")
    {
        Id = id; Title = title; Description = description; NeedsRestart = needsRestart; Glyph = glyph;
    }

    public string Id { get; }
    public string Title { get; }
    public string Description { get; }
    public bool NeedsRestart { get; }
    public string Glyph { get; }

    /// <summary>One-time action (cleaning, repair) that cannot be reverted.</summary>
    public bool OneShot { get; init; }
    /// <summary>Included in the dashboard "Optimize All" button and selected by default.</summary>
    public bool InOptimizeAll { get; init; } = true;

    public List<RegOp> RegOps { get; } = new();
    public Func<List<RegOp>>? DynamicRegOps { get; init; }
    public Func<AppState, Task>? ApplyAction { get; init; }
    public Func<AppState, Task>? RevertAction { get; init; }

    public List<RegOp> GetRegOps() => DynamicRegOps != null ? DynamicRegOps() : RegOps;

    bool _selected = true, _active, _busy;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    public bool IsActive
    {
        get => _active;
        set { if (Set(ref _active, value)) { Raise(nameof(StatusText)); RaiseBadge(); } }
    }
    public bool IsBusy
    {
        get => _busy;
        set { if (Set(ref _busy, value)) { Raise(nameof(CanRun)); Raise(nameof(StatusText)); } }
    }
    public bool CanRun => !_busy;
    public string StatusText => _busy ? "WORKING..." : _active ? "ACTIVE" : OneShot ? "ONE-TIME ACTION" : "NOT APPLIED";

    // ---- restart tracking: compares the time of apply with the last boot time ----
    public DateTime? AppliedAtUtc { get; private set; }
    public bool RestartDone => NeedsRestart && IsActive && AppliedAtUtc is DateTime t && Sys.BootTimeUtc() > t;
    public bool RestartPending => NeedsRestart && IsActive && !RestartDone;
    public string BadgeKind => !NeedsRestart ? "instant" : RestartDone ? "done" : "restart";
    public string BadgeText => BadgeKind switch { "instant" => "INSTANT", "done" => "RESTARTED ✓", _ => "NEEDS RESTART" };

    public void MarkApplied()
    {
        AppliedAtUtc = DateTime.UtcNow;
        AppState.Current.AppliedAt[Id] = AppliedAtUtc.Value.Ticks;
        RaiseBadge();
    }

    public void ClearApplied()
    {
        AppliedAtUtc = null;
        AppState.Current.AppliedAt.Remove(Id);
        RaiseBadge();
    }

    public void LoadApplied()
    {
        if (AppState.Current.AppliedAt.TryGetValue(Id, out var t))
            AppliedAtUtc = new DateTime(t, DateTimeKind.Utc);
    }

    void RaiseBadge() { Raise(nameof(BadgeText)); Raise(nameof(BadgeKind)); }
}

public sealed class TweakPageModel
{
    public TweakPageModel(string title, string subtitle, List<TweakModule> modules)
    {
        Title = title; Subtitle = subtitle; Modules = modules;
    }
    public string Title { get; }
    public string Subtitle { get; }
    public List<TweakModule> Modules { get; }

    public void ClearAll() { foreach (var m in Modules) m.IsSelected = false; }

    public async Task ApplySelectedAsync()
    {
        var sel = Modules.Where(m => m.IsSelected).ToList();
        if (sel.Count == 0) { Logger.Warn($"{Title}: nothing selected."); return; }
        Logger.Info($"{Title}: applying {sel.Count} selected module(s)...");
        await Engine.ApplyManyAsync(sel);
    }
}

// ---------------- Boost page models ----------------

public sealed class AppItem : ObservableObject
{
    public AppItem(string name, string description, string[] procs, bool defaultChecked)
    {
        Name = name; Description = description; Procs = procs; DefaultChecked = defaultChecked; _sel = defaultChecked;
    }
    public string Name { get; }
    public string Description { get; }
    public string[] Procs { get; }
    public bool DefaultChecked { get; }

    bool _sel;
    public bool IsSelected { get => _sel; set => Set(ref _sel, value); }

    int _count;
    public int RunningCount
    {
        get => _count;
        set { if (Set(ref _count, value)) { Raise(nameof(IsRunning)); Raise(nameof(StatusText)); } }
    }
    public bool IsRunning => _count > 0;
    public string StatusText => _count > 0 ? $"RUNNING · {_count}" : "NOT RUNNING";
}

public sealed class StartupItem : ObservableObject
{
    bool _enabled;
    public StartupItem(string name, string command, string hive, bool enabled)
    {
        Name = name; Command = command; Hive = hive; _enabled = enabled;
    }
    public string Name { get; }
    public string Command { get; }
    public string Hive { get; }
    public string Source => Hive == "HKLM" ? "ALL USERS" : "CURRENT USER";

    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            try
            {
                StartupManager.Set(this, value);
                _enabled = value;
                Logger.Ok($"Startup: {Name} {(value ? "enabled" : "disabled")}.");
            }
            catch (Exception ex) { Logger.Error($"Startup {Name}: {ex.Message}"); }
            Raise();
        }
    }
}

public sealed class BoostModel
{
    public ObservableCollection<AppItem> Apps { get; } = new(Boost.Apps);
    public ObservableCollection<StartupItem> Startup { get; } = new();
}
