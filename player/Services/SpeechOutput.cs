using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Molecule.Player.Models;

namespace Molecule.Player.Services;

internal static class SpeechOutput
{
    public static WaveStream OpenFile(string path)
        => path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
            ? new MediaFoundationReader(path)
            : new WaveFileReader(path);

    public static IWaveProvider WithVolume(WaveStream reader, int volumePercent)
    {
        var gain = Math.Clamp(volumePercent, 0, AppSettings.MaxSpeechVolume) / 100f;
        var samples = new VolumeSampleProvider(reader.ToSampleProvider()) { Volume = gain };
        // 输出到设备前限制 PCM 的峰值，防止高增益使采样值溢出。
        return new SampleToWaveProvider16(samples);
    }
}
