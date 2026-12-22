using System.Net;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Threading;
using Windows.Devices.WiFiDirect;

namespace Nearby;

// Windows acts as a Wi-Fi Direct group owner. Android joins using standard Wi-Fi.
public sealed class DirectGroup : IDisposable
{
    private WiFiDirectAdvertisementPublisher? publisher;
    private WiFiDirectConnectionListener? listener;
    private WiFiDirectDevice? device;
    private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    public string Ssid { get; private set; } = "";
    public string Password { get; private set; } = "";
    public event Action<string>? Stopped;

    private HashSet<IPAddress> before = [];
    public IPAddress? GroupAddress => Addresses().FirstOrDefault(a => a.Direct && !before.Contains(a.Address)).Address;
    public async Task StartAsync(CancellationToken token)
    {
        if (!NetworkInterface.GetAllNetworkInterfaces().Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211))
            throw new InvalidOperationException("这台电脑未检测到无线网卡。台式机可选择“跨网直传”。");
        before = Addresses().Select(ip => ip.Address).ToHashSet();
        publisher = new WiFiDirectAdvertisementPublisher();
        var advert = publisher.Advertisement;
        advert.IsAutonomousGroupOwnerEnabled = true;
        advert.LegacySettings.IsEnabled = true;
        Ssid = advert.LegacySettings.Ssid;
        Password = advert.LegacySettings.Passphrase.Password;
        listener = new WiFiDirectConnectionListener();
        listener.ConnectionRequested += Requested;
        publisher.StatusChanged += Changed;
        publisher.Start();
        for (int i = 0; i < 80; i++)
        {
            await Task.Delay(250, token);
            if (publisher.Status == WiFiDirectAdvertisementPublisherStatus.Aborted) break;
            if (publisher.Status == WiFiDirectAdvertisementPublisherStatus.Started) return;
        }
        throw new InvalidOperationException("未能启动 Wi-Fi Direct。请开启无线网卡、关闭 Windows 移动热点，确认驱动支持 Wi-Fi Direct。");
    }

    private async void Requested(WiFiDirectConnectionListener sender, WiFiDirectConnectionRequestedEventArgs args)
    {
        try
        {
            using var request = args.GetConnectionRequest();
            var info = request.DeviceInformation;
            bool allow = await ui.InvokeAsync(() => listener != null &&
                MessageBox.Show($"允许设备「{info.Name}」加入本次无线直连？", "随手传", MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes);
            if (!allow) return;
            var connected = await WiFiDirectDevice.FromIdAsync(info.Id);
            await ui.InvokeAsync(() =>
            {
                if (listener == null) { connected?.Dispose(); return; }
                device?.Dispose();
                device = connected;
            });
        }
        catch (Exception) { Stopped?.Invoke("无线配对失败，请重新启动 Wi-Fi Direct 并再次扫码。"); }
    }

    static IEnumerable<(IPAddress Address, bool Direct)> Addresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses
                .Where(a => a.Address.GetAddressBytes() is [10, _, _, _] or [192, 168, _, _] or [172, >=16 and <=31, _, _])
                .Select(a => (a.Address, n.Description.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase)
                    || n.Description.Contains("WiFi Direct", StringComparison.OrdinalIgnoreCase))));

    private void Changed(WiFiDirectAdvertisementPublisher sender, WiFiDirectAdvertisementPublisherStatusChangedEventArgs args)
    {
        if (args.Status is WiFiDirectAdvertisementPublisherStatus.Aborted or WiFiDirectAdvertisementPublisherStatus.Stopped)
            Stopped?.Invoke("无线直连已停止。请检查网卡是否支持 Wi-Fi Direct，并关闭 Windows 移动热点后重试。");
    }

    public void Dispose()
    {
        if (listener != null) listener.ConnectionRequested -= Requested;
        listener = null;
        device?.Dispose();
        device = null;
        if (publisher == null) return;
        publisher.StatusChanged -= Changed;
        if (publisher.Status == WiFiDirectAdvertisementPublisherStatus.Started) publisher.Stop();
        publisher = null;
    }
}
