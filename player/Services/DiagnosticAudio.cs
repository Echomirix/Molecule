using Avalonia.Platform;
using NAudio.Wave;

namespace Molecule.Player.Services;

/// <summary>用与正式播报相同的音量增益试听内置样音。</summary>
internal static class DiagnosticAudio
{
    public static async Task PlayPreviewAsync(int volume, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var asset = AssetLoader.Open(new Uri("avares://ClassCallDisplay/Assets/speech-preview.wav"));
        using var reader = new WaveFileReader(asset);
        using var output = new WaveOutEvent();
        var gate = new object();
        var cancelledBeforePlay = false;
        var started = false;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, args) =>
        {
            if (args.Exception is { } error) finished.TrySetException(error);
            else finished.TrySetResult();
        };
        output.Init(SpeechOutput.WithVolume(reader, volume));
        using var registration = cancellationToken.Register(() =>
        {
            lock (gate)
            {
                if (started) output.Stop();
                else cancelledBeforePlay = true;
            }
        });
        lock (gate)
        {
            if (cancelledBeforePlay || cancellationToken.IsCancellationRequested)
                cancellationToken.ThrowIfCancellationRequested();
            started = true;
            output.Play();
        }
        await finished.Task.WaitAsync(cancellationToken);
    }
}
