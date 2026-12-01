using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

internal partial class TransferWindow
{
    void ConfigureMenus()
    {
        revisionMenu.Click += (_, _) => ShowNotice(L.T("Revizyon geçmişi"), L.IsEnglish
            ? "v0.7.0 · Live folder sharing and refined interface animations.\n\nv0.6.0 · Bidirectional transfer queue and resumable single-file downloads.\n\nv0.5.0 · Guided Wi-Fi and resumable uploads.\n\nv0.4.3 · Kalam wordmark, English and Turkish, About and revision history.\n\nv0.4.2 · Maximized two-column layout.\n\nv0.4.1 · Responsive Wi-Fi shutdown and transfer finalization.\n\nv0.4.0 · Temporary Wi-Fi via Windows Wi-Fi Direct.\n\nv0.3.0 · Automatic startup, transfer history and file copies.\n\nv0.2.0 · Transfer Center and resumable uploads."
            : "v0.7.0 · Canlı klasör paylaşımı ve yeni arayüz animasyonları.\n\nv0.6.0 · Çift yönlü aktarım kuyruğu ve sürdürülebilir tek dosya indirmeleri.\n\nv0.5.0 · Yönlendirmeli Wi-Fi ve sürdürülebilir yüklemeler.\n\nv0.4.3 · Kalam başlık fontu, Türkçe ve İngilizce, Hakkında ve revizyon geçmişi.\n\nv0.4.2 · Büyütülmüş pencere ve iki sütunlu yerleşim.\n\nv0.4.1 · Wi-Fi kapatma ve aktarım tamamlama düzeltmeleri.\n\nv0.4.0 · Windows Wi-Fi Direct ile geçici ağ.\n\nv0.3.0 · Otomatik başlangıç, aktarım geçmişi ve dosya kopyaları.\n\nv0.2.0 · Aktarım Merkezi ve sürdürülebilir yüklemeler.");
        aboutMenu.Click += (_, _) => ShowNotice($"iFerry {Updates.Current.ToString(3)}", L.IsEnglish
            ? "Transfer files between iPhone and Windows over Wi-Fi.\n\nProject maintainer · Murat Koray Özkan\nWordmark · Kalam Bold (SIL Open Font License)"
            : "iPhone ve Windows arasında Wi-Fi üzerinden dosya aktarın.\n\nProje geliştiricisi · Murat Koray Özkan\nBaşlık fontu · Kalam Bold (SIL Open Font License)");

        var languages = new ContextMenu { PlacementTarget = languageMenu, Placement = PlacementMode.Bottom };
        foreach (var (code, label) in new[] { ("tr", "TR · Türkçe"), ("en", "EN · English") })
        {
            var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = L.Code == code };
            item.Click += (_, _) =>
            {
                item.IsChecked = L.Code == code;
                ChangeLanguage(code);
            };
            languages.Items.Add(item);
        }
        languageMenu.ContextMenu = languages;
        languageMenu.Click += (_, _) => languages.IsOpen = true;
    }

    void ChangeLanguage(string code)
    {
        if (code == L.Code) return;
        if (browserServer is not null || downloadServer is not null || centerServer is not null || folderServer is not null ||
            accessPoint is not null || accessShutdown is not null || !browserSession.IsEnabled ||
            !send.IsEnabled || !centerToggle.IsEnabled || !setup.IsEnabled || !account.IsEnabled)
        {
            ShowNotice(L.T("Dil"), L.T("Önce aktarım oturumlarını kapatın."));
            return;
        }

        try
        {
            L.Save(code);
            Program.RestartRequested = true;
            Close();
        }
        catch (Exception ex)
        {
            ShowNotice(L.T("Dil"), ex.Message);
        }
    }
}
