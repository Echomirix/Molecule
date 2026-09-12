namespace SClient.Models;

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
    public string Status { get; set; } = "queued"; // pending|queued|playing|played|cancelled
    public string? CreatedAt { get; set; }

    /// <summary>是否为通知(而非呼叫学生)</summary>
    public bool IsNotice => Kind == "notice";

    /// <summary>播报文本:呼叫"张三同学,请到办公室";通知直接念正文</summary>
    public string SpeechText => IsNotice ? Content : $"{StudentName}同学,请到{Location}";
}