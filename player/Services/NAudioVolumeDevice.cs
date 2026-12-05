using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Molecule.Player.Services;

internal sealed class NAudioVolumeDevice : IVolumeDevice
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDevice _device;

    internal NAudioVolumeDevice()
    {
        try { _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); }
        catch
        {
            _enumerator.Dispose();
            throw;
        }
    }

    public float Volume
    {
        get => _device.AudioEndpointVolume.MasterVolumeLevelScalar;
        set => _device.AudioEndpointVolume.MasterVolumeLevelScalar = value;
    }

    public bool Mute
    {
        get => _device.AudioEndpointVolume.Mute;
        set => _device.AudioEndpointVolume.Mute = value;
    }

    public IEnumerable<IVolumeSession> GetSessions()
    {
        var manager = _device.AudioSessionManager;
        manager.RefreshSessions();
        var collection = manager.Sessions;
        var result = new List<IVolumeSession>();
        for (var i = 0; i < collection.Count; i++)
        {
            try { result.Add(new NAudioVolumeSession(collection[i])); }
            catch { /* 枚举时会话可能关闭。 */ }
        }
        return result;
    }

    public void Dispose()
    {
        try { _device.Dispose(); }
        finally { _enumerator.Dispose(); }
    }
}

internal sealed class NAudioVolumeSession(AudioSessionControl session) : IVolumeSession
{
    public string Id => session.GetSessionInstanceIdentifier;
    public int ProcessId => checked((int)session.GetProcessID);
    public float Volume
    {
        get => session.SimpleAudioVolume.Volume;
        set => session.SimpleAudioVolume.Volume = value;
    }
    public bool Mute
    {
        get => session.SimpleAudioVolume.Mute;
        set => session.SimpleAudioVolume.Mute = value;
    }
    public void Dispose() => session.Dispose();
}
