using System.Drawing.Drawing2D;
using System.Text.Json;
using Microsoft.Web.WebView2.WinForms;
using TocflQuiz.Forms;

namespace TocflQuiz.Controls;

internal enum FeaturePreviewLayout { Import, Flashcards, Quiz, Dialogue }

// A native placeholder is visible even before the WebView process exists.
internal sealed class FeatureLoadingPreview : Control
{
    private readonly WebView2 web;
    private readonly FeaturePreviewLayout layout;
    private readonly System.Windows.Forms.Timer animation = new() { Interval = 45 };
    private readonly Button back = new() { Text = "← Trang chủ", AutoSize = true, Left = 24, Top = 16, FlatStyle = FlatStyle.Flat };
    private readonly Button retry = new() { Text = "Thử tải lại", AutoSize = true, Left = 160, Top = 16, Visible = false, FlatStyle = FlatStyle.Flat };
    private float phase;
    private bool failed;
    private bool dark;
    private DateTime started = DateTime.UtcNow;
    private ulong navigationId;

    internal static void Attach(WebView2 web, FeaturePreviewLayout layout)
    {
        if (web.Parent == null) throw new InvalidOperationException("Attach preview after adding the WebView.");
        var preview = new FeatureLoadingPreview(web, layout) { Dock = DockStyle.Fill };
        web.Parent.Controls.Add(preview);
        preview.BringToFront();
    }

    internal static void SetTheme(Control owner, bool dark)
    {
        foreach (var preview in owner.Controls.OfType<FeatureLoadingPreview>())
        {
            preview.web.BackColor = dark ? Color.FromArgb(15, 16, 20) : Color.FromArgb(248, 249, 251);
            preview.Invalidate();
        }
    }

    private FeatureLoadingPreview(WebView2 web, FeaturePreviewLayout layout)
    {
        this.web = web;
        this.layout = layout;
        AccessibleRole = AccessibleRole.Pane;
        AccessibleName = "Đang tải giao diện";
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Controls.Add(back); Controls.Add(retry);
        back.Click += (_, _) => (FindForm() as CardFormWeb)?.BackToWebHome();
        retry.Click += (_, _) => { if (web.CoreWebView2 != null) { BeginLoading(); web.Reload(); } };
        animation.Tick += (_, _) => { phase = (phase + .022f) % 1; Invalidate(); };
        VisibleChanged += (_, _) => { if (Visible) animation.Start(); else animation.Stop(); };
        web.CoreWebView2InitializationCompleted += (_, args) =>
        {
            if (!args.IsSuccess) { ShowFailure(); return; }
            web.CoreWebView2.NavigationStarting += (_, e) => { navigationId = e.NavigationId; BeginLoading(); };
            web.CoreWebView2.WebMessageReceived += (_, e) =>
            {
                if (IsDisposed || !Services.WebViewAssetService.IsLocalContentUri(e.Source)) return;
                try
                {
                    using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("action", out var action) && action.GetString() == "featurePreviewReady" &&
                        doc.RootElement.GetProperty("navigation").GetString() == navigationId.ToString())
                    {
                        Visible = false;
                        web.BringToFront();
                    }
                }
                catch (JsonException) { }
            };
            web.NavigationCompleted += async (_, e) =>
            {
                if (IsDisposed || e.NavigationId != navigationId) return;
                if (!e.IsSuccess) { ShowFailure(); return; }
                try
                {
                    // The browser signals after two painted frames, not an arbitrary delay.
                    await web.CoreWebView2.ExecuteScriptAsync($"requestAnimationFrame(()=>requestAnimationFrame(()=>chrome.webview.postMessage({{action:'featurePreviewReady',navigation:'{e.NavigationId}'}})))");
                }
                catch { if (!IsDisposed) ShowFailure(); }
            };
        };
        web.Disposed += (_, _) => Dispose();
        animation.Start();
    }

    private void BeginLoading()
    {
        if (IsDisposed) return;
        failed = false; started = DateTime.UtcNow;
        retry.Visible = false;
        Visible = true; BringToFront();
    }

    private void ShowFailure()
    {
        if (IsDisposed) return;
        failed = true; Visible = true; retry.Visible = web.CoreWebView2 != null;
        BringToFront(); Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // The parent theme updates WebView.BackColor before content is ready.
        dark = web.BackColor.GetBrightness() < .5f;
        var background = dark ? Color.FromArgb(15, 16, 20) : Color.FromArgb(248, 249, 251);
        g.Clear(background);
        back.ForeColor = retry.ForeColor = dark ? Color.Gainsboro : Color.FromArgb(40, 45, 55);
        back.BackColor = retry.BackColor = background;
        using var label = new SolidBrush(dark ? Color.FromArgb(155, 160, 175) : Color.FromArgb(95, 100, 115));
        var name = layout switch { FeaturePreviewLayout.Import => "Tạo học phần", FeaturePreviewLayout.Flashcards => "Học thẻ", FeaturePreviewLayout.Dialogue => "Hội thoại", _ => "Kiểm tra" };
        g.DrawString(failed ? "Chưa tải được giao diện. Bạn có thể thử lại hoặc về trang chủ." : DateTime.UtcNow - started > TimeSpan.FromSeconds(20)
            ? "Giao diện đang tải lâu hơn bình thường…" : $"Đang tải {name.ToLowerInvariant()}…", Font, label, 28, 66);
        var margin = Math.Max(28, Width / 16);
        var available = Math.Max(200, Width - margin * 2);
        if (layout == FeaturePreviewLayout.Import)
        {
            Block(g, margin, 116, available * .55f, 42);
            Block(g, margin + available * .72f, 116, available * .28f, 42);
            Block(g, margin, 188, available, Math.Max(100, Height * .26f));
            var y = 214 + Math.Max(100, Height * .26f);
            Block(g, margin, y, available * .48f, 118); Block(g, margin + available * .52f, y, available * .48f, 118);
            Block(g, margin, y + 146, available, 48);
        }
        else if (layout == FeaturePreviewLayout.Flashcards)
        {
            Block(g, margin, 116, available * .24f, 22);
            Block(g, margin + available * .18f, 174, available * .64f, Math.Max(130, Height * .39f));
            Block(g, margin + available * .34f, 212 + Math.Max(130, Height * .39f), available * .32f, 42);
        }
        else if (layout == FeaturePreviewLayout.Dialogue)
        {
            Block(g, margin, 116, available * .25f, Math.Max(240, Height * .65f));
            for (var i = 0; i < 4; i++) Block(g, margin + available * (i % 2 == 0 ? .32f : .48f), 116 + i * 112, available * .5f, 80);
        }
        else
        {
            Block(g, margin, 116, available * .45f, 26);
            for (var i = 0; i < 3; i++)
            {
                Block(g, margin, 178 + i * 130, available, 36);
                Block(g, margin, 232 + i * 130, available * .47f, 40);
                Block(g, margin + available * .53f, 232 + i * 130, available * .47f, 40);
            }
        }
    }

    private void Block(Graphics graphics, float x, float y, float width, float height)
    {
        var rect = new RectangleF(x, y, Math.Max(1, width), Math.Max(1, height));
        using var path = new GraphicsPath();
        const float radius = 14;
        path.AddArc(rect.Left, rect.Top, radius, radius, 180, 90);
        path.AddArc(rect.Right - radius, rect.Top, radius, radius, 270, 90);
        path.AddArc(rect.Right - radius, rect.Bottom - radius, radius, radius, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - radius, radius, radius, 90, 90); path.CloseFigure();
        var baseColor = dark ? Color.FromArgb(35, 38, 46) : Color.FromArgb(222, 225, 231);
        var lightColor = dark ? Color.FromArgb(65, 70, 80) : Color.FromArgb(242, 244, 248);
        using var brush = new LinearGradientBrush(rect, baseColor, lightColor, 20f);
        var center = failed || !SystemInformation.UIEffectsEnabled ? .5f : phase;
        brush.InterpolationColors = new ColorBlend { Colors = new[] { baseColor, lightColor, baseColor }, Positions = new[] { 0f, Math.Clamp(center, .01f, .99f), 1f } };
        graphics.FillPath(brush, path);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { animation.Stop(); animation.Dispose(); }
        base.Dispose(disposing);
    }
}
