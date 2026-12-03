using System.Globalization;
using System.Media;
using System.Net.WebSockets;
using System.Security;
using System.Security.Cryptography;
using System.Speech.Synthesis;
using System.Text;

namespace Molecule.Player.Services;

/// <summary>
///     语音合成(降级链):edge-tts 在线合成 → Windows SAPI → 提示音(方案 §8.3)
///     返回合成的音频文件路径;全部失败返回 null(仅画面 + 提示音)。
///
///     edge-tts 走 Edge 浏览器"大声朗读"的公开端点,协议对齐 rany2/edge-tts:
///     - 握手除 TrustedClientToken 外必须带 Sec-MS-GEC(时间戳 + token 的 SHA256 签名);
///       且 Sec-MS-GEC-Version 要与 User-Agent 里的 Edge 主版本一致、版本号足够新,
///       否则服务端一律返回 403(实测 130 被拒、140 起可用)
///     - 先发独立的 speech.config 帧声明输出格式,再发 ssml 帧(不能合并成一条)
///     - 音频在二进制帧内,布局为 [2 字节大端头长][头部][\r\n][MP3 数据]
///     降级原因写入 %TEMP%/ClassCallDisplay/tts.log,便于现场排查(WinExe 无控制台)。
/// </summary>
public class TtsService
{
    // ---- edge-tts 协议常量(对齐 rany2/edge-tts 的 constants.py) ----
    private const string EdgeToken = "6A5AA1D4EAFF4E9FB37E23D68491D6F4";

    private const string EdgeEndpoint =
        "wss://speech.platform.bing.com/consumer/speech/synthesize/readaloud/edge/v1";

    private const string EdgeVoice = "zh-CN-XiaoxiaoNeural";
    private const string EdgeAudioFormat = "audio-24khz-48kbitrate-mono-mp3";
    private const string EdgeOrigin = "chrome-extension://jdiccldimpdaibmpdkjnbmckianbfold";

    // 版本号需要跟随 Edge 更新(见类型注释)。改这里时两个常量要一起改。
    private const string EdgeFullVersion = "143.0.3650.75";
    private const string EdgeMajorVersion = "143";

    private const string EdgeUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) "
        + "Chrome/" + EdgeMajorVersion + ".0.0.0 Safari/537.36 Edg/" + EdgeMajorVersion + ".0.0.0";

    private static string CacheDir
    {
        get
        {
            var dir = Path.Combine(Path.GetTempPath(), "ClassCallDisplay");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>合成语音,返回音频文件路径;失败返回 null</summary>
    public async Task<string?> SynthesizeAsync(string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(text)) return null;

        // 1. edge-tts(微软云端神经语音,音质最好;需要能访问公网)
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var path = await EdgeTtsAsync(text, timeout.Token);
            if (path != null) return path;
            Log("edge-tts 未返回音频,降级到 Windows SAPI");
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log($"edge-tts 失败,降级到 Windows SAPI:{ex.Message}");
        }

        // 2. Windows SAPI(本机合成,音质较机械)
        try
        {
            var path = await Task.Run(() => SapiTts(text), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (path != null) return path;
            Log("SAPI 未生成音频,降级到提示音");
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log($"SAPI 失败,降级到提示音:{ex.Message}");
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

    /// <summary>edge-tts 在线合成,返回 mp3 文件路径</summary>
    private static async Task<string?> EdgeTtsAsync(string text, CancellationToken cancellationToken)
    {
        // 缓存键带上语音与版本:换音色 / 升级版本后自动失效
        var cachePath = Path.Combine(CacheDir,
            $"edge_{StableHash($"{EdgeVoice}|{EdgeMajorVersion}|{text}")}.mp3");
        if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0) return cachePath;

        var url = $"{EdgeEndpoint}?TrustedClientToken={EdgeToken}"
                  + $"&ConnectionId={Guid.NewGuid():N}"
                  + $"&Sec-MS-GEC={GenerateSecMsGec()}"
                  + $"&Sec-MS-GEC-Version=1-{EdgeFullVersion}";

        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Origin", EdgeOrigin);
        ws.Options.SetRequestHeader("User-Agent", EdgeUserAgent);
        ws.Options.SetRequestHeader("Pragma", "no-cache");
        ws.Options.SetRequestHeader("Cache-Control", "no-cache");

        await ws.ConnectAsync(new Uri(url), cancellationToken);

        // 必须是两个独立帧:先配置,后内容
        await SendTextAsync(ws, BuildSpeechConfigMessage(), cancellationToken);
        await SendTextAsync(ws, BuildSsmlMessage(text), cancellationToken);

        var buffer = new byte[64 * 1024];
        using var frame = new MemoryStream();
        using var audio = new MemoryStream();

        while (true)
        {
            // 一个 WebSocket 消息可能被拆成多个片段,先拼完整
            frame.SetLength(0);
            var closed = false;
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    closed = true;
                    break;
                }

                frame.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            if (closed) break;

            var data = frame.GetBuffer();
            var length = (int)frame.Length;

            if (result.MessageType == WebSocketMessageType.Text)
            {
                // Path:turn.end 表示本次合成结束
                if (Encoding.UTF8.GetString(data, 0, length)
                    .Contains("Path:turn.end", StringComparison.Ordinal)) break;
                continue;
            }

            // 二进制音频帧:[2 字节大端头长][头部][\r\n][MP3 数据]
            // 实测:头 2 字节 = 128,头部文本 126 字节,偏移 128 是 0d0a,
            // 偏移 130(= headerLength + 2)才是 MP3 帧头 —— 即 headerLength 已包含它自己那 2 字节。
            if (length < 4) continue;
            var headerLength = (data[0] << 8) | data[1];
            var start = headerLength + 2;
            if (start >= length) continue;   // 头后无数据(服务端正常终止帧)
            audio.Write(data, start, length - start);
        }

        if (audio.Length == 0) return null;

        var temporaryPath = $"{cachePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, audio.ToArray(), cancellationToken);
            File.Move(temporaryPath, cachePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
        return cachePath;
    }

    /// <summary>
    /// 生成 Sec-MS-GEC:把当前时间换算为 Windows FILETIME ticks(100ns)并对齐到 5 分钟窗口,
    /// 与客户端 token 拼接后取 SHA256 的大写十六进制。对齐 rany2/edge-tts 的 drm.py。
    /// </summary>
    private static string GenerateSecMsGec()
    {
        const long winEpochOffsetSeconds = 11_644_473_600L; // 1601-01-01 → 1970-01-01 的秒数
        const long ticksPerSecond = 10_000_000L;
        const long windowTicks = 300L * ticksPerSecond;     // 5 分钟

        var ticks = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + winEpochOffsetSeconds) * ticksPerSecond;
        ticks -= ticks % windowTicks;

        var hash = SHA256.HashData(Encoding.ASCII.GetBytes($"{ticks}{EdgeToken}"));
        return Convert.ToHexString(hash); // 大写,与服务端约定一致
    }

    /// <summary>speech.config:必须先单独发送,声明音频输出格式与元数据开关</summary>
    private static string BuildSpeechConfigMessage()
        => $"X-Timestamp:{EdgeTimestamp()}\r\n"
           + "Content-Type:application/json; charset=utf-8\r\n"
           + "Path:speech.config\r\n\r\n"
           + "{\"context\":{\"synthesis\":{\"audio\":{\"metadataoptions\":{"
           + "\"sentenceBoundaryEnabled\":\"true\",\"wordBoundaryEnabled\":\"false\""
           + "},\"outputFormat\":\"" + EdgeAudioFormat + "\"}}}}\r\n";

    /// <summary>
    /// ssml:待合成文本。X-Timestamp 末尾多出来的 "Z" 是 Edge 自身的行为
    /// (edge-tts 源码注释明确写着这是它的 bug),照抄即可,不要"修正"。
    /// </summary>
    private static string BuildSsmlMessage(string text)
        => $"X-RequestId:{Guid.NewGuid():N}\r\n"
           + "Content-Type:application/ssml+xml\r\n"
           + $"X-Timestamp:{EdgeTimestamp()}Z\r\n"
           + "Path:ssml\r\n\r\n"
           + "<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='zh-CN'>"
           + $"<voice name='{EdgeVoice}'><prosody pitch='+0Hz' rate='+0%' volume='+0%'>"
           + SecurityElement.Escape(SanitizeForSsml(text))
           + "</prosody></voice></speak>";

    private static string EdgeTimestamp()
        => DateTime.UtcNow.ToString("ddd MMM dd yyyy HH:mm:ss 'GMT+0000 (Coordinated Universal Time)'",
            CultureInfo.InvariantCulture);

    /// <summary>剔除会引发服务端报错的控制字符(0-8、11-12、14-31 → 空格,保留 TAB/LF/CR)</summary>
    private static string SanitizeForSsml(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            sb.Append(c < '\u0009' || (c > '\u000A' && c < '\u000D') || (c > '\u000D' && c < '\u0020')
                ? ' '
                : c);
        }

        return sb.ToString();
    }

    /// <summary>Windows SAPI 本机合成,返回 wav 文件路径</summary>
    private static string? SapiTts(string text)
    {
        var cacheKey = $"sapi_{StableHash(text)}.wav";
        var cachePath = Path.Combine(CacheDir, cacheKey);
        if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0) return cachePath;

        using var synth = new SpeechSynthesizer();
        // 尽量挑中文女声;系统没有 SAPI5 中文语音时退回默认语音并记日志
        try
        {
            synth.SelectVoiceByHints(VoiceGender.Female, VoiceAge.Adult, 0, new CultureInfo("zh-CN"));
        }
        catch (Exception ex)
        {
            Log($"未找到中文 SAPI 语音,使用默认语音:{ex.Message}");
        }

        var temporaryPath = $"{cachePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            synth.SetOutputToWaveFile(temporaryPath);
            try
            {
                synth.Speak(text);
            }
            finally
            {
                synth.SetOutputToNull();
            }

            File.Move(temporaryPath, cachePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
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

    private static async Task SendTextAsync(ClientWebSocket ws, string text, CancellationToken cancellationToken)
        => await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)),
            WebSocketMessageType.Text, true, cancellationToken);

    /// <summary>记录降级原因(WinExe 没有控制台,写到临时目录) </summary>
    private static void Log(string message)
    {
        try
        {
            File.AppendAllText(Path.Combine(CacheDir, "tts.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
            /* 日志失败不影响主流程 */
        }
    }
}
