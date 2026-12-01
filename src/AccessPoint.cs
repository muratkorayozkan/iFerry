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
    bool guidedConnection;
    System.Windows.Media.ImageSource? joinCode;
    static string ConnectPhoneLabel => L.IsEnglish ? "Connect iPhone" : "iPhone’u bağla";

    void ConfigureAccessPoint()
    {
        accessToggle.Content = ConnectPhoneLabel;
        accessToggle.Click += async (_, _) =>
        {
            if (accessPoint is not null && guidedConnection && browserServer is not null && browserSession.IsEnabled)
                await ToggleBrowserAsync();
            if (browserServer is not null || downloadServer is not null || centerServer is not null || folderServer is not null ||
                !browserSession.IsEnabled || !send.IsEnabled || !centerToggle.IsEnabled)
            {
                accessStatus.Text = L.T("Önce aktarım oturumlarını kapatın.");
                return;
            }
            if (accessPoint is not null) { await StopAccessPointAsync(); return; }
            try
            {
                var name = "iFerry-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(3));
                var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
                var publisher = new WiFiDirectAdvertisementPublisher();
                guidedConnection = true;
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
                        accessStatus.Text = L.T("Wi-Fi ağı durdu ({0}). Windows Mobil etkin noktasını ve Wi-Fi sürücüsünü kontrol edin.", args.Error);
                    }
                    else if (args.Status == WiFiDirectAdvertisementPublisherStatus.Started)
                    {
                        accessQr.Source = MakeQr($"WIFI:T:WPA;S:{name};P:{password};;");
                        joinCode = accessQr.Source;
                        accessQr.Visibility = Visibility.Visible;
                        accessCredentials.Text = $"{name}   ·   {password}";
                        accessStatus.Text = L.IsEnglish ? "Join Wi-Fi · Scan this QR code with the iPhone camera."
                            : "Ağa katıl · Bu QR kodunu iPhone kamerasıyla okutun.";
                    }
                });
                accessListener = new WiFiDirectConnectionListener();
                accessListener.ConnectionRequested += AcceptAccessClient;
                accessToggle.Content = L.T("Geçici Wi-Fi ağını kapat");
                accessStatus.Text = L.T("Wi-Fi ağı açılıyor…");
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
            var accepted = await Dispatcher.InvokeAsync(() =>
            {
                if (sender != accessListener || address is null) return false;
                var first = accessAddress is null;
                accessClients.Add(client);
                client.ConnectionStatusChanged += AccessClientChanged;
                client = null;
                accessAddress = address;
                accessStatus.Text = L.T("Cihaz bağlandı. Tarayıcıdan aktarım veya Aktarım Merkezi ile devam edin. IP {0}", address);
                return first && guidedConnection;
            });
            if (accepted)
                await Dispatcher.InvokeAsync(async () =>
                {
                    if (sender != accessListener || !browserSession.IsEnabled || applyingUpdate) return;
                    browser.IsChecked = true;
                    if (browserServer is not null && !browserServer.Urls.Any(url =>
                        Uri.TryCreate(url, UriKind.Absolute, out var endpoint) && endpoint.Host == address!.ToString()))
                        await ToggleBrowserAsync();
                    if (browserServer is null) await ToggleBrowserAsync();
                    else
                    {
                        accessQr.Source = browserQr.Source;
                        accessQr.Visibility = Visibility.Visible;
                        accessStatus.Text = L.IsEnglish ? "Connection restored · Scan the transfer QR code."
                            : "Bağlantı geri geldi · Aktarım QR kodunu okutun.";
                    }
                }).Task.Unwrap();
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() => { if (sender == accessListener) accessStatus.Text = ex.Message; });
        }
        finally { client?.Dispose(); }
    }

    void AccessClientChanged(WiFiDirectDevice device, object args)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (device.ConnectionStatus != WiFiDirectConnectionStatus.Disconnected || !accessClients.Remove(device)) return;
            device.ConnectionStatusChanged -= AccessClientChanged;
            _ = Task.Run(device.Dispose);
            if (accessClients.Count != 0) return;
            accessAddress = null;
            accessQr.Source = joinCode;
            accessQr.Visibility = joinCode is null ? Visibility.Collapsed : Visibility.Visible;
            accessStatus.Text = L.IsEnglish ? "Connection lost · Waiting for iPhone to rejoin Wi-Fi."
                : "Bağlantı kesildi · iPhone’un ağa yeniden katılması bekleniyor.";
        });
    }

    async Task StopAccessPointAsync()
    {
        if (accessShutdown is not null) { await accessShutdown; return; }
        if (accessListener is not null) accessListener.ConnectionRequested -= AcceptAccessClient;
        accessListener = null;
        var publisher = accessPoint;
        accessPoint = null;
        var clients = accessClients.ToArray();
        foreach (var client in clients) client.ConnectionStatusChanged -= AccessClientChanged;
        accessClients.Clear();
        accessAddress = null;
        joinCode = null;
        guidedConnection = false;
        accessQr.Source = null;
        accessQr.Visibility = Visibility.Collapsed;
        accessCredentials.Clear();
        accessToggle.Content = ConnectPhoneLabel;
        accessToggle.IsEnabled = false;
        accessStatus.Text = L.T("Geçici Wi-Fi ağı kapatılıyor…");
        accessShutdown = Task.Run(() =>
        {
            try
            {
                foreach (var client in clients) client.Dispose();
            }
            finally { publisher?.Stop(); }
        });
        try { await accessShutdown; accessStatus.Text = L.T("Geçici Wi-Fi ağı kapatıldı."); }
        catch (Exception ex) { accessStatus.Text = L.T("Geçici Wi-Fi ağı kapatılamadı. {0}", ex.Message); }
        finally { accessShutdown = null; accessToggle.IsEnabled = true; }
    }

    IPAddress TransferAddress() => accessShutdown is not null
        ? throw new InvalidOperationException(L.T("Geçici Wi-Fi ağı kapatılıyor."))
        : accessPoint is not null
        ? accessAddress ?? throw new InvalidOperationException(L.T("Önce iPhone’u iFerry Wi-Fi ağına bağlayın."))
        : Wifi()?.GetIPProperties().UnicastAddresses
            .FirstOrDefault(entry => entry.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.Address
            ?? throw new InvalidOperationException(L.T("Geçici Wi-Fi ağı açın veya iPhone’un kişisel erişim noktasına bağlanın."));
}
