namespace SClient.Models;

/// <summary>服务器推送/同步的呼叫对象(与服务器 calls 表字段对应)</summary>
public class CallItem
{
    public string Id { get; set; } = "";
    public string Classid { get; set; } = "";
    public string? TeacherId { get; set; }
    public string StudentName { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Location { get; set; } = "办公室";
    public string TeacherName { get; set; } = "";
    public string Status { get; set; } = "queued"; // pending|queued|playing|played|cancelled
    public string? CreatedAt { get; set; }

    /// <summary>播报文本:"张三同学,请到办公室,王老师呼叫"</summary>
    public string SpeechText => $"{StudentName}同学,请到{Location}";
}
