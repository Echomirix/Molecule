namespace Molecule.Player.Models;

/// <summary>一次播放请求:画面 + 语音(由 UI 执行)</summary>
public class PlaybackRequest
{
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public CallItem Call { get; set; } = new();

    /// <summary>合成好的语音文件路径;null 表示无语音(仅画面+提示音)</summary>
    public string? AudioPath { get; set; }

    /// <summary>没有可播放语音时的最低阅读时长(秒)；正常语音按实际播放完成信号结束。</summary>
    public double DisplaySeconds { get; set; } = 8.0;

    /// <summary>UI 收起完成后由 UI 完成；被撤销或被新播报替换时取消。</summary>
    public Task Completion => _completion.Task;

    public void Complete() => _completion.TrySetResult();

    public void Cancel() => _completion.TrySetCanceled();

    /// <summary>等待所有语音重复播放结束，再等待无音频兜底阅读时长及教师设置的收起延迟。</summary>
    public async Task WaitUntilCanDismissAsync(
        Task<bool> audioCompletion,
        CancellationToken cancellationToken,
        TimeProvider? timeProvider = null)
    {
        var audioFinished = await audioCompletion.WaitAsync(cancellationToken);
        if (!audioFinished && DisplaySeconds > 0)
            await Task.Delay(TimeSpan.FromSeconds(DisplaySeconds), timeProvider ?? TimeProvider.System, cancellationToken);

        var delay = Call.DismissDelaySecondsSafe;
        if (delay > 0)
            await Task.Delay(TimeSpan.FromSeconds(delay), timeProvider ?? TimeProvider.System, cancellationToken);
    }
}
