using System.Globalization;
using System.Media;
using System.Net.WebSockets;
using System.Security;
using System.Speech.Synthesis;
using System.Text;

namespace SClient.Services;

/// <summary>
///     语音合成(降级链):edge-tts 在线合成 → Windows SAPI → 提示音(方案 §8.3)
///     返回合成的 wav 文件路径;全部失败返回 null(仅画面 + 提示音)。
/// </summary>
public class TtsService
{
    // edge-tts 固定 Token(公开的客户端 token)
    private const string EdgeToken = "6A5AA1D4EAFF4E9FB37E23D68491D6F4";
    private const string EdgeEndpoint = "wss://speech.platform.bing.com/consumer/speech/synthesize/readaloud/edge/v1";

    private static string CacheDir
    {
        get
        {
            var dir = Path.Combine(Path.GetTempPath(), "ClassCallDisplay");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>合成语音,返回 wav 路径;失败返回 null</summary>
    public async Task<string?> SynthesizeAsync(string text)
    {
        // 1. edge-tts
        try
        {
            var path = await EdgeTtsAsync(text);
            if (path != null) return path;
        }
        catch
        {
            /* 降级 */
        }

        // 2. Windows SAPI
        try
        {
            var path = SapiTts(text);
            if (path != null) return path;
        }
        catch
        {
            /* 降级 */
        }

        // 3. 提示音(仅播放系统提示音,无语音文件)
        try
        {
            SystemSounds.Exclamation.Play();
        }
        catch
        {
        }

        return null;
    }

    private static async Task<string?> EdgeTtsAsync(string text)
    {
        var cacheKey = $"edge_{StableHash(text)}.mp3";
        var cachePath = Path.Combine(CacheDir, cacheKey);
        if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0) return cachePath;

        using var ws = new ClientWebSocket();
        var uri =
            $"{EdgeEndpoint}?TrustedClientToken={EdgeToken}&Sec-MS-GEC={Guid.NewGuid()}&Sec-MS-GEC-Version=1-130.0.2849.68&ConnectionId={Guid.NewGuid()}";
        ws.Options.SetRequestHeader("Origin", "chrome-extension://jdiccldimpdaibmpdkjnbmckianbfold");
        ws.Options.SetRequestHeader("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0 Safari/537.36 Edg/120.0");

        await ws.ConnectAsync(new Uri(uri), CancellationToken.None);

        // 发送 SSML 配置消息
        var ssmlHeader = BuildSsmlHeader(text);
        await SendAsync(ws, ssmlHeader);

        // 接收音频流
        var buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();
        var isAudio = false;
        while (true)
        {
            var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
            if (result.MessageType == WebSocketMessageType.Close) break;
            // 音频数据以 "Path:audio\r\n" 头开始
            if (!isAudio)
            {
                var headStr = Encoding.ASCII.GetString(buffer, 0, result.Count);
                var idx = headStr.IndexOf("Path:audio", StringComparison.Ordinal);
                if (idx >= 0)
                {
                    var dataStart = headStr.IndexOf("\r\n\r\n", idx, StringComparison.Ordinal);
                    if (dataStart >= 0)
                    {
                        var audioStart = dataStart + 4;
                        if (audioStart < result.Count)
                        {
                            ms.Write(buffer, audioStart, result.Count - audioStart);
                            isAudio = true;
                        }
                    }
                }
            }
            else
            {
                ms.Write(buffer, 0, result.Count);
            }
        }

        if (ms.Length == 0) return null;
        await File.WriteAllBytesAsync(cachePath, ms.ToArray());
        return cachePath;
    }

    private static string BuildSsmlHeader(string text)
    {
        var escaped = SecurityElement.Escape(text);
        var requestId = Guid.NewGuid().ToString().Replace("-", "");
        return
            $"X-Timestamp:{DateTimeOffset.UtcNow:ddd MMM dd yyyy HH:mm:ss} GMT+0000 (Coordinated Universal Time)\r\n" +
            "Content-Type:application/json; charset=utf-8\r\n" +
            "Path:ssml\r\n" +
            $"X-RequestId:{requestId}\r\n" +
            "X-ConnectionId:" + Guid.NewGuid().ToString().Replace("-", "") + "\r\n\r\n" +
            "{\"context\":{\"synthesis\":{\"audio\":{\"metadataoptions\":{\"sentenceBoundaryEnabled\":\"false\",\"wordBoundaryEnabled\":\"false\"},\"outputFormat\":\"audio-24khz-48kbitrate-mono-mp3\"}}},\"voice\":{\"name\":\"zh-CN-XiaoxiaoNeural\",\"lang\":\"zh-CN\"},\"ssml\":\"" +
            $"<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='zh-CN'><voice name='zh-CN-XiaoxiaoNeural'>{escaped}</voice></speak>" +
            "\"}";
    }

    private static string? SapiTts(string text)
    {
        var cacheKey = $"sapi_{StableHash(text)}.wav";
        var cachePath = Path.Combine(CacheDir, cacheKey);
        if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0) return cachePath;

        using var synth = new SpeechSynthesizer();
        // 尝试选择中文语音
        try
        {
            synth.SelectVoiceByHints(VoiceGender.Female, VoiceAge.Adult, 0, new CultureInfo("zh-CN"));
        }
        catch
        {
            /* 无中文语音则用默认 */
        }

        synth.SetOutputToWaveFile(cachePath);
        synth.Speak(text);
        synth.SetOutputToNull();
        return cachePath;
    }

    private static int StableHash(string s)
    {
        unchecked
        {
            var hash = 17;
            foreach (var c in s) hash = hash * 31 + c;
            return hash;
        }
    }

    private static async Task SendAsync(ClientWebSocket ws, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
    }
}