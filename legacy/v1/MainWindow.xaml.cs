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
        if (network is null)
        {
            MessageBox.Show("请先连接家庭或办公局域网，再打开随手传。", "随手传");
            return;
        }

        var inbox = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "随手传");
        var window = new MainWindow(new TransferServer(network, inbox));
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
        Closed += (_, _) => Task.Run(server.StopAsync).GetAwaiter().GetResult();
    }

    public async Task StartAsync()
    {
        await server.StartAsync();
        using var data = QRCodeGenerator.GenerateQrCode(server.Link, QRCodeGenerator.ECCLevel.M);
        using var code = new PngByteQRCode(data);
        using var bytes = new MemoryStream(code.GetGraphic(9));
        var qr = new BitmapImage();
        qr.BeginInit();
        qr.CacheOption = BitmapCacheOption.OnLoad;
        qr.StreamSource = bytes;
        qr.EndInit();
        Qr.Source = qr;
        Address.Text = new Uri(server.Link).Host;
        Status.Text = "等待手机扫码";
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
        if (skipped) MessageBox.Show(this, "已跳过无法读取的项目。文件夹请先压缩后再发送。", "随手传");
    }

    private void Remove(object sender, RoutedEventArgs e)
    {
        var item = (SharedFile)((Button)sender).DataContext;
        server.Unshare(item);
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
