# iFerry

[Türkçe](#türkçe) · [English](#english) · [Windows x64 download](https://github.com/muratkorayozkan/iFerry/releases/latest)

![Animated tour of iFerry for Windows showing browser transfer, live folder sharing and iOS Shortcuts](docs/images/iferry-interface.gif)

[Durağan ekran görüntüsü · Still screenshot](docs/images/iferry-interface.png)

## Türkçe

**Geçici Wi-Fi ağı.** Windows Mobil etkin noktasını kapatıp iFerry’de **iPhone’u bağla** düğmesine basın. iPhone kamerasıyla ilk QR kodunu okutup ağa katılın. iFerry aktarım QR kodunu gösterdiğinde ikinci kodu okutun.

iFerry, iPhone ve Windows arasında Wi-Fi üzerinden iki yönlü dosya aktarımı sağlar. Windows’u iPhone’un Kişisel Erişim Noktası’na bağlayarak kullanabilirsiniz. Telefonda Safari, Kestirmeler veya Dosyalar yeterlidir.

1. Windows x64 ZIP paketini yazılabilir bir klasöre çıkarın. .NET 10 Desktop Runtime ve ASP.NET Core Runtime kurulu olmalıdır. `iFerry.exe` dosyasını açın.
2. **Aktarım Merkezi → Merkezi aç** yolunu izleyin. Telefonunuza bir ad verip **Cihaz ekle** düğmesine basın. iPhone’da QR kodunu okutarak Safari’de cihaz sayfasını açın.
3. Windows’a göndermek için telefonda dosyaları seçin. iPhone’a göndermek için Windows’ta hedef telefonu seçip dosyaları pencereye bırakın. Telefonda **Windows’tan al → Listeyi yenile** ile giden kutusunu açın.

Her cihazın kendi adresi ve kalıcı giden kutusu vardır. Bir dosyayı tek başına tekrar kuyruğa alabilir, bir cihazın erişimini kaldırabilirsiniz. Büyük bir yükleme kesilirse merkezi tekrar açıp aynı cihaz sayfasında aynı dosyayı seçin. Merkez, SHA-256 ile doğruladığı parçaları yedi gün saklar ve eksik parçaları ister.

- **Kestirmeler.** Merkezdeki **İlk kurulum** yönergesiyle tek bir iFerry kestirmesi oluşturun. Paylaş menüsünden dosya, metin veya bağlantı gönderin. Ana ekrandan çalıştırdığınızda bilgisayardan bir dosya seçip kaydedin.
- **Geçici aktarım.** Tarayıcıdan aktarım sekmesinde tek seferlik QR oturumu açabilirsiniz. Windows’tan gönderirken iPhone’da tek dosya seçebilir veya birkaçını ZIP olarak indirebilirsiniz.
- **Canlı klasör paylaşımı.** Windows’ta bir klasör seçip QR kodunu iPhone’da okutun. Safari’de alt klasörleri gezebilir ve dosyaları indirebilirsiniz. Liste otomatik yenilenir. Paylaşımı kapattığınızda bağlantı sona erer.
- **SMB.** Paylaşımı ve aktarım hesabını Windows’ta yönetici onayıyla yapılandırın. iPhone’da **Dosyalar → Göz At → Sunucuya Bağlan** yolunu izleyin.
- **AirDrop.** Yerel AirDrop desteği geliştirme aşamasındadır. [Teknik durum](docs/airdrop.md)

Gelen dosyalar **Belgeler → iFerry** klasöründedir. Listede dosya adına tıklayarak açabilirsiniz. Uygulama GitHub Releases üzerinden güncellemeleri denetler. Yeni sürümü **Yeniden başlat ve güncelle** ile kurabilirsiniz.

## English

**Temporary Wi-Fi network.** Turn off Windows Mobile Hotspot and choose **Connect iPhone** in iFerry. Scan the first QR code with the iPhone camera to join the network. When iFerry shows the transfer QR code, scan it to open the transfer page.

iFerry transfers files in both directions between iPhone and Windows over Wi-Fi. Connect Windows to the iPhone’s Personal Hotspot and use Safari, Shortcuts or Files on the phone.

1. Extract the Windows x64 ZIP into a writable folder. Install the .NET 10 Desktop Runtime and ASP.NET Core Runtime, then open `iFerry.exe`.
2. Choose **Aktarım Merkezi → Merkezi aç** (Transfer Center → Open). Name your phone, click **Cihaz ekle** (Add device), and scan the QR code to open its page in Safari.
3. Choose files on the phone to upload them to Windows. To send in the other direction, select the phone on Windows and drop files onto the window. On the phone, choose **Windows’tan al → Listeyi yenile** to refresh the outbox.

Each device has its own address and persistent outbox. Requeue individual files or revoke access for one device. If a large upload is interrupted, reopen the center and select the same file on the same device page. The center keeps verified chunks for seven days, checks their SHA-256 hashes and requests missing chunks.

- **Shortcuts.** Follow the setup guide in the center to create a single iFerry shortcut. Run it from the share sheet to send files, text or links. Run it from the Home Screen to select and save a file from Windows.
- **Temporary transfers.** Open a one-time QR session from the browser transfer tab. When receiving on iPhone, download individual files or a selection as a ZIP.
- **Live folder sharing.** Choose a folder in Windows and scan the QR code on iPhone. Browse subfolders and download files in Safari. The list refreshes automatically. Stopping the share closes the link.
- **SMB.** Configure the Windows share and transfer account with administrator approval. On iPhone, open **Files → Browse → Connect to Server**.
- **AirDrop.** Native AirDrop support is in development. [Technical status](docs/airdrop.md)

Incoming files are saved in **Documents → iFerry**. Click a filename in the app to open it. iFerry checks GitHub Releases for updates. Choose **Yeniden başlat ve güncelle** to restart and install a new version.

## Derleme / Build

Windows üzerinde .NET 10 SDK ile repo kökünden çalıştırın. Run from the repository root on Windows with the .NET 10 SDK.

```powershell
dotnet run --project src/iFerry.csproj
dotnet publish src/iFerry.csproj -c Release --self-contained false -r win-x64 -o artifacts/iFerry
```

Sürüm, GitHub etiketi ve ZIP adı eşleşmelidir. ZIP’in kökünde yayımlanan on çalışma dosyasını tutun ve PDB dosyasını dışarıda bırakın. GitHub varlığı `uploaded` durumunda olmalı ve SHA-256 özeti sunmalıdır.

The project version, GitHub tag and ZIP name must match, for example `0.4.0`, `v0.4.0` and `iFerry-v0.4.0-Windows-x64.zip`. Include the ten published runtime and setup files at the ZIP root, excluding the PDB. The GitHub asset must be in the `uploaded` state and expose its SHA-256 digest.

## Lisans / License

iFerry, MIT lisansı ile sunulur. iFerry is available under the MIT License. [MIT License](LICENSE)

Kalam ve js-sha256 kendi lisanslarıyla dağıtılır. Kalam and js-sha256 are distributed under their respective licenses. [Kalam OFL](src/fonts/OFL.txt) · [js-sha256 license](src/web/SHA256-LICENSE.txt)
