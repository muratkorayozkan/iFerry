using System.Windows;
using Microsoft.AspNetCore.Builder;
using Microsoft.Win32;

internal partial class TransferWindow
{
    WebApplication? folderServer;

    string FolderToggleLabel => L.IsEnglish ? "Choose folder and share" : "Klasör seç ve paylaş";

    void ConfigureFolderShare()
    {
        folderTab.Content = folderTitle.Text = L.IsEnglish ? "Live folder share" : "Canlı klasör paylaşımı";
        folderHint.Text = L.IsEnglish
            ? "Choose a folder, then scan the QR code on iPhone to browse and download its files."
            : "Klasör seçin. Dosyaları gezmek ve indirmek için QR kodunu iPhone’da okutun.";
        folderToggle.Content = FolderToggleLabel;
        folderToggle.Click += async (_, _) =>
        {
            folderToggle.IsEnabled = false;
            try
            {
                if (folderServer is not null) { await StopFolderShare(); return; }
                var picker = new OpenFolderDialog { Title = FolderToggleLabel };
                if (picker.ShowDialog(this) != true) return;
                var session = await BrowserTransfer.StartFolderShareAsync(TransferAddress(), picker.FolderName);
                folderServer = session.Server;
                folderLink.Text = session.Address;
                folderQr.Source = MakeQr(session.Address);
                folderLink.Visibility = folderQr.Visibility = Visibility.Visible;
                folderStatus.Text = picker.FolderName;
                folderToggle.Content = L.IsEnglish ? "Stop sharing" : "Paylaşımı kapat";
            }
            catch (Exception ex) { folderStatus.Text = ex.Message; }
            finally { folderToggle.IsEnabled = true; }
        };
    }

    async Task StopFolderShare()
    {
        if (folderServer is null) return;
        await folderServer.StopAsync();
        await folderServer.DisposeAsync();
        folderServer = null;
        folderQr.Source = null;
        folderLink.Clear();
        folderLink.Visibility = folderQr.Visibility = Visibility.Collapsed;
        folderToggle.Content = FolderToggleLabel;
        folderStatus.Text = L.IsEnglish ? "Sharing stopped." : "Paylaşım kapatıldı.";
    }
}
