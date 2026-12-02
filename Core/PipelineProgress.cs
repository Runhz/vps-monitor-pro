using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace VpsMonitorPro.Core;

public enum PipelineStatus
{
    Idle,
    Connecting,
    Executing,
    Verifying,
    Completed,
    Failed
}

public sealed class PipelineStepItem : INotifyPropertyChanged
{
    private string name = "";
    private string status = "等待中";
    private bool isCurrent;
    private bool isDone;
    private bool isFailed;

    public int StepIndex { get; set; }

    public string Name
    {
        get => name;
        set => SetField(ref name, value);
    }

    public string Status
    {
        get => status;
        set => SetField(ref status, value);
    }

    public bool IsCurrent
    {
        get => isCurrent;
        set => SetField(ref isCurrent, value);
    }

    public bool IsDone
    {
        get => isDone;
        set => SetField(ref isDone, value);
    }

    public bool IsFailed
    {
        get => isFailed;
        set => SetField(ref isFailed, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void SetField<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}

public sealed class PipelineProgress : INotifyPropertyChanged
{
    private PipelineStatus status = PipelineStatus.Idle;
    private string actionTitle = "";
    private string currentMessage = "";
    private string liveActivityText = "";
    private double elapsedSeconds;
    private bool isBusy;
    private readonly Stopwatch stopwatch = new();

    public ObservableCollection<PipelineStepItem> Steps { get; } = [];
    public ObservableCollection<string> LogEntries { get; } = [];

    public PipelineStatus Status
    {
        get => status;
        set => SetField(ref status, value);
    }

    public string ActionTitle
    {
        get => actionTitle;
        set => SetField(ref actionTitle, value);
    }

    public string CurrentMessage
    {
        get => currentMessage;
        set => SetField(ref currentMessage, value);
    }

    public string LiveActivityText
    {
        get => liveActivityText;
        set => SetField(ref liveActivityText, value);
    }

    public double ElapsedSeconds
    {
        get => elapsedSeconds;
        set
        {
            if (SetField(ref elapsedSeconds, value))
                OnPropertyChanged(nameof(ElapsedDisplay));
        }
    }

    public string ElapsedDisplay => $"{ElapsedSeconds:F1}s";

    public bool IsBusy
    {
        get => isBusy;
        set => SetField(ref isBusy, value);
    }

    public void TickElapsed()
    {
        if (!stopwatch.IsRunning) return;
        ElapsedSeconds = Math.Round(stopwatch.Elapsed.TotalSeconds, 1);
    }

    public void Start(string title, string[] stepNames)
    {
        ActionTitle = title;
        IsBusy = true;
        Status = PipelineStatus.Connecting;
        CurrentMessage = "准备就绪，开始通信...";
        LiveActivityText = string.IsNullOrWhiteSpace(title) ? "正在执行通信任务…" : title;
        ElapsedSeconds = 0;
        OnPropertyChanged(nameof(ElapsedDisplay));
        Steps.Clear();
        LogEntries.Clear();

        for (int i = 0; i < stepNames.Length; i++)
        {
            Steps.Add(new PipelineStepItem
            {
                StepIndex = i + 1,
                Name = stepNames[i],
                Status = i == 0 ? "执行中..." : "等待中",
                IsCurrent = i == 0,
                IsDone = false,
                IsFailed = false
            });
        }

        AddLog($"[{DateTime.Now:HH:mm:ss}] 🚀 启动通信任务: {title}");
        stopwatch.Restart();
    }

    public void AdvanceStep(int stepIndex, string message)
    {
        ElapsedSeconds = Math.Round(stopwatch.Elapsed.TotalSeconds, 1);
        CurrentMessage = message;
        LiveActivityText = string.IsNullOrWhiteSpace(message) ? ActionTitle : message;

        for (int i = 0; i < Steps.Count; i++)
        {
            var step = Steps[i];
            if (i < stepIndex)
            {
                step.IsDone = true;
                step.IsCurrent = false;
                step.Status = "已完成";
            }
            else if (i == stepIndex)
            {
                step.IsCurrent = true;
                step.IsDone = false;
                step.Status = "处理中...";
            }
            else
            {
                step.IsCurrent = false;
                step.IsDone = false;
                step.Status = "等待中";
            }
        }

        AddLog($"[{DateTime.Now:HH:mm:ss}] ⚡ [阶段 {stepIndex + 1}/{Steps.Count}] {message} (+{ElapsedSeconds:F1}s)");
    }

    public void Finish(bool success, string finalMessage)
    {
        stopwatch.Stop();
        ElapsedSeconds = Math.Round(stopwatch.Elapsed.TotalSeconds, 1);
        IsBusy = false;
        CurrentMessage = finalMessage;
        LiveActivityText = string.IsNullOrWhiteSpace(finalMessage)
            ? (success ? "任务已完成" : "任务执行异常")
            : finalMessage;
        Status = success ? PipelineStatus.Completed : PipelineStatus.Failed;

        foreach (var step in Steps)
        {
            if (success)
            {
                step.IsDone = true;
                step.IsCurrent = false;
                step.Status = "完成";
            }
            else if (step.IsCurrent)
            {
                step.IsFailed = true;
                step.Status = "异常";
            }
        }

        AddLog($"[{DateTime.Now:HH:mm:ss}] {(success ? "✅ 通信完成" : "❌ 通信未完成")}: {finalMessage} (总耗时: {ElapsedSeconds:F1}s)");
    }

    public void AddLog(string entry)
    {
        LogEntries.Add(entry);
        while (LogEntries.Count > 100)
            LogEntries.RemoveAt(0);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(prop);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? prop = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}
