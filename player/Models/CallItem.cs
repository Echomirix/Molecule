using System.Text.Json;
using System.Globalization;

namespace Molecule.Player.Models;

/// <summary>服务器推送/同步的呼叫、通知对象(与服务器 calls 表字段对应)</summary>
public class CallItem
{
    public string Id { get; set; } = "";
    public string Classid { get; set; } = "";
    public string? TeacherId { get; set; }

    /// <summary>call=呼叫学生,notice=发送通知</summary>
    public string Kind { get; set; } = "call";

    public string StudentName { get; set; } = "";

    /// <summary>通知正文(呼叫时为空)</summary>
    public string Content { get; set; } = "";

    public string Reason { get; set; } = "";
    public string Location { get; set; } = "办公室";
    public string TeacherName { get; set; } = "";
    public string Status { get; set; } = "queued"; // pending|queued|playing|played|cancelled|expired
    public int PlaybackRevision { get; set; }
    /// <summary>全部语音播完后幕布继续停留的秒数(0–300)。</summary>
    public int DismissDelaySeconds { get; set; } = 3;
    public string? CreatedAt { get; set; }

    public int DismissDelaySecondsSafe => Math.Clamp(DismissDelaySeconds, 0, 300);

    /// <summary>北京时间自然日结束后，本地禁止再播；旧数据没有有效时间时交由服务端判定。</summary>
    public bool IsExpired(DateTimeOffset utcNow)
    {
        if (Status == "expired") return true;
        // 无时区的旧格式无法可靠判定自然日，保留给服务端的最终校验。
        if (string.IsNullOrWhiteSpace(CreatedAt) ||
            !(CreatedAt.EndsWith('Z') || CreatedAt.EndsWith('z') ||
              (CreatedAt.Length >= 6 &&
               (CreatedAt[^6] == '+' || CreatedAt[^6] == '-') &&
               CreatedAt[^3] == ':'))) return false;
        return DateTimeOffset.TryParse(CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var created) &&
               created.ToOffset(TimeSpan.FromHours(8)).Date < utcNow.ToOffset(TimeSpan.FromHours(8)).Date;
    }

    /// <summary>是否为通知(而非呼叫学生)</summary>
    public bool IsNotice => Kind == "notice";

    /// <summary>播报文本:呼叫"张三同学,请到办公室";通知直接念正文</summary>
    public string SpeechText => IsNotice ? Content : $"{StudentName}同学,请到{Location}";

    /// <summary>
    ///     从服务端 JSON 解析一条呼叫。
    ///     字段名是 snake_case、且部分字段可为 null,手写解析比配置序列化器更可控;
    ///     WebSocket 与轮询两条通道共用这一份实现,避免两边解析规则漂移。
    /// </summary>
    public static CallItem? FromJson(JsonElement el)
    {
        try
        {
            return new CallItem
            {
                Id = el.TryGetProperty("id", out var id) ? id.ToString() : "",
                Classid = el.TryGetProperty("classid", out var cid) ? cid.GetString() ?? "" : "",
                TeacherId = el.TryGetProperty("teacher_id", out var tid) && tid.ValueKind != JsonValueKind.Null
                    ? tid.GetString()
                    : null,
                Kind = el.TryGetProperty("kind", out var k) ? k.GetString() ?? "call" : "call",
                StudentName = el.TryGetProperty("student_name", out var sn) ? sn.GetString() ?? "" : "",
                Content = el.TryGetProperty("content", out var ct) ? ct.GetString() ?? "" : "",
                Reason = el.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "",
                Location = el.TryGetProperty("location", out var loc) ? loc.GetString() ?? "办公室" : "办公室",
                TeacherName = el.TryGetProperty("teacher_name", out var tn) ? tn.GetString() ?? "" : "",
                Status = el.TryGetProperty("status", out var st) ? st.GetString() ?? "queued" : "queued",
                PlaybackRevision = el.TryGetProperty("playback_revision", out var rev) && rev.TryGetInt32(out var revision) ? revision : 0,
                DismissDelaySeconds = el.TryGetProperty("dismiss_delay_sec", out var delay) && delay.TryGetInt32(out var seconds)
                    ? Math.Clamp(seconds, 0, 300)
                    : 3,
                CreatedAt = el.TryGetProperty("created_at", out var ca) ? ca.ToString() : null,
            };
        }
        catch
        {
            return null;
        }
    }
}
