using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using QRCoder;

namespace Nearby;

public partial class MainWindow : Window
{
    private readonly TransferServer server;
    private readonly ObservableCollection<SharedFile> shared = new();
    private readonly DispatcherTimer heartbeat = new() { Interval = TimeSpan.FromSeconds(8) };
    private int receivedCount;
    private PeerHost? peer;
    private DirectGroup? group;
    private Button mode = null!;
    private bool joinStep;
    private bool wifiReady;
    private string invitation = "";
    private readonly CancellationTokenSource closing = new();

    [STAThread]
    public static void Main()
    {
        var network = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
            .Select(n => n.GetIPProperties())
            .OrderByDescending(n => n.GatewayAddresses.Count > 0)
            .SelectMany(n => n.UnicastAddresses)
            .Select(u => u.Address)
            .FirstOrDefault(ip => ip.GetAddressBytes() is [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _]);

        var inbox = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "随手传");
        var window = new MainWindow(new TransferServer(network ?? IPAddress.None, inbox));
        window.Loaded += async (_, _) =>
        {
            try { await window.StartAsync(); }
            catch (Exception e)
            {
                MessageBox.Show("无法启动互传，请检查网络后重新打开。\n" + e.Message, "随手传");
                window.Close();
            }
        };
        new Application().Run(window);
    }

    public MainWindow(TransferServer server)
    {
        this.server = server;
        InitializeComponent();
        FileList.ItemsSource = shared;
        LastFile.Text = "保存到 " + server.Inbox;
        LastFile.ToolTip = server.Inbox;
        heartbeat.Tick += (_, _) =>
        {
            heartbeat.Stop();
            Status.Text = "等待手机扫码";
            Dot.Fill = System.Windows.Media.Brushes.Coral;
        };
        server.Connected += () => Dispatcher.InvokeAsync(() =>
        {
            Status.Text = "手机已连接";
            Dot.Fill = (System.Windows.Media.Brush)Resources["Teal"];
            heartbeat.Stop();
            heartbeat.Start();
        });
        server.Received += name => Dispatcher.InvokeAsync(() =>
        {
            ReceivedTitle.Text = $"本次已接收 {++receivedCount} 个文件";
            LastFile.Text = "最近收到  " + name;
        });
        Closed += (_, _) =>
        {
            closing.Cancel();
            peer?.Dispose();
            group?.Dispose();
            Task.Run(server.StopAsync).GetAwaiter().GetResult();
        };
    }

    public Task StartAsync() => SelectMode(Lan);
    private async void Switch(object sender, RoutedEventArgs e)
    {
        var next = sender == Retry || sender == AutoPair || sender == Restart ? mode : (Button)sender;
        if (next == mode && sender == mode) return;
        await SelectMode(next);
    }

    public async Task SelectMode(Button next)
    {
        Modes.IsEnabled = PeerControls.IsEnabled = false;
        mode = next;
        heartbeat.Stop();
        peer?.Dispose();
        peer = null;
        Engine.Children.Clear();
        group?.Dispose();
        group = null;
        invitation = "";
        Dot.Fill = System.Windows.Media.Brushes.Coral;
        Status.Text = "准备中";
        foreach (Button b in Modes.Children)
        {
            b.Background = b == mode ? (System.Windows.Media.Brush)Resources["Teal"] : System.Windows.Media.Brushes.White;
            b.Foreground = b == mode ? System.Windows.Media.Brushes.White : (System.Windows.Media.Brush)Resources["Teal"];
        }
        Qr.Source = null;
        QrFrame.Visibility = Restart.Visibility = WifiStep.Visibility = NetworkInfo.Visibility = PeerControls.Visibility = Visibility.Collapsed;
        Heading.Text = "正在准备连接";
        Restart.Content = "重试";
        Hint.Text = mode == Wifi ? "正在启动 Wi-Fi Direct，请稍候" : "";
        Note.Text = mode == Cross ? "通过 Cloudflare STUN 探测地址，文件经 WebRTC 加密直传。请勿公开邀请码，网络受限时可能无法直连。"
          : mode == Wifi ? "仅传输文件，不共享互联网。请勿分享密码和二维码，关闭窗口即停止无线直连。"
          : "仅在可信网络使用，传输未加密。请勿分享二维码，关闭窗口即可停止互传。";
        try
        {
            await server.StopAsync();
            if (closing.IsCancellationRequested) return;
            if (mode == Cross)
            {
                var current = peer = new PeerHost(server);
                Engine.Children.Add(current.View);
                PeerControls.Visibility = Visibility.Visible;
                Paste.IsEnabled = Copy.IsEnabled = false;
                current.Invitation += (code,hasPublic) =>
                {
                    if (peer != current) return;
                    invitation = code;
                    Paste.IsEnabled = Copy.IsEnabled = true;
                    Heading.Text = "用安卓端随手传扫码";
                    Hint.Text = hasPublic ? "扫描后把手机回码贴回电脑，邀请 3 分钟有效" : "未探测到公网地址，跨网可能失败，仍可尝试";
                    ShowQr(code);
                };
                current.Status += (text,state) => { if (peer == current) PeerStatus(text,state); };
                await current.StartAsync(AutoPair.IsChecked == true);
                return;
            }
            if (mode == Wifi)
            {
                var direct = group = new DirectGroup();
                await direct.StartAsync(closing.Token);
                direct.Stopped += message => Dispatcher.InvokeAsync(async () =>
                {
                    if (group != direct || closing.IsCancellationRequested) return;
                    group.Dispose();
                    group = null;
                    ShowError(message);
                    await server.StopAsync();
                });
                joinStep = false;
                wifiReady = false;
                ToggleWifi(this, new RoutedEventArgs());
            }
            else
            {
                if (server.Address.Equals(IPAddress.None)) throw new InvalidOperationException("没有可用的局域网地址。可直接选择 Wi-Fi Direct，或连接网络后重新打开。");
                await server.StartAsync();
                Heading.Text = "手机扫码连接";
                Hint.Text = "用手机相机扫码，在系统浏览器中打开";
                Address.Text = new Uri(server.Link).Host;
                NetworkInfo.Visibility = Visibility.Visible;
                ShowQr(server.Link);
            }
            Status.Text = "等待手机扫码";
        }
        catch (Exception ex) when (!closing.IsCancellationRequested)
        {
            group?.Dispose();
            group = null;
            ShowError(ex is Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException ?
                "请先安装 Microsoft Edge WebView2 运行时。" : ex.Message);
        }
        catch (Exception) when (closing.IsCancellationRequested) { }
        finally { Modes.IsEnabled = PeerControls.IsEnabled = true; }
    }

    private void ShowError(string message)
    {
        QrFrame.Visibility = WifiStep.Visibility = NetworkInfo.Visibility = PeerControls.Visibility = Visibility.Collapsed;
        Heading.Text = "暂时无法连接";
        Hint.Text = message;
        Status.Text = "未连接";
        Restart.Visibility = Visibility.Visible;
    }

    private void PeerStatus(string text,string state)
    {
        if (state == "failed") { ShowError(text); return; }
        if (state is "open" or "transfer")
        {
            Dot.Fill = (System.Windows.Media.Brush)Resources["Teal"];
            Status.Text = text;
            Heading.Text = "手机已直连";
            Hint.Text = "保持手机页面打开。选择或拖入文件后，在手机上下载。";
            PeerControls.Visibility = QrFrame.Visibility = Visibility.Collapsed;
            Restart.Visibility = Visibility.Visible;
            Restart.Content = "重新配对";
        }
        else
        {
            Status.Text = state == "connecting" ? "正在连接" : "等待配对";
            if (state == "gather") Heading.Text = text;
            else if (state == "manual" && AutoPair.IsChecked != true && text.StartsWith("请将")) return;
            else Hint.Text = text;
        }
    }

    private void PasteAnswer(object sender, RoutedEventArgs e)
    {
        try { peer?.Accept(Clipboard.GetText().Trim()); }
        catch { Hint.Text = "无法读取剪贴板，请重新复制手机回码"; }
    }
    private void CopyInvite(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(invitation); Hint.Text = "邀请已复制，请通过可信渠道交给自己的手机"; }
        catch { Hint.Text = "无法访问剪贴板，请重试"; }
    }
    private async void ToggleWifi(object sender, RoutedEventArgs e)
    {
        if (group == null) return;
        if (joinStep && !wifiReady)
        {
            var current = group;
            WifiStep.IsEnabled = Modes.IsEnabled = false;
            try
            {
                var ip = current.GroupAddress;
                if (ip == null)
                {
                    Hint.Text = "尚未取得直连地址，请确认手机已连接 " + current.Ssid + " 后重试";
                    return;
                }
                await server.StartAsync(ip);
                if (group != current || closing.IsCancellationRequested) return;
                wifiReady = true;
            }
            catch (Exception ex)
            {
                await server.StopAsync();
                Hint.Text = "无法开启传输，请重试。" + ex.Message;
                return;
            }
            finally { WifiStep.IsEnabled = Modes.IsEnabled = true; }
        }
        joinStep = !joinStep;
        Heading.Text = joinStep ? "第一步 · 连上电脑 Wi-Fi" : "第二步 · 扫码传文件";
        Hint.Text = joinStep ? group.Ssid + "  密码 " + group.Password : "若提示没有互联网，请保持连接，用浏览器打开";
        ShowQr(joinStep ? $"WIFI:T:WPA;S:{group.Ssid};P:{group.Password};;" : server.Link);
        WifiStep.Content = joinStep ? "已连接，显示传文件码" : "返回 Wi-Fi 连接码";
        WifiStep.Visibility = Visibility.Visible;
    }
    private void ShowQr(string text)
    {
        using var data = QRCodeGenerator.GenerateQrCode(text, text.Length > 250 ? QRCodeGenerator.ECCLevel.L : QRCodeGenerator.ECCLevel.M);
        using var code = new PngByteQRCode(data);
        using var bytes = new MemoryStream(code.GetGraphic(9));
        var qr = new BitmapImage();
        qr.BeginInit();
        qr.CacheOption = BitmapCacheOption.OnLoad;
        qr.StreamSource = bytes;
        qr.EndInit();
        QrFrame.Visibility = Visibility.Visible;
        var modules = data.ModuleMatrix.Count;
        int side = text.Length > 250 ? 294 : 264;
        QrFrame.Width = QrFrame.Height = side;
        Qr.Width = Qr.Height = modules * (side / modules);
        Qr.Source = qr;
    }

    private void Choose(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = "选择要发到手机的文件" };
        if (dialog.ShowDialog(this) == true) AddFiles(dialog.FileNames);
    }

    private void ShowHelp(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(this,
            "1. 手机连 Wi-Fi，电脑可以接网线。两端需要能互相访问，访客网或办公网可能隔离设备。\n\n" +
            "2. 用手机相机扫码，在系统浏览器中打开。换网络后，请重新打开随手传再扫码。\n\n" +
            "3. 若 Windows 弹出防火墙提示，仅在可信且获准使用的网络上允许本程序访问。",
            "手机连不上电脑？");
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddFiles(paths);
    }

    public void AddFiles(IEnumerable<string> paths)
    {
        var skipped = false;
        foreach (var path in paths)
        {
            var info = new FileInfo(path);
            if (!info.Exists) { skipped = true; continue; }
            if (shared.Any(f => string.Equals(f.File.FullName, info.FullName, StringComparison.OrdinalIgnoreCase))) continue;
            var item = new SharedFile(Guid.NewGuid(), info);
            shared.Add(item);
            server.Share(item);
        }
        Empty.Visibility = shared.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        peer?.Refresh();
        if (skipped) MessageBox.Show(this, "已跳过无法读取的项目。文件夹请先压缩后再发送。", "随手传");
    }

    private void Remove(object sender, RoutedEventArgs e)
    {
        var item = (SharedFile)((Button)sender).DataContext;
        server.Unshare(item);
        peer?.Refresh();
        shared.Remove(item);
        if (shared.Count == 0) Empty.Visibility = Visibility.Visible;
    }

    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(server.Inbox);
            Process.Start(new ProcessStartInfo(server.Inbox) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "无法打开接收文件夹"); }
    }
}
