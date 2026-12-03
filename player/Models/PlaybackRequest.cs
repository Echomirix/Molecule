namespace Molecule.Player.Models;

/// <summary>一次播放请求:画面 + 语音(由 UI 执行)</summary>
public class PlaybackRequest
{
    public CallItem Call { get; set; } = new();

    /// <summary>合成好的语音文件路径;null 表示无语音(仅画面+提示音)</summary>
    public string? AudioPath { get; set; }

    /// <summary>画面停留时长(秒)</summary>
    public double DisplaySeconds { get; set; } = 8.0;
}