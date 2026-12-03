using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using QRCoder;

namespace Molecule.Player.Views;

/// <summary>
///     「绑定教师」二维码窗口。
///
///     二维码内容就是本教室的 classid —— 教师端扫到后调用 /api/classrooms/bind 登记,
///     因此这里不需要生成任何一次性令牌,也不需要与服务器交互。
/// </summary>
public partial class BindCodeWindow : Window
{
    public BindCodeWindow()
    {
        InitializeComponent();
    }

    public BindCodeWindow(string classid) : this()
    {
        ClassIdText.Text = classid;
        QrImage.Source = RenderQr(classid);
    }

    /// <summary>
    ///     生成二维码位图。
    ///
    ///     用 PngByteQRCode 而不是 QRCode:后者基于 System.Drawing,在 .NET 8 上要额外
    ///     引入兼容包;PngByteQRCode 是纯托管实现,直接产出 PNG 字节,适合自包含发布。
    /// </summary>
    private static Bitmap RenderQr(string text)
    {
        using var generator = new QRCodeGenerator();
        // 纠错级别 M:二维码会被手机隔着一段距离拍,中等纠错足够,
        // 又不会像 H 那样把模块数推高、导致同样尺寸下更难辨认
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        // 每模块 8px。classid 是 36 字符,UUID 的二维码约 33×33 模块 → 264px,
        // 略大于显示尺寸也没关系(Image 用 Uniform 缩放,矢量感不受影响)
        var png = new PngByteQRCode(data).GetGraphic(8);
        using var ms = new MemoryStream(png);
        return new Bitmap(ms);
    }

    private async void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard != null) await clipboard.SetTextAsync(ClassIdText.Text ?? "");
    }
}
