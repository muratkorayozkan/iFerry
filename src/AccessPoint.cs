using System.Net;
using System.Security.Cryptography;
using System.Windows;
using Windows.Devices.WiFiDirect;
using Windows.Security.Credentials;

internal partial class TransferWindow
{
    WiFiDirectAdvertisementPublisher? accessPoint;
    WiFiDirectConnectionListener? accessListener;
    readonly List<WiFiDirectDevice> accessClients = [];
    IPAddress? accessAddress;
    Task? accessShutdown;
    bool closingAccessPoint;

    void ConfigureAccessPoint()
    {
        accessToggle.Click += async (_, _) =>
        {
            if (browserServer is not null || downloadServer is not null || centerServer is not null ||
                !browserSession.IsEnabled || !send.IsEnabled || !centerToggle.IsEnabled)
            {
                accessStatus.Text = "Önce aktarım oturumlarını kapatın.";
                return;
            }
            if (accessPoint is not null) { await StopAccessPointAsync(); return; }
            try
            {
                var name = "iFerry-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(3));
                var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
                var publisher = new WiFiDirectAdvertisementPublisher();
                accessPoint = publisher;
                publisher.Advertisement.IsAutonomousGroupOwnerEnabled = true;
                publisher.Advertisement.LegacySettings.IsEnabled = true;
                publisher.Advertisement.LegacySettings.Ssid = name;
                publisher.Advertisement.LegacySettings.Passphrase = new PasswordCredential { Password = password };
                publisher.StatusChanged += (sender, args) => Dispatcher.InvokeAsync(async () =>
                {
                    if (sender != accessPoint) return;
                    if (args.Status is WiFiDirectAdvertisementPublisherStatus.Aborted or WiFiDirectAdvertisementPublisherStatus.Stopped)
                    {
                        await StopAccessPointAsync();
                        accessStatus.Text = $"Wi-Fi ağı durdu ({args.Error}). Windows Mobil etkin noktasını ve Wi-Fi sürücüsünü kontrol edin.";
                    }
                    else if (args.Status == WiFiDirectAdvertisementPublisherStatus.Started)
                    {
                        accessQr.Source = MakeQr($"WIFI:T:WPA;S:{name};P:{password};;");
                        accessQr.Visibility = Visibility.Visible;
                        accessCredentials.Text = $"{name}   ·   {password}";
                        accessStatus.Text = "iPhone kamerasıyla Wi-Fi QR kodunu okutun ve ağa katılın.";
                    }
                });
                accessListener = new WiFiDirectConnectionListener();
                accessListener.ConnectionRequested += AcceptAccessClient;
                accessToggle.Content = "Geçici Wi-Fi ağını kapat";
                accessStatus.Text = "Wi-Fi ağı açılıyor…";
                publisher.Start();
            }
            catch (Exception ex) { await StopAccessPointAsync(); accessStatus.Text = ex.Message; }
        };
        Closing += async (_, args) =>
        {
            if (args.Cancel || closingAccessPoint || (accessPoint is null && accessShutdown is null)) return;
            args.Cancel = true;
            closingAccessPoint = true;
            await StopAccessPointAsync();
            Close();
        };
    }

    async void AcceptAccessClient(WiFiDirectConnectionListener sender, WiFiDirectConnectionRequestedEventArgs args)
    {
        WiFiDirectDevice? client = null;
        try
        {
            using var request = args.GetConnectionRequest();
            client = await WiFiDirectDevice.FromIdAsync(request.DeviceInformation.Id);
            if (client is null) return;
            var address = client.GetConnectionEndpointPairs().Select(pair => pair.LocalHostName?.CanonicalName)
                .Select(value => IPAddress.TryParse(value, out var parsed) ? parsed : null)
                .FirstOrDefault(ip => ip?.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            await Dispatcher.InvokeAsync(() =>
            {
                if (sender != accessListener || address is null) return;
                accessClients.Add(client);
                client = null;
                accessAddress = address;
                accessStatus.Text = $"Cihaz bağlandı. Tarayıcıdan aktarım veya Aktarım Merkezi ile devam edin. IP {address}";
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() => { if (sender == accessListener) accessStatus.Text = ex.Message; });
        }
        finally { client?.Dispose(); }
    }

    async Task StopAccessPointAsync()
    {
        if (accessShutdown is not null) { await accessShutdown; return; }
        if (accessListener is not null) accessListener.ConnectionRequested -= AcceptAccessClient;
        accessListener = null;
        var publisher = accessPoint;
        accessPoint = null;
        var clients = accessClients.ToArray();
        accessClients.Clear();
        accessAddress = null;
        accessQr.Source = null;
        accessQr.Visibility = Visibility.Collapsed;
        accessCredentials.Clear();
        accessToggle.Content = "Geçici Wi-Fi ağı aç";
        accessToggle.IsEnabled = false;
        accessStatus.Text = "Geçici Wi-Fi ağı kapatılıyor…";
        accessShutdown = Task.Run(() =>
        {
            try
            {
                foreach (var client in clients) client.Dispose();
            }
            finally { publisher?.Stop(); }
        });
        try { await accessShutdown; accessStatus.Text = "Geçici Wi-Fi ağı kapatıldı."; }
        catch (Exception ex) { accessStatus.Text = $"Geçici Wi-Fi ağı kapatılamadı. {ex.Message}"; }
        finally { accessShutdown = null; accessToggle.IsEnabled = true; }
    }

    IPAddress TransferAddress() => accessShutdown is not null
        ? throw new InvalidOperationException("Geçici Wi-Fi ağı kapatılıyor.")
        : accessPoint is not null
        ? accessAddress ?? throw new InvalidOperationException("Önce iPhone’u iFerry Wi-Fi ağına bağlayın.")
        : Wifi()?.GetIPProperties().UnicastAddresses
            .FirstOrDefault(entry => entry.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.Address
            ?? throw new InvalidOperationException("Geçici Wi-Fi ağı açın veya iPhone’un kişisel erişim noktasına bağlanın.");
}
