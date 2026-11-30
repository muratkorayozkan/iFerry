using System.IO;
using System.Windows.Media.Imaging;
using Microsoft.AspNetCore.Builder;
using QRCoder;
using System.Windows;
using System.Windows.Threading;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;

internal static class Program
{
    internal static bool RestartRequested { get; set; }

    [STAThread]
    static void Main(string[] args)
    {
        var paths = args.Where(arg => arg != "--tray").ToArray();
        using (var instance = new Mutex(true, @"Local\" + TransferWindow.PipeName, out var first))
        {
            if (!first)
            {
                if (paths.Length > 0 || !args.Contains("--tray"))
                    TransferWindow.ForwardToCenter(paths).GetAwaiter().GetResult();
                return;
            }
            try
            {
                var app = new Application();
                app.Run(new TransferWindow());
            }
            finally { instance.ReleaseMutex(); }
        }
        if (RestartRequested)
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true });
    }
}

internal partial class TransferWindow : Window
{
    readonly string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iFerry");
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(4) };
    WebApplication? browserServer;
    WebApplication? downloadServer;
    (string Stage, string Tag)? pendingUpdate;
    bool installing;
    bool applyingUpdate;
    bool installQueued;

    public TransferWindow()
    {
        InitializeComponent();
        ConfigureMenus();
        ConfigureTransferActions();
        ConfigureCenter();
        ConfigureAccessPoint();
        foreach (var tab in new[] { browser, shortcut, smb, centerTab, airdrop })
            tab.Checked += (_, _) => AnimateMethodPanel();
        foreach (var button in new[] { send, browserSession, setup, account, update, open })
        {
            button.RenderTransform = new System.Windows.Media.TranslateTransform();
            button.Click += (_, _) =>
            {
                if (SystemParameters.ClientAreaAnimation)
                    button.RenderTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
                        new System.Windows.Media.Animation.DoubleAnimation(2, 0, TimeSpan.FromMilliseconds(110))
                        { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
            };
        }
        send.Click += async (_, _) => await ToggleDownloadAsync();
        browserSession.Click += async (_, _) => await ToggleBrowserAsync();
        account.Click += async (_, _) =>
        {
            account.IsEnabled = false;
            try
            {
                var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = true, Verb = "runas" };
                foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, "New-SmbTransferAccount.ps1"), "-Folder", folder })
                    start.ArgumentList.Add(arg);
                using var process = Process.Start(start)!;
                await process.WaitForExitAsync();
                ShowNotice(process.ExitCode == 0 ? L.T("Aktarım hesabı hazır") : L.T("Hesap ayarlanamadı"),
                    process.ExitCode == 0 ? L.T("{0} hesabıyla bağlanabilirsiniz.", $"{Environment.MachineName}\\iPhoneTransfer") :
                    L.T("SMB ekranında önce paylaşımı yapılandırın ve yönetici onayı vererek tekrar deneyin."));
            }
            catch (Exception ex) { ShowNotice(L.T("Hesap ayarlanamadı"), ex.Message); }
            finally { account.IsEnabled = true; }
        };
        open.Click += (_, _) => Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        setup.Click += async (_, _) => await ConfigureAsync();
        timer.Tick += (_, _) => RefreshState();
        update.Click += async (_, _) => await HandleUpdate(true);
        timer.Tick += async (_, _) => { if (installQueued && update.IsEnabled) await HandleUpdate(false); };
        Loaded += async (_, _) =>
        {
            RefreshState();
            var updateError = Path.Combine(AppContext.BaseDirectory, "iFerry-update-error.txt");
            if (File.Exists(updateError))
            {
                try { ShowNotice(L.IsEnglish ? "Update failed" : "Güncelleme başarısız", File.ReadAllText(updateError)); File.Delete(updateError); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            timer.Start();
            var args = Environment.GetCommandLineArgs().Skip(1).Where(arg => arg != "--tray").ToArray();
            if (args.Length > 0)
            {
                await SendSelectionAsync(args);
            }
            await HandleUpdate(false);
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            if (!installing && pendingUpdate is { } pending) Directory.Delete(pending.Stage, true);
        };

        async Task HandleUpdate(bool manual)
        {
            update.IsEnabled = false;
            try
            {
                if (pendingUpdate is { } pending)
                {
                    if (installQueued && manual)
                    {
                        installQueued = false;
                        update.Content = L.T("Yeniden başlat ve güncelle");
                        updateStatus.Text = L.T("{0} kuruluma hazır.", pending.Tag);
                        return;
                    }
                    if (accessShutdown is not null || !accessToggle.IsEnabled ||
                        !centerToggle.IsEnabled || !browserSession.IsEnabled ||
                        !send.IsEnabled || !setup.IsEnabled || !account.IsEnabled)
                    {
                        var busy = L.IsEnglish ? "An operation is still running. Wait for it to finish, then try again."
                            : "Bir işlem hâlâ sürüyor. Tamamlandığında güncellemeyi yeniden başlatın.";
                        updateStatus.Text = busy;
                        if (manual) ShowNotice(L.T("Güncelleme hazır"), busy);
                        return;
                    }
                    var prompt = L.T("{0} yüklensin ve iFerry yeniden başlatılsın mı?", pending.Tag);
                    applyingUpdate = true;
                    if (centerServer is not null || browserServer is not null || downloadServer is not null || accessPoint is not null)
                        prompt += "\n\n" + (L.IsEnglish
                            ? "Updating closes open transfer sessions and temporary Wi-Fi. Wait for transfers to finish before continuing."
                            : "Güncelleme açık aktarım oturumlarını ve geçici Wi-Fi ağını kapatır. Devam etmeden önce aktarımların bitmesini bekleyin.");
                    if (!installQueued && !ShowNotice(L.T("Güncelleme hazır"), prompt,
                        L.IsEnglish ? "Install when transfers finish" : "Aktarımlar bitince kur")) return;
                    if (!BrowserTransfer.TryDrainTransfers())
                    {
                        installQueued = true;
                        update.Content = L.IsEnglish ? "Cancel scheduled update" : "Planlanan güncellemeyi iptal et";
                        updateStatus.Text = L.IsEnglish ? "Waiting for transfers to finish…" : "Aktarımların bitmesi bekleniyor…";
                        return;
                    }
                    installQueued = false;
                    IsEnabled = false;
                    if (browserServer is not null) await ToggleBrowserAsync();
                    if (downloadServer is not null) await ToggleDownloadAsync();
                    if (centerServer is not null) await StopCenter();
                    if (accessPoint is not null) await StopAccessPointAsync();
                    if (browserServer is not null || downloadServer is not null)
                        throw new InvalidOperationException(L.T("Önce aktarım oturumlarını kapatın."));
                    var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
                    var updater = Path.Combine(pending.Stage, "ApplyUpdate.ps1");
                    File.Copy(Path.Combine(AppContext.BaseDirectory, "Update-iFerry.ps1"), updater, true);
                    foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "RemoteSigned", "-File", updater,
                        "-Target", Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), "-AppPid", Environment.ProcessId.ToString() })
                        start.ArgumentList.Add(arg);
                    using var process = Process.Start(start) ?? throw new InvalidOperationException(L.T("Güncelleyici başlatılamadı."));
                    installing = true;
                    Close();
                    return;
                }
                updateStatus.Text = L.T("Güncellemeler denetleniyor…");
                pendingUpdate = await Updates.DownloadAsync();
                if (!IsLoaded)
                {
                    if (pendingUpdate is { } staged) Directory.Delete(staged.Stage, true);
                    return;
                }
                updateStatus.Text = pendingUpdate is { } ready ? L.T("{0} kuruluma hazır.", ready.Tag) : L.T("iFerry {0} güncel.", Updates.Current.ToString(3));
                if (pendingUpdate is not null) update.Content = L.T("Yeniden başlat ve güncelle");
            }
            catch (Exception ex) { updateStatus.Text = manual ? ex.Message : L.T("Güncelleme denetlenemedi."); }
            finally
            {
                if (!installing) BrowserTransfer.ResumeTransfers();
                applyingUpdate = false;
                IsEnabled = true;
                update.IsEnabled = true;
            }
        }
    }

    async Task ToggleBrowserAsync()
    {
        browserSession.IsEnabled = false;
        try
        {
            if (browserServer is not null)
            {
                await browserServer.StopAsync();
                await browserServer.DisposeAsync();
                browserServer = null;
                remember.IsEnabled = forget.IsEnabled = true;
                browserSession.Content = L.T("Oturumu başlat");
                browserAddress.Visibility = browserQr.Visibility = Visibility.Collapsed;
                browserStatus.Text = L.T("Oturum kapatıldı.");
                if (guidedConnection && accessAddress is not null)
                {
                    accessQr.Source = null;
                    accessQr.Visibility = Visibility.Collapsed;
                    accessStatus.Text = L.IsEnglish ? "Transfer session closed. Temporary Wi-Fi is still open."
                        : "Aktarım oturumu kapatıldı. Geçici Wi-Fi ağı açık.";
                }
                return;
            }
            var ip = TransferAddress();
            string? token = remember.IsChecked == true ? ReadPairing() : null;
            var session = await BrowserTransfer.StartAsync(ip, folder, Report, ShowText, token);
            browserServer = session.Server;
            remember.IsEnabled = forget.IsEnabled = false;
            browserSession.Content = L.T("Oturumu kapat");
            browserAddress.Text = token is null || accessAddress is not null ? session.Address :
                new UriBuilder(session.Address) { Host = Environment.MachineName + ".local" }.Uri.AbsoluteUri;
            browserAddress.Visibility = Visibility.Visible;
            browserQr.Source = MakeQr(browserAddress.Text);
            browserQr.Visibility = Visibility.Visible;
            if (guidedConnection && accessAddress is not null)
            {
                accessQr.Source = browserQr.Source;
                accessQr.Visibility = Visibility.Visible;
                accessCredentials.Clear();
                accessStatus.Text = L.IsEnglish ? "Open transfer · Scan the new QR code on iPhone."
                    : "Aktarımı aç · iPhone’da yeni QR kodunu okutun.";
            }
            browserStatus.Text = L.T("Oturum açık. Dosyalar iFerry klasörüne kaydedilir.");
        }
        catch (Exception ex) { browserStatus.Text = ex.Message; }
        finally { browserSession.IsEnabled = true; }
    }

    void AnimateMethodPanel()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var duration = TimeSpan.FromMilliseconds(160);
        methodPanel.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(.72, 1, duration)
            { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
        var shift = (System.Windows.Media.TranslateTransform)methodPanel.RenderTransform;
        shift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new System.Windows.Media.Animation.DoubleAnimation(5, 0, duration)
            { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
    }

    static BitmapImage MakeQr(string address)
    {
        using var data = QRCodeGenerator.GenerateQrCode(address, QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(data);
        using var png = new MemoryStream(qr.GetGraphic(5));
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = png;
        bitmap.EndInit();
        return bitmap;
    }

    async Task ToggleDownloadAsync(string[]? selection = null)
    {
        send.IsEnabled = false;
        try
        {
            if (downloadServer is not null)
            {
                if (selection is not null) { sendStatus.Text = L.T("Önce açık indirme oturumunu kapatın."); return; }
                await downloadServer.StopAsync();
                await downloadServer.DisposeAsync();
                downloadServer = null;
                sendQr.Visibility = Visibility.Collapsed;
                sendQr.Source = null;
                listMode.Visibility = Visibility.Collapsed;
                send.Content = L.T("iPhone’a gönder");
                sendStatus.Text = L.T("İndirme oturumu kapatıldı.");
                return;
            }
            if (selection is null)
            {
                var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = L.T("iPhone’a gönderilecek dosyaları seçin") };
                if (picker.ShowDialog(this) != true) return;
                selection = picker.FileNames;
            }
            var ip = TransferAddress();
            var paths = selection;
            var session = await BrowserTransfer.StartDownloadAsync(ip, paths, Report);
            downloadServer = session.Server;
            send.Content = L.T("İndirme oturumunu kapat");
            downloadAddress = session.Address;
            listMode.Visibility = Visibility.Visible;
            RefreshDownloadQr();
            sendQr.Visibility = Visibility.Visible;
            var label = paths.Length == 1 ? Path.GetFileName(paths[0]) : L.T("{0} dosya (ZIP)", paths.Length);
            sendStatus.Text = L.T("{0} hazır. İndirmek için bu QR kodunu iPhone kamerasıyla okutun.", label);
        }
        catch (Exception ex) { sendStatus.Text = ex.Message; }
        finally { send.IsEnabled = true; }
    }

    static NetworkInterface? Wifi() => NetworkInterface.GetAllNetworkInterfaces()
        .FirstOrDefault(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && n.OperationalStatus == OperationalStatus.Up &&
            n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork));

    void RefreshState()
    {
        try
        {
            var ip = Wifi()?.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address;
            address.Text = ip == null ? "" : $"smb://{ip}/iFerry";
            bool shared = Directory.Exists(@"\\localhost\iFerry");
            status.Text = ip == null ? L.T("iPhone’un kişisel erişim noktasına bağlanın.") :
                shared ? L.T("SMB paylaşımı erişilebilir.") : L.T("SMB paylaşımına erişilemiyor.");
            open.IsEnabled = Directory.Exists(folder);
            files.Items.Clear();
            if (Directory.Exists(folder))
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories)
                    .Where(file => !file.Name.EndsWith(".upload", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(file => file.LastWriteTime))
                    files.Items.Add(new IncomingFile(file.Name, file.FullName, file.Length.ToString("N0") + " " + L.T("bayt")));
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    sealed record IncomingFile(string Name, string FullPath, string Size);

    private void OpenFile(object sender, RoutedEventArgs args)
    {
        if (((FrameworkElement)sender).DataContext is not IncomingFile file) return;
        try { Process.Start(new ProcessStartInfo(file.FullPath) { UseShellExecute = true }); }
        catch (Exception ex) { ShowNotice(L.T("Dosya açılamadı"), ex.Message); }
    }

    async Task ConfigureAsync()
    {
        setup.IsEnabled = false;
        try
        {
            var wifi = Wifi() ?? throw new InvalidOperationException(L.T("Önce iPhone’un kişisel erişim noktasına bağlanın."));
            var gateway = wifi.GetIPProperties().GatewayAddresses.First(g => g.Address.AddressFamily == AddressFamily.InterNetwork).Address;
            if (!ShowNotice(L.T("SMB paylaşımını yapılandır"), L.T("iPhone’un erişim noktasına bağlıysanız devam edin. {0} adresine SMB erişimi açılacak.", gateway), L.T("Yapılandır"))) return;
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = true, Verb = "runas" };
            foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, "Configure-SmbShare.ps1"),
                "-Account", WindowsIdentity.GetCurrent().Name, "-Folder", folder, "-PhoneAddress", gateway.ToString(), "-InterfaceAlias", wifi.Name })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException(L.T("Kurulum başlatılamadı."));
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new InvalidOperationException(L.T("Paylaşım kurulamadı (kod {0}).", process.ExitCode));
            RefreshState();
        }
        catch (Exception ex) { ShowNotice(L.T("Paylaşım yapılandırılamadı"), ex.Message); }
        finally { setup.IsEnabled = true; }
    }
}
