using Molecule.Player.Services;

internal static class VolumeBoostChecks
{
    internal static void Run()
    {
        RestoresEndpointAndOnlyOwnSessions();
        CapturesNewSessionWithoutReplacingBaseline();
        RestoresOtherValuesAfterOneRestoreFails();
        Console.WriteLine("PlaybackVolumeBoost regression checks passed");
    }

    private static void RestoresEndpointAndOnlyOwnSessions()
    {
        var device = new FakeDevice { Volume = 0.23f, Mute = true };
        var own = device.Add("own", 42, 0.38f, true);
        var other = device.Add("other", 77, 0.64f, true);
        using (var boost = PlaybackVolumeBoost.CreateForTesting(device, 42))
        {
            Check(device.Volume == 1f && !device.Mute, "endpoint boosted and unmuted");
            Check(own.Volume == 1f && !own.Mute, "own session boosted and unmuted");
            Check(other.Volume == 0.64f && other.Mute, "other process untouched");
        }
        Check(device.Volume == 0.23f && device.Mute, "endpoint volume and mute restored");
        Check(own.Volume == 0.38f && own.Mute, "own session volume and mute restored");
        Check(other.Volume == 0.64f && other.Mute, "other process remains untouched");
    }

    private static void CapturesNewSessionWithoutReplacingBaseline()
    {
        var device = new FakeDevice { Volume = 0.5f };
        var first = device.Add("first", 42, 0.3f, false);
        using (var boost = PlaybackVolumeBoost.CreateForTesting(device, 42))
        {
            boost.BoostCurrentSessions();
            var second = device.Add("second", 42, 0.2f, true);
            boost.BoostCurrentSessions();
            Check(first.Volume == 1f && second.Volume == 1f && !second.Mute, "new session boosted");
        }
        Check(first.Volume == 0.3f, "repeat refresh does not replace original baseline");
        Check(device.Find("second").Volume == 0.2f && device.Find("second").Mute,
            "new session restored to its own baseline");
    }

    private static void RestoresOtherValuesAfterOneRestoreFails()
    {
        var device = new FakeDevice { Volume = 0.4f, Mute = true };
        var broken = device.Add("broken", 42, 0.2f, true);
        var healthy = device.Add("healthy", 42, 0.7f, true);
        using (var boost = PlaybackVolumeBoost.CreateForTesting(device, 42))
        {
            broken.FailNextVolumeWrite = true;
        }
        Check(healthy.Volume == 0.7f && healthy.Mute, "another session restored after failure");
        Check(broken.Mute, "mute restored even when volume restoration fails");
        Check(device.Volume == 0.4f && device.Mute, "endpoint restored after session failure");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class FakeDevice : IVolumeDevice
    {
        private readonly List<FakeSession> _sessions = [];
        public float Volume { get; set; }
        public bool Mute { get; set; }
        public FakeSession Add(string id, int processId, float volume, bool mute)
        {
            var session = new FakeSession(id, processId, volume, mute);
            _sessions.Add(session);
            return session;
        }
        public FakeSession Find(string id) => _sessions.Single(session => session.Id == id);
        public IEnumerable<IVolumeSession> GetSessions() => _sessions.Select(session => new FakeSessionHandle(session)).ToArray();
        public void Dispose() { }
    }

    private sealed class FakeSession(string id, int processId, float volume, bool mute)
    {
        public string Id { get; } = id;
        public int ProcessId { get; } = processId;
        public float Volume { get; set; } = volume;
        public bool Mute { get; set; } = mute;
        public bool FailNextVolumeWrite { get; set; }
    }

    private sealed class FakeSessionHandle(FakeSession session) : IVolumeSession
    {
        public string Id => session.Id;
        public int ProcessId => session.ProcessId;
        public float Volume
        {
            get => session.Volume;
            set
            {
                if (session.FailNextVolumeWrite)
                {
                    session.FailNextVolumeWrite = false;
                    throw new IOException("session disconnected");
                }
                session.Volume = value;
            }
        }
        public bool Mute { get => session.Mute; set => session.Mute = value; }
        public void Dispose() { }
    }
}

// 测试项目不加载 Windows CoreAudio。生产适配器仅由实际播放器编译。
namespace Molecule.Player.Services
{
    internal sealed class NAudioVolumeDevice : IVolumeDevice
    {
        public float Volume { get; set; }
        public bool Mute { get; set; }
        public IEnumerable<IVolumeSession> GetSessions() => [];
        public void Dispose() { }
    }
}
