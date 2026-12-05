using Molecule.Player.Services;

internal static class EdgeGecChecks
{
    internal static void Run()
    {
        // 固定时间向量来自 rany2/edge-tts 7.3.1 drm.generate_sec_ms_gec_v2。
        Check(1764878400, "8C18B4FE02D18F45-F5FAA190B9978C79A9011CFB8EB96DBD131B4DDF25B66DD8973BF3A498276BB6");
        Check(1700000000, "2CD23A2CA0B2595A-F3C846C370E05F9CC83ACC5F995C5F5D87A4D0F14CE8936A0F902E64099E38A2");
        var beforeBoundary = EdgeGec.Generate(DateTimeOffset.FromUnixTimeSeconds(1764878399));
        var atBoundary = EdgeGec.Generate(DateTimeOffset.FromUnixTimeSeconds(1764878400));
        if (beforeBoundary == atBoundary)
            throw new Exception("GEC 签名未在五分钟窗口边界更新。");
        Console.WriteLine("Edge GEC 协议向量检查通过");
    }

    private static void Check(long seconds, string expected)
    {
        var actual = EdgeGec.Generate(DateTimeOffset.FromUnixTimeSeconds(seconds));
        if (actual != expected)
            throw new Exception($"Edge GEC 签名不匹配: {seconds}");
    }
}
