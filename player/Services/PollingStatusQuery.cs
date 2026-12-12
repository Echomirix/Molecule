using System.Text.Json;
using Molecule.Player.Models;

namespace Molecule.Player.Services;

internal static class PollingStatusQuery
{
    internal static string Append(string url, PlayerStatusSnapshot? snapshot, int intervalSeconds)
    {
        var separator = url.Contains('?') ? '&' : '?';
        var query = $"{url}{separator}interval_sec={Math.Max(0, intervalSeconds)}";
        if (snapshot == null) return query;

        var json = JsonSerializer.Serialize(snapshot);
        return $"{query}&snapshot={Uri.EscapeDataString(json)}";
    }
}
