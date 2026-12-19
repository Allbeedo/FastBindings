using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AvaloniaBench;

public class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public sealed class Leaf : Observable
{
    private string _a = "a";
    private double _w = 10;
    private bool _v = true;

    public string A { get => _a; set => Set(ref _a, value); }
    public double W { get => _w; set => Set(ref _w, value); }
    public bool V { get => _v; set => Set(ref _v, value); }
}

public sealed class Vm : Observable
{
    private string _a = "a";
    private double _w = 10;
    private bool _v = true;
    private Leaf? _child = new();

    public string A { get => _a; set => Set(ref _a, value); }
    public double W { get => _w; set => Set(ref _w, value); }
    public bool V { get => _v; set => Set(ref _v, value); }
    public Leaf? Child { get => _child; set => Set(ref _child, value); }
}

/// <summary>FastBindings' own fast path: the view-model answers GetProperty/SetProperty by name (IPropertyAccessor), no reflection.</summary>
public sealed class AccVm : Observable, FastBindings.Interfaces.IPropertyAccessor
{
    private string _a = "a";
    private double _w = 10;
    private bool _v = true;

    public string A { get => _a; set => Set(ref _a, value); }
    public double W { get => _w; set => Set(ref _w, value); }
    public bool V { get => _v; set => Set(ref _v, value); }

    public object? GetProperty(string propertyName) => propertyName switch { "A" => _a, "W" => _w, "V" => _v, _ => null };

    public void SetProperty(string propertyName, object? value)
    {
        switch (propertyName)
        {
            case "A": A = (string)value!; break;
            case "W": W = (double)value!; break;
            case "V": V = (bool)value!; break;
        }
    }
}

/// <summary>MODE=async: one string, read as a plain property (A), a finished task (Done), a task on the thread pool (Run) or a slow
/// getter (Slow). Setting A raises only the name in <see cref="Notify"/>, so every case pays for one notification.</summary>
public sealed class TaskVm : INotifyPropertyChanged
{
    public static int WorkMicroseconds;
    public string Notify = "A";
    private string _a = "a";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string A
    {
        get => _a;
        set { if (_a == value) return; _a = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Notify)); }
    }

    public Task<string> Done => Task.FromResult(_a);

    public Task<string> Run
    {
        get { var a = _a; var us = WorkMicroseconds; return Task.Run(() => { Work(us); return a; }); }
    }

    public string Slow { get { Work(WorkMicroseconds); return _a; } }

    public static void Work(int microseconds)
    {
        if (microseconds <= 0) return;
        var end = System.Diagnostics.Stopwatch.GetTimestamp() + microseconds * System.Diagnostics.Stopwatch.Frequency / 1_000_000;
        while (System.Diagnostics.Stopwatch.GetTimestamp() < end) { }
    }
}
