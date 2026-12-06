<p align="center">
  <img src="assets/icon.png" alt="SrdHype Logo" width="96" />
</p>

<h1 align="center">SrdHype</h1>

<p align="center">
  <strong>Windows için Sıfır Yankılı (Zero-Echo) Sistem Geneli Ses Yükseltici</strong><br/>
  %100'den %600'e (+15.6 dB) kadar gerçek zamanlı ses güçlendirme, yumuşak sınırlayıcı (Soft Limiter) ve Bass Boost.
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-0078D6?style=flat-square" />
  <img alt="C#" src="https://img.shields.io/badge/C%23-WPF%20%2F%20WASAPI-68217A?style=flat-square" />
  <img alt="Rust" src="https://img.shields.io/badge/Rust-no__std%20Native%20DSP-DEA584?style=flat-square" />
  <img alt="License" src="https://img.shields.io/badge/Lisans-MIT-22C55E?style=flat-square" />
</p>

---

## Nedir?

**SrdHype**, Windows'un yerleşik `%100` ses sınırını aşmak için geliştirilmiş hafif, tamamen çevrimdışı çalışan ve harici hiçbir üçüncü parti kütüphane gerektirmeyen bir masaüstü ses yükselticisidir.

Klasik loopback tabanlı ses yükselticilerde sıkça yaşanan **çift ses / yankı (echo)** problemini çözmek için **Zero-Echo Single-Stream** motorunu kullanır:

1. **WASAPI Process Loopback (`VAD\Process_Loopback`)**: Kendi ses akışını hariç tutarak sistemdeki diğer tüm uygulamaların sesini 32-bit float formatında düşük gecikmeyle yakalar.
2. **-60 dB Akıllı Oturum Kısma (Session Ducking)**: Güçlendirme aktifken kaynak uygulamaların doğrudan hoparlöre giden kuru (dry) akışını `-60 dB` (`0.001x`) seviyesine indirir ve 32-bit kayan noktalı DSP hattında `1000x` telafi ederek hoparlörden **yalnızca tek ve temiz bir akışın** çıkmasını sağlar.
3. **Gerçek Zamanlı DSP**:
   - **%100 – %600 (+0.0 dB ila +15.6 dB)** arası yumuşak geçişli kazanç kontrolü
   - **Soft Limiter**: `0.90` eşiğinin üzerinde üstel (exponential) yumuşak kırpma koruyucusu ile bozulmayı (clipping) önler
   - **Bass Boost**: `110 Hz` merkezli `+6.0 dB` RBJ Low-Shelf Biquad filtresi

---

## Özellikler

- **%600'e Kadar Ses Artırma:** Kaydırıcı veya hızlı ön ayar butonları (`100%`, `200%`, `300%`, `450%`, `600%`) ile anında kontrol.
- **Sıfır Yankı (Zero-Echo):** MMCSS `"Pro Audio"` gerçek zamanlı iş parçacığı önceliği ve akıllı oturum kısma ile gecikmesiz, yankısız ses.
- **Canlı Tepe Seviye Göstergesi (Peak Meter):** Çıkış ses seviyesini gerçek zamanlı izleyin.
- **Çıkış Cihazı Seçimi:** Kulaklık, hoparlör veya harici DAC cihazları arasında anında geçiş yapın.
- **Sistem Tepsisi (Tray) Desteği:** Pencere kapatıldığında arka planda sessizce çalışmaya devam eder; sağ tık menüsünden hızlı seviye değiştirilebilir ve `--minimized` argümanıyla simge durumunda başlatılabilir.
- **Tamamen Çevrimdışı & Sıfır Bağımlılık:** Ağ erişimi yok, telemetri yok, kurulum veya ekstra runtime gerektirmez. Uygulama kapandığında tüm uygulama ses seviyelerini otomatik olarak eski hâline döndürür.

---

## Gereksinimler

- **Windows 10 (2004 / Build 19041 ve üzeri)** veya **Windows 11 (64-bit)** *(WASAPI Process Loopback desteği için)*
- **.NET Framework 4.x** *(Windows 10/11 ile yerleşik gelir)*
- *(İsteğe bağlı)* Native DSP/APO DLL'ini yeniden derlemek için **Rust (`rustc`)** ve **Visual Studio C++ Build Tools / Windows SDK**

---

## Kurulum ve Kullanım

### Hazır Çalıştırılabilir Dosya
**Releases** sayfasından en güncel `SrdHype.exe` dosyasını ve `assets/` klasörünü indirip `SrdHype.exe` dosyasını doğrudan çalıştırabilirsiniz.

### Kaynak Koddan Derleme

Hiçbir ek SDK veya NuGet paketi indirmeden doğrudan Windows yerleşik `csc.exe` derleyicisiyle derleyebilirsiniz:

```powershell
.\build.ps1
```

İsteğe bağlı olarak `#![no_std]` Rust native DSP modülünü (`native\SrdHype.Apo.dll`) de derlemek için:

```powershell
.\build.ps1 -BuildNative
```

---

## Proje Yapısı

```text
srdhype/
├── SrdHype.cs              # WPF arayüzü, MVVM katmanı ve Zero-Echo WASAPI DSP motoru
├── native/
│   └── srdhype_apo.rs      # #![no_std] Rust native DSP / APO modülü
├── assets/
│   ├── icon.ico            # Uygulama ve sistem tepsisi simgesi
│   └── icon.png            # Arayüz ve README logosu
├── build.ps1               # Tek komutla derleme scripti
├── LICENSE                 # MIT Lisansı
└── README.md
```

---

## Güvenlik ve İşitme Uyarısı

> **Uyarı:** Yüksek ses seviyeleri (`%300 – %600`) özellikle kulaklık kullanımında işitme sağlığınıza veya hoparlörlerinize zarar verebilir. **Soft Limiter** seçeneğini açık tutmanız ve sesi kademeli artırmanız önerilir.

---

## Lisans

Bu proje [MIT Lisansı](LICENSE) altında açık kaynak olarak sunulmaktadır.
