using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;

namespace AvaloniaBench;

/// <summary>
/// MODE=async: what AsyncCommonBinding costs and what it buys, against CommonBinding, on 300 views with one TextBlock.Text each.
/// For every case: the time to start the views and the time per push, both as wall time (until every TextBlock shows the value)
/// and as UI-thread time (the setters and the dispatcher's work; waiting for the thread pool is not counted), and the bytes
/// allocated per push. Then the order check: a slow value set before a fast one must not be what the TextBlock shows at the end.
/// </summary>
public static class AsyncCosts
{
    private const int Views = 300;
    private const int Rounds = 100;
    private const int Repeats = 7;

    private sealed record Case(string Name, Func<Control> Make, string Notify, int WorkUs);

    public static int Run()
    {
        var slow = int.TryParse(Environment.GetEnvironmentVariable("WORK_US"), out var w) ? w : 200;
        var cases = new[]
        {
            new Case("CommonBinding, plain property", () => new AbSyncOne(), "A", 0),
            new Case("AsyncCommonBinding, plain property", () => new AbAsyncOne(), "A", 0),
            new Case("AsyncCommonBinding, Task.FromResult", () => new AbAsyncTaskDone(), "Done", 0),
            new Case("AsyncCommonBinding, Task.Run, no work", () => new AbAsyncTaskRun(), "Run", 0),
            new Case($"CommonBinding, getter {slow} µs", () => new AbSyncSlow(), "Slow", slow),
            new Case($"AsyncCommonBinding, getter {slow} µs", () => new AbAsyncSlow(), "Slow", slow),
            new Case($"AsyncCommonBinding, Task.Run {slow} µs", () => new AbAsyncTaskRun(), "Run", slow),
        };

        Console.WriteLine($"{Views} views, {Rounds} rounds of a push to every view, median of {Repeats} runs, {Environment.ProcessorCount} cores");
        Console.WriteLine($"{"case",-42} {"start wall",11} {"start UI",9} {"push wall",10} {"push UI",9} {"bytes/push",11}");
        foreach (var c in cases)
        {
            Measure(c);   // warm-up: JIT, the binding's caches
            var runs = Enumerable.Range(0, Repeats).Select(_ => Measure(c)).ToArray();
            double Median(Func<(double, double, double, double, double), double> f) => runs.Select(f).OrderBy(x => x).ElementAt(Repeats / 2);
            var r = (StartWall: Median(x => x.Item1), StartUi: Median(x => x.Item2), PushWall: Median(x => x.Item3), PushUi: Median(x => x.Item4), Bytes: Median(x => x.Item5));
            Console.WriteLine($"{c.Name,-42} {r.StartWall,8:N2} ms {r.StartUi,6:N2} ms {r.PushWall,7:N2} µs {r.PushUi,6:N2} µs {r.Bytes,11:N0}");
        }

        return OrderCheck();
    }

    private static (double StartWall, double StartUi, double PushWall, double PushUi, double Bytes) Measure(Case c)
    {
        TaskVm.WorkMicroseconds = c.WorkUs;
        var panel = new StackPanel();
        var window = new Window { Content = panel };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var vms = Enumerable.Range(0, Views).Select(i => new TaskVm { Notify = c.Notify, A = "s" + i }).ToArray();
        var texts = new TextBlock[Views];

        long ui = 0;
        var wall = Stopwatch.StartNew();
        var t = Stopwatch.GetTimestamp();
        for (var i = 0; i < Views; i++)
        {
            var control = c.Make();
            panel.Children.Add(control);
            control.DataContext = vms[i];
            texts[i] = (TextBlock)((UserControl)control).Content!;
        }
        ui += Stopwatch.GetTimestamp() - t;
        ui += Drain(texts, i => "s" + i);
        var startWall = wall.Elapsed.TotalMilliseconds;
        var startUi = ui * 1000.0 / Stopwatch.Frequency;

        ui = 0;
        var bytes = GC.GetTotalAllocatedBytes(true);
        wall.Restart();
        for (var k = 0; k < Rounds; k++)
        {
            var value = "p" + k;
            t = Stopwatch.GetTimestamp();
            foreach (var vm in vms) vm.A = value;
            ui += Stopwatch.GetTimestamp() - t;
            ui += Drain(texts, _ => value);
        }
        var pushes = (double)Rounds * Views;
        var pushWall = wall.Elapsed.TotalMilliseconds * 1000 / pushes;
        var pushUi = ui * 1_000_000.0 / Stopwatch.Frequency / pushes;
        var perPush = (GC.GetTotalAllocatedBytes(true) - bytes) / pushes;
        window.Close();
        Dispatcher.UIThread.RunJobs();
        return (startWall, startUi, pushWall, pushUi, perPush);
    }

    /// <summary>Runs the dispatcher until every TextBlock shows what it should; returns the ticks the UI thread spent working.</summary>
    private static long Drain(TextBlock[] texts, Func<int, string> expected)
    {
        long busy = 0;
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            var t = Stopwatch.GetTimestamp();
            Dispatcher.UIThread.RunJobs();
            busy += Stopwatch.GetTimestamp() - t;
            var done = true;
            for (var i = 0; i < texts.Length && done; i++) done = texts[i].Text == expected(i);
            if (done) return busy;
            if (deadline.Elapsed.TotalSeconds > 20) throw new TimeoutException("the views never showed the value");
            Thread.Yield();
        }
    }

    /// <summary>A value whose task takes 50 ms, then one whose task takes none: the TextBlock must end on the second.</summary>
    private static int OrderCheck()
    {
        var vm = new TaskVm { Notify = "Run", A = "first" };
        var control = new AbAsyncTaskRun();
        var window = new Window { Content = control };
        window.Show();
        control.DataContext = vm;
        var text = (TextBlock)control.Content!;
        for (var i = 0; i < 50 && text.Text != "first"; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }

        TaskVm.WorkMicroseconds = 50_000;
        vm.A = "slow";
        TaskVm.WorkMicroseconds = 0;
        vm.A = "fast";
        var seen = new List<string?>();
        for (var i = 0; i < 40; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (seen.Count == 0 || seen[^1] != text.Text) seen.Add(text.Text);
            Thread.Sleep(5);
        }

        window.Close();
        var ok = text.Text == "fast";
        Console.WriteLine($"order check: set 'slow' (50 ms task) then 'fast' (0 ms task); the TextBlock showed {string.Join(" -> ", seen)}: {(ok ? "ok" : "STALE VALUE")}");
        return ok ? 0 : 1;
    }
}
