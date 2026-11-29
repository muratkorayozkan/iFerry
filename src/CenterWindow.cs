using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using Microsoft.AspNetCore.Builder;

internal partial class TransferWindow
{
    CenterStore? center;
    WebApplication? centerServer;
    CancellationTokenSource? centerLifetime;
    Task? pipeTask;
    DateTime nextSweep;
    string storage = "";
    bool closingCenter;
    const string ClosedText = "Merkez kapalı. Windows’u iPhone’un erişim noktasına bağlayıp merkezi açın.";
    static string PipeName => "iFerry-Center-" + WindowsIdentity.GetCurrent().User!.Value;

    void ConfigureCenter()
    {
        diagnosis.Text = ClosedText;
        ConfigureAutomation();
        centerToggle.Click += async (_, _) => { autoPaused = centerServer is not null; await SetCenterAsync(centerServer is null); };
        Closing += async (_, args) =>
        {
            if (closingCenter || centerServer is null) return;
            args.Cancel = true;
            closingCenter = true;
            try { await StopCenter(); } finally { Close(); }
        };
        addPhone.Click += (_, _) => CenterAction(() =>
        {
            var device = center!.Add(phoneName.Text);
            phoneName.Clear();
            ReloadPhones(device.Key);
        });
        revokePhone.Click += (_, _) => CenterAction(() =>
        {
            if (phone.SelectedItem is not CenterDevice d || !ShowNotice("Cihazı kaldır", d.Name + " için bağlantı ve giden kutusu kaldırılsın mı?", "Kaldır")) return;
            center!.Revoke(d.Key); ReloadPhones();
        });
        phone.SelectionChanged += (_, _) =>
        {
            if (centerServer is null || phone.SelectedItem is not CenterDevice d)
            { centerQr.Source = null; centerAddress.Clear(); outgoing.ItemsSource = null; return; }
            var local = centerServer.Urls.Single() + "/" + d.Key;
            var named = new UriBuilder(local) { Host = Environment.MachineName + ".local" }.Uri.AbsoluteUri;
            organizeDevice.IsChecked = center!.Devices.Single(x => x.Key == d.Key).Organize;
            centerQr.Source = MakeQr(local);
            centerAddress.Text = named + Environment.NewLine + local;
            RefreshCenter();
        };
        enqueue.Click += (_, _) =>
        {
            if (phone.SelectedItem is not CenterDevice d) return;
            var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true };
            if (picker.ShowDialog(this) == true) QueuePaths(d, picker.FileNames);
        };
        retryItem.Click += (_, _) => CenterAction(() =>
        {
            if (outgoing.SelectedItem is Outgoing q && q.State != "Aktarılıyor") center!.State(q.Id, "Bekliyor");
            RefreshCenter();
        });
        timer.Tick += (_, _) => CenterAction(RefreshCenter);
    }

    async Task SetCenterAsync(bool start)
    {
            centerToggle.IsEnabled = false;
            try
            {
                if (centerServer is not null) await StopCenter();
                if (!start) return;
                var wifi = Wifi() ?? throw new IOException("Etkin Wi-Fi bağlantısı bulunamadı.");
                var ip = wifi.GetIPProperties().UnicastAddresses.First(x => x.Address.AddressFamily == AddressFamily.InterNetwork).Address;
                center = new CenterStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iFerry", "center"));
                centerServer = await BrowserTransfer.StartCenterAsync(ip, center, folder, Report, ShowText);
                centerLifetime = new CancellationTokenSource();
                pipeTask = ListenExplorer(centerLifetime.Token);
                centerControls.IsEnabled = true;
                centerToggle.Content = "Merkezi kapat";
                ReloadPhones();
                RefreshCenter();
            }
            catch (Exception ex)
            {
                await StopCenter();
                diagnosis.Text = "Merkez açılamadı. Wi-Fi bağlantısını, açık diğer iFerry örneklerini ve 47330 portunu kontrol edin. " + ex.Message;
            }
            finally { centerToggle.IsEnabled = true; }
    }

    void CenterAction(Action action)
    {
        try { action(); } catch (Exception ex) { diagnosis.Text = ex.Message; }
    }
    void QueuePaths(CenterDevice d, string[] paths) => CenterAction(() =>
    {
        center!.Enqueue(d.Key, paths, keepCopy.IsChecked == true); RefreshCenter();
    });
    void ReloadPhones(string? selected = null)
    {
        phone.ItemsSource = center!.Devices;
        phone.SelectedItem = center.Devices.FirstOrDefault(d => d.Key == selected) ?? center.Devices.FirstOrDefault();
    }
    void RefreshCenter()
    {
        if (center is null || centerServer is null) return;
        RefreshHistory();
        if (DateTime.UtcNow >= nextSweep)
        {
            center.Sweep();
            var bytes = new DirectoryInfo(center.Cache).EnumerateFiles("*.part", SearchOption.AllDirectories).Sum(f => f.Length);
            storage = $"Parça önbelleği {bytes:N0} bayt · saklama süresi {CenterStore.KeepDays} gün.";
            nextSweep = DateTime.UtcNow.AddMinutes(1);
        }
        diagnosis.Text = $"Wi-Fi · {centerServer.Urls.Single()} · {storage} Kopyalar: {center.CopiesSize:N0} bayt. .local adresi açılmazsa IP adresini kullanın.";
        if (phone.SelectedItem is CenterDevice d)
        {
            var items = center.Items(d.Key);
            if (outgoing.ItemsSource is Outgoing[] old && old.SequenceEqual(items)) return;
            var id = (outgoing.SelectedItem as Outgoing)?.Id;
            outgoing.ItemsSource = items;
            outgoing.SelectedItem = items.FirstOrDefault(q => q.Id == id);
        }
    }
    async Task StopCenter()
    {
        centerLifetime?.Cancel();
        if (pipeTask is not null) await pipeTask;
        centerLifetime?.Dispose(); centerLifetime = null; pipeTask = null;
        if (centerServer is not null)
        {
            await centerServer.StopAsync();
            await centerServer.DisposeAsync();
            centerServer = null;
        }
        center?.Dispose(); center = null;
        centerControls.IsEnabled = false; phone.ItemsSource = null;
        centerAddress.Clear(); centerQr.Source = null; outgoing.ItemsSource = null;
        diagnosis.Text = ClosedText; centerToggle.Content = "Merkezi aç"; nextSweep = default;
    }

    // Explorer launches a new process. Forward its selection to the active center.
    static async Task<bool> ForwardToCenter(string[] paths)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(250);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(JsonSerializer.Serialize(paths));
            using var reader = new StreamReader(pipe);
            return await reader.ReadLineAsync() == "OK";
        }
        catch (TimeoutException) { return false; }
        catch (IOException) { return false; }
    }
    async Task ListenExplorer(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var reader = new StreamReader(pipe, leaveOpen: true);
                var paths = JsonSerializer.Deserialize<string[]>(await reader.ReadLineAsync(timeout.Token) ?? "null");
                bool accepted = paths is { Length: > 0 } && phone.SelectedItem is CenterDevice;
                if (accepted)
                {
                    center!.Enqueue(((CenterDevice)phone.SelectedItem).Key, paths!, keepCopy.IsChecked == true);
                    centerTab.IsChecked = true; RefreshCenter(); Activate();
                }
                using var writer = new StreamWriter(pipe);
                await writer.WriteLineAsync(accepted ? "OK" : "NO");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { diagnosis.Text = ex.Message; try { await Task.Delay(200, ct); } catch (OperationCanceledException) { return; } }
        }
    }
}