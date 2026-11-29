using System.IO;
using System.Net.Sockets;
using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

internal partial class TransferWindow
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly string networkFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iFerry", "auto-network");
    Forms.NotifyIcon? tray;
    bool autoPaused;
    string? autoProfile;
    string? previousProfile;
    TransferEvent? lastNotice;

    void ConfigureAutomation()
    {
        if (File.Exists(networkFile)) autoProfile = File.ReadAllText(networkFile);
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            startupTray.IsChecked = key?.GetValue("iFerry") is string;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(L.T("iFerry’yi aç"), null, (_, _) => RestoreWindow());
        menu.Items.Add(L.T("Çıkış"), null, (_, _) => Close());
        tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            Text = "iFerry",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.DoubleClick += (_, _) => RestoreWindow();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) Hide();
            else visibleWindowState = WindowState;
        };
        Closed += (_, _) => { tray.Dispose(); menu.Dispose(); };
        Loaded += async (_, _) =>
        {
            if (Environment.GetCommandLineArgs().Contains("--tray")) Hide();
            await CheckNetworkAsync();
        };
        startupTray.Click += (_, _) => CenterAction(() =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (startupTray.IsChecked == true) key.SetValue("iFerry", $"\"{Environment.ProcessPath}\" --tray");
            else key.DeleteValue("iFerry", false);
        });
        autoNetwork.Content = autoProfile is null ? L.T("Bu Wi-Fi’de otomatik aç") : L.T("Otomatik açmayı kapat ({0})", autoProfile);
        autoNetwork.Click += async (_, _) =>
        {
            try
            {
                if (autoProfile is not null)
                {
                    File.Delete(networkFile);
                    autoProfile = null;
                    autoNetwork.Content = L.T("Bu Wi-Fi’de otomatik aç");
                    return;
                }
                autoProfile = await NetworkProfile() ?? throw new IOException(L.T("Etkin Wi-Fi profili bulunamadı."));
                Directory.CreateDirectory(Path.GetDirectoryName(networkFile)!);
                File.WriteAllText(networkFile, autoProfile);
                autoPaused = false;
                autoNetwork.Content = L.T("Otomatik açmayı kapat ({0})", autoProfile);
                await CheckNetworkAsync();
            }
            catch (Exception ex) { diagnosis.Text = ex.Message; }
        };
        organizeDevice.Click += (_, _) => CenterAction(() =>
        {
            if (phone.SelectedItem is CenterDevice device) center!.Organize(device.Key, organizeDevice.IsChecked == true);
        });
        historyFilter.TextChanged += (_, _) => RefreshHistory();
        timer.Tick += async (_, _) => await CheckNetworkAsync();
    }

    WindowState visibleWindowState = WindowState.Maximized;

    void RestoreWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = visibleWindowState;
        Activate();
    }

    static async Task<string?> NetworkProfile()
    {
        var wifi = Wifi();
        if (wifi is null) return null;
        int? index = wifi.GetIPProperties().GetIPv4Properties()?.Index;
        if (index is null) return null;
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command",
            $"[Console]::OutputEncoding = [Text.Encoding]::UTF8; (Get-NetConnectionProfile -InterfaceIndex {index.Value} -ErrorAction SilentlyContinue).Name" })
            start.ArgumentList.Add(argument);
        start.StandardOutputEncoding = System.Text.Encoding.UTF8;
        using var process = System.Diagnostics.Process.Start(start)!;
        var profile = (await process.StandardOutput.ReadToEndAsync()).Trim();
        await process.WaitForExitAsync();
        return profile.Length == 0 ? null : profile;
    }

    bool checkingNetwork;

    async Task CheckNetworkAsync()
    {
        if (autoProfile is null || accessPoint is not null || closingCenter || !centerToggle.IsEnabled || checkingNetwork || applyingUpdate) return;
        checkingNetwork = true;
        try
        {
            string? profile = await NetworkProfile();
            if (closingCenter || accessPoint is not null || !centerToggle.IsEnabled || applyingUpdate) return;
            if (profile != previousProfile) autoPaused = false;
            previousProfile = profile;
            var ip = Wifi()?.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address;
            if (profile != autoProfile || ip is null)
            {
                if (centerServer is not null && automaticSession) await SetCenterAsync(false);
                return;
            }
            if (!autoPaused && (centerServer is null || new Uri(centerServer.Urls.Single()).Host != ip.ToString()))
            {
                await SetCenterAsync(true);
                automaticSession = centerServer is not null;
            }
        }
        catch (Exception ex) { diagnosis.Text = ex.Message; }
        finally { checkingNetwork = false; }
    }
    bool automaticSession;

    void RefreshHistory()
    {
        if (center is null) return;
        var history = center.History;
        if (history.FirstOrDefault() is { } current && current != lastNotice)
        {
            if (lastNotice is not null || !IsVisible)
                tray?.ShowBalloonTip(3000, "iFerry", $"{current.File} · {L.T(current.Status)}", Forms.ToolTipIcon.Info);
            lastNotice = current;
        }
        var filtered = history.Where(item => item.Label.Contains(historyFilter.Text, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        if (transferHistory.ItemsSource is not TransferEvent[] previous || !previous.SequenceEqual(filtered))
            transferHistory.ItemsSource = filtered;
    }
}
