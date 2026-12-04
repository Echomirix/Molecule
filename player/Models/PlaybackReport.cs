using System.Text.Json.Serialization;

namespace Molecule.Player.Models;

public sealed record PlaybackReport(
    [property: JsonPropertyName("classid")] string Classid,
    [property: JsonPropertyName("call_id")] string CallId,
    [property: JsonPropertyName("event")] string Event,
    [property: JsonPropertyName("playback_id")] string PlaybackId,
    [property: JsonPropertyName("revision")] int Revision);

public sealed record PlaybackReportResult(bool Accepted, string? Status);

public sealed record PlayerStatusSnapshot(
    [property: JsonPropertyName("phase")] string Phase,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("queue_count")] int QueueCount,
    [property: JsonPropertyName("buffer_seconds")] int BufferSeconds,
    [property: JsonPropertyName("classisland_connected")] bool ClassIslandConnected);
