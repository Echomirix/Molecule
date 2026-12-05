namespace Molecule.Player.Services;

/// <summary>一次播报（包括重复播放）期间临时提升输出设备和本进程音频会话音量。</summary>
internal sealed class PlaybackVolumeBoost : IDisposable
{
    private readonly IVolumeDevice _device;
    private readonly int _processId;
    private readonly float _originalVolume;
    private readonly bool _originalMute;
    private readonly Dictionary<string, SessionSnapshot> _sessions = new(StringComparer.Ordinal);
    private bool _disposed;

    private PlaybackVolumeBoost(IVolumeDevice device, int processId)
    {
        _device = device;
        _processId = processId;
        // 必须先取得两个原值，再写入任一个值；否则无法完整恢复。
        _originalVolume = device.Volume;
        _originalMute = device.Mute;
        Try(() => device.Volume = 1f);
        Try(() => device.Mute = false);
        BoostCurrentSessions();
    }

    /// <summary>设备不可用时让播报继续；音量提升只是附加功能。</summary>
    internal static PlaybackVolumeBoost? TryCreate()
    {
        NAudioVolumeDevice? device = null;
        try
        {
            device = new NAudioVolumeDevice();
            return new PlaybackVolumeBoost(device, Environment.ProcessId);
        }
        catch
        {
            device?.Dispose();
            return null;
        }
    }

    // 测试只通过此入口提供假设备，不触碰真实的 Windows 音量。
    internal static PlaybackVolumeBoost CreateForTesting(IVolumeDevice device, int processId) => new(device, processId);

    /// <summary>WaveOut.Init/Play 后再调用，以捕获刚创建的本进程会话。</summary>
    internal void BoostCurrentSessions()
    {
        if (_disposed) return;
        IEnumerable<IVolumeSession> sessions;
        try { sessions = _device.GetSessions(); }
        catch { return; }

        foreach (var session in sessions)
        {
            try
            {
                if (session.ProcessId != _processId || _sessions.ContainsKey(session.Id))
                {
                    session.Dispose();
                    continue;
                }

                var volume = session.Volume;
                var mute = session.Mute;
                // 即使写入一半失败，也要保留快照供 Dispose 尝试恢复。
                _sessions.Add(session.Id, new SessionSnapshot(session, volume, mute));
                Try(() => session.Volume = 1f);
                Try(() => session.Mute = false);
            }
            catch
            {
                // 单个音频会话消失或不支持查询时，不影响其他会话。
                if (!_sessions.Values.Any(snapshot => ReferenceEquals(snapshot.Session, session)))
                    Try(session.Dispose);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var snapshot in _sessions.Values)
        {
            Try(() => snapshot.Session.Volume = snapshot.Volume);
            Try(() => snapshot.Session.Mute = snapshot.Mute);
            Try(snapshot.Session.Dispose);
        }
        _sessions.Clear();
        Try(() => _device.Volume = _originalVolume);
        Try(() => _device.Mute = _originalMute);
        Try(_device.Dispose);
    }

    private static void Try(Action action)
    {
        try { action(); }
        catch { /* 音频设备或会话可能已断开；继续恢复其余状态。 */ }
    }

    private sealed record SessionSnapshot(IVolumeSession Session, float Volume, bool Mute);
}

internal interface IVolumeDevice : IDisposable
{
    float Volume { get; set; }
    bool Mute { get; set; }
    IEnumerable<IVolumeSession> GetSessions();
}

internal interface IVolumeSession : IDisposable
{
    string Id { get; }
    int ProcessId { get; }
    float Volume { get; set; }
    bool Mute { get; set; }
}
