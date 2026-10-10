using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DbMaster.App.Services;

public enum BgState { Running, Succeeded, Failed, Cancelled }

/// <summary>A long operation (import, export, backup...) running off the UI thread with progress, log and cancel.</summary>
public sealed partial class BackgroundTask : ObservableObject
{
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    public string Title { get; }
    public string? Detail { get; init; }
    public CancellationTokenSource Cts { get; } = new();
    public ObservableCollection<string> Log { get; } = new();
    public DateTime Started { get; } = DateTime.Now;
    public Func<Task>? OpenResult { get; set; }

    [ObservableProperty] private double _progress = -1;
    [ObservableProperty] private string _status = "Starting…";
    [ObservableProperty] private BgState _state = BgState.Running;
    [ObservableProperty] private string _elapsed = "";

    public bool IsRunning => State == BgState.Running;
    public bool IsIndeterminate => Progress < 0 && IsRunning;
    public double ProgressPercent => Math.Max(0, Progress) * 100;
    public bool HasResult => OpenResult != null && State == BgState.Succeeded;
    public string StateText => State switch { BgState.Running => "Running", BgState.Succeeded => "Done", BgState.Failed => "Failed", _ => "Cancelled" };

    public BackgroundTask(string title) => Title = title;

    partial void OnProgressChanged(double value) { OnPropertyChanged(nameof(IsIndeterminate)); OnPropertyChanged(nameof(ProgressPercent)); }
    partial void OnStateChanged(BgState value)
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsIndeterminate));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(HasResult));
    }

    /// <summary>Thread-safe progress update.</summary>
    public void Report(double progress, string? status = null) => Dispatcher.UIThread.Post(() =>
    {
        Progress = progress;
        if (status != null) Status = status;
        Elapsed = Fmt(_sw.Elapsed);
    });

    public void Write(string line) => Dispatcher.UIThread.Post(() =>
    {
        if (Log.Count > 5000) Log.RemoveAt(0);
        Log.Add(line);
    });

    internal void Finish(BgState state, string status) => Dispatcher.UIThread.Post(() =>
    {
        _sw.Stop();
        State = state;
        Status = status;
        if (state == BgState.Succeeded) Progress = 1;
        Elapsed = Fmt(_sw.Elapsed);
    });

    [RelayCommand] private void Cancel() { Cts.Cancel(); Status = "Cancelling…"; }
    [RelayCommand] private async Task Open() { if (OpenResult != null) await OpenResult(); }

    private static string Fmt(TimeSpan t) => t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds:00}s" : $"{t.TotalSeconds:0.0}s";
}

public static class TaskCenter
{
    public static ObservableCollection<BackgroundTask> Tasks { get; } = new();
    public static event Action? Changed;
    public static int ActiveCount => Tasks.Count(t => t.IsRunning);

    /// <summary>Starts work on the thread pool. The work reports through the task; its return value is the final status text.</summary>
    public static BackgroundTask Run(string title, Func<BackgroundTask, CancellationToken, Task<string>> work, string? detail = null)
    {
        var t = new BackgroundTask(title) { Detail = detail };
        Dispatcher.UIThread.Post(() => { Tasks.Insert(0, t); Changed?.Invoke(); });
        _ = Task.Run(async () =>
        {
            try
            {
                var status = await work(t, t.Cts.Token);
                t.Finish(BgState.Succeeded, status);
                Dialogs.Notify($"{title}: {status}", NotifyLevel.Success);
            }
            catch (OperationCanceledException)
            {
                t.Finish(BgState.Cancelled, "Cancelled");
                Dialogs.Notify($"{title}: cancelled", NotifyLevel.Warning);
            }
            catch (Exception ex)
            {
                t.Write("ERROR: " + ex.Message);
                t.Finish(BgState.Failed, ex.Message);
                Dialogs.Notify($"{title} failed: {ex.Message}", NotifyLevel.Error);
            }
            finally { Dispatcher.UIThread.Post(() => Changed?.Invoke()); }
        });
        return t;
    }

    public static void ClearFinished()
    {
        foreach (var t in Tasks.Where(t => !t.IsRunning).ToList()) Tasks.Remove(t);
        Changed?.Invoke();
    }
}
