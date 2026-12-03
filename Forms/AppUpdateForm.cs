using System.Diagnostics;
using TocflQuiz.Services;

namespace TocflQuiz.Forms;

internal sealed class AppUpdateForm : Form
{
    private readonly AppUpdateService.Release release;
    private readonly Label status = new() { AutoSize = false, Height = 38, Dock = DockStyle.Bottom };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Bottom, Height = 8 };
    private readonly Button update = new() { Text = "Cập nhật ngay", AutoSize = true };
    private readonly Button later = new() { Text = "Để sau", AutoSize = true };
    private CancellationTokenSource? download;
    private bool busy;

    internal AppUpdateForm(AppUpdateService.Release release)
    {
        this.release = release;
        Text = "FlashCards · Có bản cập nhật";
        Size = new Size(540, 390);
        MinimumSize = Size;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        BackColor = Color.FromArgb(18, 20, 26);
        ForeColor = Color.WhiteSmoke;
        Font = new Font("Segoe UI", 10);
        Padding = new Padding(18);
        var heading = new Label { Text = $"Đã có FlashCards {release.Version}", Dock = DockStyle.Top, Height = 40, Font = new Font(Font, FontStyle.Bold) };
        var notes = new TextBox { Text = string.IsNullOrWhiteSpace(release.Notes) ? "Có phiên bản mới. Tải Setup để cập nhật ứng dụng." : release.Notes,
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
            BackColor = BackColor, ForeColor = ForeColor, BorderStyle = BorderStyle.None };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(later); buttons.Controls.Add(update);
        Controls.Add(notes); Controls.Add(heading); Controls.Add(status); Controls.Add(progress); Controls.Add(buttons);
        update.BackColor = Color.FromArgb(40, 100, 220); update.ForeColor = Color.White;
        update.FlatStyle = later.FlatStyle = FlatStyle.Flat;
        later.Click += (_, _) => { if (busy) { download?.Cancel(); } else Close(); };
        update.Click += async (_, _) => await UpdateAsync();
        FormClosing += (_, args) => { if (busy) { args.Cancel = true; download?.Cancel(); } };
    }

    private async Task UpdateAsync()
    {
        if (busy) return;
        busy = true; update.Enabled = false; later.Text = "Hủy tải";
        using var cts = new CancellationTokenSource();
        download = cts;
        status.Text = "Đang kết nối GitHub…";
        try
        {
            var reporter = new Progress<(long Received, long Total)>(value =>
            {
                progress.Value = (int)Math.Clamp(value.Received * 100 / value.Total, 0, 100);
                status.Text = $"Đang tải: {value.Received / 1048576d:0.0}/{value.Total / 1048576d:0.0} MB ({progress.Value}%)";
            });
            var installer = await AppUpdateService.DownloadAsync(release, reporter, cts.Token);
            status.Text = "Đã tải đủ. Đang mở trình cài đặt…";
            var start = new ProcessStartInfo(installer) { UseShellExecute = true };
            start.ArgumentList.Add("/SP-");
            start.ArgumentList.Add("/NORESTART");
            start.ArgumentList.Add("/DIR=" + Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar));
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Không mở được trình cài đặt.");
            busy = false;
            DialogResult = DialogResult.OK;
            Close();
            Application.Exit();
        }
        catch (OperationCanceledException) { status.Text = "Đã hủy tải. Bạn có thể thử lại hoặc để sau."; }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223) { status.Text = "Đã hủy mở trình cài đặt."; }
        catch { status.Text = "Chưa cập nhật được. Kiểm tra kết nối và thử lại."; }
        finally { download = null; busy = false; update.Enabled = true; later.Text = "Để sau"; }
    }
}
