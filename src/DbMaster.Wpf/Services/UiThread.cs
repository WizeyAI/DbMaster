using System.Windows;
using System.Windows.Threading;

namespace DbMaster.Wpf.Services;

/// <summary>The UI thread's dispatcher, callable from any thread.</summary>
public static class UiThread
{
    public static Dispatcher Dispatcher => Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

    public static bool CheckAccess() => Dispatcher.CheckAccess();

    public static void Post(Action action, DispatcherPriority priority = DispatcherPriority.Normal) => Dispatcher.BeginInvoke(action, priority);

    public static Task<T> InvokeAsync<T>(Func<Task<T>> f) => Dispatcher.InvokeAsync(f).Task.Unwrap();

    public static Task InvokeAsync(Action a) => Dispatcher.InvokeAsync(a).Task;

    /// <summary>Runs once after a delay on the UI thread.</summary>
    public static void RunOnce(Action action, TimeSpan delay)
    {
        var t = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = delay };
        t.Tick += (_, _) => { t.Stop(); action(); };
        t.Start();
    }
}
