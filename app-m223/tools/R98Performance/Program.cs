using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HuayuanPreview;
using HuayuanPreview.R2;

// No desktop bootstrap, credentials, media services or network. Test the actual list controller.
sealed class Probe : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static int exit = 1;
    [STAThread]
    public static int Main(string[] args)
    {
        Clock.Restart();
        AppBuilder.Configure<Probe>().UsePlatformDetect().SetupWithoutStarting();
        using var quit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (args.Contains("--playback")) PlaybackChecks.Run(args.Contains("--verify"));
                else await Run(args.Contains("--verify"), args.Contains("--idle"));
                exit = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { quit.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(quit.Token);
        return exit;
    }

    static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    static T Stub<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static ListBox Page(TrackRow[] rows) => new()
    {
        ItemsSource = rows, AutoScrollToSelectedItem = false,
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
        ItemTemplate = new FuncDataTemplate<TrackRow>((row, _) => new TextBlock { Text = row?.Name, Height = 36 })
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference Retire(WorkspaceState owner, CorePresentation player)
    {
        var list = Page([]);
        InteractionController.Attach(list, owner, player, false);
        return new WeakReference(list);
    }

    static long Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        return GC.GetTotalMemory(true);
    }

    static async Task Run(bool verify, bool idle)
    {
        var owner = Stub<WorkspaceState>();
        var player = Stub<CorePresentation>();
        var rows = Enumerable.Range(1, 10000).Select(i => new TrackRow(
            new CoreTrack(i, "synthetic-" + i, "Song " + i, "Artist", "Album", 120, null), owner)).ToArray();
        var list = Page(rows);
        var other = Page(rows[..200]);
        var controller = InteractionController.Attach(list, owner, player, false);
        Require(InteractionController.For(list) == controller, "lookup");
        var window = new Window { ShowInTaskbar = false, ShowActivated = false, Width = 950, Height = 650,
            Position = new PixelPoint(-12000, -12000), Content = list, Title = "R98 offline list probe" };
        window.Show();
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Background);
            double ready = Clock.Elapsed.TotalMilliseconds;
            var realized = list.GetVisualDescendants().OfType<ListBoxItem>().Count();
            Require(realized is > 0 and < 100, "virtualization " + realized);
            list.SelectedIndex = 1;
            list.SelectedIndex = 2;
            var before = Collect();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (int i = 3; i < 103; i++) list.SelectedIndex = i;
            var selection = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Require(controller.SelectedCount == 1 && rows[102].IsSelected && rows.Count(r => r.IsSelected) == 1, "single selection");
            list.SelectedItems!.Add(rows[5]);
            Require(controller.Selected().SequenceEqual([rows[5], rows[102]]) && controller.SelectedCount == 2, "selection order");
            list.SelectedItems.Clear();
            Require(controller.SelectedCount == 0 && rows.All(r => !r.IsSelected), "clear selection");
            list.SelectAll();
            Require(controller.SelectedCount == rows.Length && controller.AllSelected && rows.All(r => r.IsSelected), "select all");
            list.SelectedItems.Remove(rows[501]);
            Require(controller.SelectedCount == rows.Length - 1 && !controller.AllSelected && !rows[501].IsSelected, "remove one");
            list.SelectedItems.Clear();
            Require(controller.SelectedCount == 0 && rows.All(r => !r.IsSelected), "clear all");
            list.SelectedIndex = 13;
            var scroll = new List<double>();
            var navigation = new List<double>();
            for (int i = 0; i < 32; i++)
            {
                var index = (i * 977) % rows.Length;
                start = Stopwatch.GetTimestamp();
                list.ScrollIntoView(index);
                window.UpdateLayout();
                scroll.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                Require(list.ContainerFromIndex(index) != null, "scroll " + i);
                if (i % 4 == 3)
                {
                    start = Stopwatch.GetTimestamp();
                    window.Content = other;
                    window.UpdateLayout();
                    window.Content = list;
                    window.UpdateLayout();
                    navigation.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            }
            Require(list.SelectedItem == rows[13] && rows[13].IsSelected, "selection after page switch");
            Require(InteractionController.Attach(list, owner, player, false) == controller, "idempotent attach");
            var retired = Enumerable.Range(0, 64).Select(_ => Retire(owner, player)).ToArray();
            await Task.Delay(150);
            var after = Collect();
            var survivors = retired.Count(r => r.IsAlive);
            using var process = Process.GetCurrentProcess();
            var cpu = process.TotalProcessorTime;
            await Task.Delay(500);
            process.Refresh();
            var idleCpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            static double P95(List<double> times) => times.Order().ElementAt((int)Math.Ceiling(times.Count * .95) - 1);
            Console.WriteLine(JsonSerializer.Serialize(new { ready, realized, selection, bytes, scrollP95 = P95(scroll),
                switchP95 = P95(navigation), before, after, survivors, idleCpuMs,
                process.WorkingSet64, process.PeakWorkingSet64, ThreadPool.PendingWorkItemCount }));
            if (idle)
            {
                await Task.Delay(3000);
                process.Refresh();
                var idleStart = process.TotalProcessorTime;
                var heap = GC.GetTotalMemory(false);
                long maxPending = 0;
                for (int tick = 0; tick < 20; tick++)
                {
                    await Task.Delay(100);
                    maxPending = Math.Max(maxPending, ThreadPool.PendingWorkItemCount);
                }
                process.Refresh();
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    settledCpuMs = (process.TotalProcessorTime - idleStart).TotalMilliseconds,
                    managedDeltaBytes = GC.GetTotalMemory(false) - heap,
                    maxPending
                }));
            }
            if (verify)
            {
                Require(survivors == 0, "retired lists still retained");
                Require(bytes < 5 * 1024 * 1024, "selection allocation regression");
                var duplicates = new[]
                {
                    new TrackRow(rows[0].Track, owner, memberId: 1, listId: 7),
                    new TrackRow(rows[0].Track, owner, memberId: 2, listId: 7)
                };
                list.ItemsSource = duplicates;
                list.SelectedIndex = 1;
                Require(duplicates[1].IsSelected && !duplicates[0].IsSelected && controller.SelectedCount == 1, "duplicate songs");
                list.SelectedItems.Clear();
                Require(!duplicates[1].IsSelected, "duplicate clear");
            }
        }
        finally { window.Close(); }
    }
}
