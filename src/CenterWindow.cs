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


    DateTime nextSweep;
    string storage = "";
    bool closingCenter;
    static readonly string ClosedText = L.T("Merkez kapalı. Windows’u iPhone’un erişim noktasına bağlayıp merkezi açın.");
    internal static string PipeName => "iFerry-Center-" + WindowsIdentity.GetCurrent().User!.Value + "-" + System.Diagnostics.Process.GetCurrentProcess().SessionId;

    void ConfigureCenter()
    {
        diagnosis.Text = ClosedText;
        ConfigureAutomation();
        queueHeading.Text = L.IsEnglish ? "Incoming and outgoing transfers" : "Gelen ve giden aktarımlar";
        queueRetry.Content = L.T("Yeniden dene");
        queueCancel.Content = L.IsEnglish ? "Cancel transfer" : "Aktarımı iptal et";
        queueCancel.Click += (_, _) => CenterAction(() =>
        {
            if (combinedQueue.SelectedItem is QueueProgress row && row.Status is not ("Tamamlandı" or "Gönderildi"))
                center?.Cancel(row.Id);
            RefreshCombinedQueue();
        });
        queueRetry.Click += (_, _) => CenterAction(() =>
        {
            if (center is null || combinedQueue.SelectedItem is not QueueProgress row || center.Active.ContainsKey(row.Id)) return;
            if (row.Receiving)
            {
                if (row.Status == "İptal edildi") center.Incoming[row.Id] = row with { Status = "Yeniden dene", Rate = 0 };
                diagnosis.Text = L.IsEnglish ? "On iPhone, retry or select the same file again." : "iPhone’da yeniden deneyin veya aynı dosyayı tekrar seçin.";
            }
            else center.State(row.Id, "Bekliyor");
            RefreshCombinedQueue();
        });
        var centerLifetime = new CancellationTokenSource();
        Loaded += (_, _) => _ = ListenExplorer(centerLifetime.Token);
        Closed += (_, _) =>
        {
            centerLifetime.Cancel();
            centerLifetime.Dispose();
        };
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
            if (phone.SelectedItem is not CenterDevice d || !ShowNotice(L.T("Cihazı kaldır"), d.Name + L.T(" için bağlantı ve giden kutusu kaldırılsın mı?"), L.T("Kaldır"))) return;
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
        timer.Tick += (_, _) => CenterAction(() => { RefreshCenter(); RefreshCombinedQueue(); });
    }

    async Task SetCenterAsync(bool start)
    {
            centerToggle.IsEnabled = false;
            try
            {
                if (centerServer is not null) await StopCenter();
                if (!start) return;
                var ip = TransferAddress();
                center = new CenterStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iFerry", "center"));
                centerServer = await BrowserTransfer.StartCenterAsync(ip, center, folder, Report, ShowText);
                centerControls.IsEnabled = true;
                centerToggle.Content = L.T("Merkezi kapat");
                ReloadPhones();
                RefreshCenter();
            }
            catch (Exception ex)
            {
                await StopCenter();
                diagnosis.Text = L.T("Merkez açılamadı. Wi-Fi bağlantısını, açık diğer iFerry örneklerini ve 47330 portunu kontrol edin. ") + ex.Message;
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
    void RefreshCombinedQueue()
    {
        if (center is null) { combinedQueue.ItemsSource = null; return; }
        var devices = center.Devices.ToDictionary(d => d.Key, d => d.Name);
        var rows = center.Outbox.Select(item =>
            center.Progress.TryGetValue(item.Id, out var progress) ? progress :
                new QueueProgress(item.Id, item.Device, item.Name,
                    item.State is "Gönderildi" or "Tamamlandı" ? item.Size : 0, item.Size, 0, item.State, false))
            .Concat(center.Incoming.Values.OrderBy(row => row.Name))
            .Select(row => row with { Device = devices.GetValueOrDefault(row.Device, "") }).ToArray();
        if (combinedQueue.ItemsSource is QueueProgress[] old && old.SequenceEqual(rows)) return;
        var selected = (combinedQueue.SelectedItem as QueueProgress)?.Id;
        combinedQueue.ItemsSource = rows;
        combinedQueue.SelectedItem = rows.FirstOrDefault(row => row.Id == selected);
    }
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
            storage = L.T("Parça önbelleği {0:N0} bayt · saklama süresi {1} gün.", bytes, CenterStore.KeepDays);
            nextSweep = DateTime.UtcNow.AddMinutes(1);
        }
        diagnosis.Text = L.T("Wi-Fi · {0} · {1} Kopyalar: {2:N0} bayt. .local adresi açılmazsa IP adresini kullanın.", centerServer.Urls.Single(), storage, center.CopiesSize);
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
        if (centerServer is not null)
        {
            await centerServer.StopAsync();
            await centerServer.DisposeAsync();
            centerServer = null;
        }
        center?.Dispose(); center = null;
        centerControls.IsEnabled = false; phone.ItemsSource = null;
        centerAddress.Clear(); centerQr.Source = null; outgoing.ItemsSource = null;
        diagnosis.Text = ClosedText; centerToggle.Content = L.T("Merkezi aç"); nextSweep = default;
    }

    // Explorer launches a new process. Forward its selection to the active center.
    internal static async Task<bool> ForwardToCenter(string[] paths)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(5000);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using (var writer = new StreamWriter(pipe, leaveOpen: true))
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(paths).AsMemory(), timeout.Token);
                await writer.FlushAsync(timeout.Token);
            }
            using var reader = new StreamReader(pipe, leaveOpen: true);
            return await reader.ReadLineAsync(timeout.Token) == "OK";
        }
        catch (TimeoutException) { return false; }
        catch (OperationCanceledException) { return false; }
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
                bool accepted = paths is not null;
                if (accepted)
                {
                    RestoreWindow();
                    if (paths!.Length > 0) await SendSelectionAsync(paths);
                }
                using var writer = new StreamWriter(pipe);
                await writer.WriteLineAsync(accepted ? "OK" : "NO");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { diagnosis.Text = ex.Message; try { await Task.Delay(200, ct); } catch (OperationCanceledException) { return; } }
        }
    }
}
