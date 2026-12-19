# Đặc tả sản phẩm & Kiến trúc: ShieldDM

Tài liệu này tổng hợp đầy đủ các tính năng, kiến trúc kỹ thuật và lộ trình triển khai cho **ShieldDM** — trình quản lý tải xuống kết hợp **giao diện chuẩn IDM Classic**, **tốc độ tải đa luồng động + Torrent**, **bộ Extension bắt video/link toàn diện**, và **lá chắn quét mã độc tự động sau khi tải**.

---

## 1. Giao diện Desktop (IDM Classic + Security Column)

### 1.1. Bố cục chính
- **Title Bar & Menu Bar:** `Tasks`, `File`, `Downloads`, `View`, `Security`, `Help` (hỗ trợ phím tắt & dropdown).
- **Toolbar Icon-trên-Chữ:** `Add URL`, `Resume`, `Stop`, `Stop All`, `Delete`, `Delete Completed`, `Options`, `Scheduler`, `Start Queue`, `Stop Queue`, `AV Scan`.
- **Cây `Categories` bên trái (đóng/mở được):**
  - `All Downloads` → `Compressed`, `Documents`, `Music`, `Programs`, `Video`
  - `Unfinished`, `Finished`, `Grabber projects`, `Queues`, `Torrents`
- **Bảng danh sách nhiều cột có kẻ ô:**
  - `File Name` (kèm icon loại tệp), `Q` (Queue), `Size`, `Status`, `Time left`, `Transfer rate`, và cột **`AV Security`** (`✓ Clean`, `⟳ Scanning...`, `⚠ Blocked`).
- **Thanh chi tiết phía dưới:** Hiển thị tiến độ **8 luồng tải động**, trạng thái `MotW (ZoneId=3)`, `SHA-256`, và nhật ký xử lý mới nhất.

### 1.2. Hộp thoại `Options` (9 tab chuẩn IDM)
- **Hàng 1:** `Proxy / Socks`, `Sites Logins`, `Dial Up / VPN`, `Sounds` (bổ sung âm báo khi AV phát hiện mã độc).
- **Hàng 2:** `General` (tích hợp trình duyệt, clipboard monitor), `File types` (đuôi file tự bắt + danh sách site loại trừ), `Save to` (thư mục theo phân loại + Temporary directory), `Downloads` (cùng nút **Virus checking settings → Edit...**), `Connection` (số luồng tối đa `1–32`, ngoại lệ theo server, giới hạn dung lượng).

---

## 2. Lõi tải tốc độ cao & Torrent

### 2.1. HTTP / HTTPS Engine
- **Dynamic Segmentation (Work Stealing):** Kiểm tra `Accept-Ranges: bytes` và `Content-Length`. Khi một luồng xong sớm, tự động cắt đôi phần còn lại của luồng chậm nhất để tải phụ, loại bỏ tình trạng nghẽn ở 99%.
- **Zero-Merge Disk I/O:** Cấp phát dung lượng file đích ngay từ đầu và ghi trực tiếp theo offset (`RandomAccess.WriteAsync` trong .NET) từ RAM buffer (`512 KB – 2 MB/luồng`).
- **Resilience & Queue:** Lưu metadata tiến độ từng mảnh (`ETag`, `Last-Modified`, offset) xuống **SQLite** để Pause/Resume an toàn; hỗ trợ hàng đợi `Main Queue` giới hạn số tệp tải song song và `Refresh Download Address` khi link hết hạn.

### 2.2. Hỗ trợ Torrent & Magnet
- Hỗ trợ mở tệp `.torrent` và liên kết `magnet:?` (dùng **MonoTorrent** nếu viết bằng .NET C#, hoặc `libtorrent` / `librqbit` nếu viết bằng C++/Rust).
- Cho phép chọn lọc từng tệp bên trong torrent trước khi tải, theo dõi Peers/Seeds và quản lý chung trong `Scheduler`.

---

## 3. Lá chắn bảo mật hậu kiểm (Post-Download AV Pipeline)

Khắc phục nhược điểm của IDM truyền thống (để trống quét virus mặc định và thiếu hậu kiểm):

1. **Gắn nhãn & Kích hoạt chuẩn Windows (`IAttachmentExecute`):**
   - Gọi `IAttachmentExecute::Save()` ngay sau khi ghi xong 100% để tự động gắn **`Zone.Identifier` (`ZoneId=3` - Mark of the Web)** và kích hoạt SmartScreen / AV mặc định của Windows.
2. **Quét chủ động qua AV trên máy:**
   - **Windows Defender CLI:** `MpCmdRun.exe -Scan -ScanType 3 -File "<path>"` để lấy exit code tường minh lên UI.
   - **Windows AMSI (`amsi.dll`):** Gọi `AmsiScanBuffer` để tương thích mọi hãng AV đang cài trên máy (Defender, Kaspersky, ESET, Bitdefender...).
3. **Lọc rủi ro & VirusTotal (tùy chọn):**
   - Ưu tiên quét bắt buộc các định dạng rủi ro cao (`.exe`, `.msi`, `.bat`, `.cmd`, `.ps1`, `.vbs`, `.dll`, `.scr`, `.iso`, `.zip`, `.rar`, `.7z` — áp dụng cho cả tệp tải qua **Torrent**).
   - Tùy chọn tính `SHA-256` để tra cứu nhanh qua **VirusTotal API** mà không cần upload tệp.
4. **Hành động bảo vệ trên UI:**
   - Nếu phát hiện mối đe dọa: khóa nút mở tệp trực tiếp, hiển thị cảnh báo đỏ và nút **Xóa / Cách ly ngay**.
   - Với file nén có mật khẩu: thông báo rõ trên UI để người dùng quét lại sau khi giải nén.

---

## 4. Browser Extension (Chromium MV3 + Firefox MV3)

- **Native Messaging:** Giao tiếp hai chiều với app desktop (`ping`, `getSettings` đồng bộ đuôi file, `download` gửi URL + `cookies` đa tầng gồm cả parent domain + `referrer` + `userAgent`).
- **Chế độ bắt tải:**
  - Chromium: `downloads.onDeterminingFilename`; Firefox: `downloads.onCreated` + `pause/cancel/resume`.
  - Hỗ trợ danh sách ngoại lệ domain, lọc dung lượng tối thiểu (`minSizeMB`), giữ `Alt + Click` để nhường trình duyệt tải, tách riêng Google Drive stream khỏi `yt-dlp`.
- **Bắt Video & Stream (`mse-hook.js` + `content.js`):**
  - `webRequest` Media Sniffer (`.m3u8`, `.mpd`, `video/*`, lọc bỏ mảnh `.ts`/`.m4s` nhỏ).
  - Hook `MediaSource` / `SourceBuffer` ở `world: "MAIN"` + `PerformanceObserver` (không đụng `fetch`/`XHR`), kèm **fMP4 Muxer** ghép Video + Audio thành `.mp4` ngay trong trình duyệt.
  - Nút nổi bằng **Closed Shadow DOM** (kéo thả vị trí, hỗ trợ fullscreen, `shadowRoot`, `<canvas>`, và `<iframe>` bị che), kèm chế độ **Ghi hình (`MediaRecorder`)** và **Nạp nhanh (`Fast Buffer` 4.0x + Smart Gap Seeker)**.
- **Tiện ích phụ:** Tải hàng loạt trên trang / vùng bôi đen (`srcset` nét nhất, tự cắt dấu câu thừa), mở link bôi đen xóa khoảng trắng.

---

## 5. Tech Stack đề xuất

| Thành phần | Công nghệ đề xuất | Lý do lựa chọn |
| :--- | :--- | :--- |
| **Desktop UI** | **C# (.NET 8/9) + Avalonia UI** | Đóng gói single-file gọn nhẹ (~30MB, không nặng như Electron), mượt trên Windows. |
| **HTTP Engine** | `SocketsHttpHandler` + `RandomAccess.WriteAsync` | Tận dụng Async I/O tốc độ Gigabit, ghi thẳng theo offset an toàn đa luồng. |
| **Torrent Engine** | **MonoTorrent** | Thuần C#, hỗ trợ Magnet, DHT, chọn file trong torrent. |
| **AV Integration** | `IAttachmentExecute` (COM) + `amsi.dll` + `MpCmdRun.exe` | Chuẩn Windows, tương thích mọi AV cài trên máy. |
| **Database** | **SQLite** | Lưu hàng đợi, metadata phân mảnh, lịch sử và kết quả quét AV. |
| **Extension** | **JavaScript (Manifest V3)** | Dùng chung cho Chrome/Edge/Brave và Firefox. |

---

## 6. Tính năng mở rộng học từ trình tải mã nguồn mở

1. **Multi-Source / Mirror & Metalink (`.meta4` / `.metalink`):** Tải cùng một tệp từ nhiều mirror URL song song; hỗ trợ tự động chuyển luồng sang mirror khác khi một server chậm hoặc lỗi.
2. **Kiểm tra toàn vẹn Checksum tự động:** Cho phép dán `Expected SHA-256 / MD5 / SHA-1` ngay tại hộp thoại `Add URL` để đối chiếu ngay sau khi tải xong 100% (kết hợp cùng bước quét AV).
3. **Auto-Unpack an toàn sau quét AV:** Tự động giải nén `.zip` / `.7z` / `.rar` **chỉ khi kết quả AV báo Sạch**; hỗ trợ tùy chọn xóa file nén gốc sau khi giải nén thành công.
4. **Tích hợp `yt-dlp` + `ffmpeg`:** Chọn chất lượng video (4K/1080p/720p hoặc chỉ trích xuất Audio MP3/M4A), tự động tải kèm phụ đề (`.srt`/`.vtt`) và mux audio + video chất lượng cao nhất.
5. **Giới hạn băng thông theo khung giờ (Bandwidth Profiles):** Tự động bóp băng thông vào giờ làm việc/chơi game và thả tối đa tốc độ vào ban đêm.
6. **JSON-RPC / Remote WebUI nhẹ:** API cục bộ/LAN có xác thực token giúp gửi link tải từ điện thoại hoặc máy khác về PC ở nhà.
7. **Batch Rename & Rule phân loại nâng cao:** Tự động đổi tên tệp theo mẫu (ngày tải, tên miền, số thứ tự) và phân loại vào thư mục đích theo Regex.

---

## 7. Lưu trữ dữ liệu & Cấu hình trong thư mục ẩn của App

- **Không xả rác Registry, không để lộ file cấu hình ở thư mục gốc:** Toàn bộ `config.json`, `shielddm.db` (SQLite), metadata phân mảnh (`.part.meta`), log quét AV và cache tạm được đặt gọn trong **thư mục ẩn của ứng dụng**:
  - **Chế độ cài đặt chuẩn:** `%LOCALAPPDATA%\ShieldDM\.shielddm\` (đặt thuộc tính `Hidden` trên Windows).
  - **Chế độ Portable:** Thư mục ẩn `.shielddm\` nằm ngay cạnh `ShieldDM.exe` (tự set `FileAttributes.Hidden`).
- **Tách bạch phần đăng ký hệ thống:** Chỉ ghi Registry (`HKCU\Software\Google\Chrome\NativeMessagingHosts\...` hoặc `Run` khi bật khởi động cùng Windows) khi người dùng chủ động bật tích hợp trình duyệt/khởi động.

---

## 8. Ma trận Fallback bắt buộc cho mọi tính năng

Nguyên tắc thiết kế của **ShieldDM**: *Không tính năng nào được phép treo hoặc làm hỏng luồng tải chính khi gặp môi trường không lý tưởng — mọi tính năng đều phải có đường lùi (Fallback).*

| Tính năng chính | Điều kiện lỗi / Không hỗ trợ | Cơ chế Fallback |
| :--- | :--- | :--- |
| **Dynamic Segmentation (8–32 luồng)** | Server không hỗ trợ `Accept-Ranges: bytes` hoặc thiếu `Content-Length` | Tự động chuyển về **tải 1 luồng tuần tự (Single-Stream)**, không báo lỗi. |
| **Pre-allocation + Random Access Write** | `Transfer-Encoding: chunked` (không rõ size) hoặc FS không hỗ trợ | Ghi nối tiếp vào file tạm `.part` rồi đổi tên khi hoàn tất. |
| **Quét AV (`AMSI` / `MpCmdRun.exe`)** | Tắt Defender, cài AV khác khóa CLI, hoặc file quá lớn cho RAM AMSI | Fallback theo chuỗi: `AMSI` → `MpCmdRun.exe` → **Gắn trực tiếp `Zone.Identifier` (`ZoneId=3`) qua NTFS ADS** và báo *"Đã gắn MotW — Chờ Real-time AV"*. |
| **VirusTotal Hash Check** | Không có API key, mất mạng hoặc hết quota | Bỏ qua bước cloud check, giữ nguyên kết quả quét AV cục bộ. |
| **Multi-Source / Mirror** | Một mirror trả 403/404/timeout | Dồn các mảnh còn lại sang mirror còn sống; nếu chỉ còn 1 URL thì chạy như tải đơn nguồn. |
| **Auto-Unpack sau quét AV** | File nén đặt mật khẩu, thiếu dung lượng hoặc file lỗi | Dừng giải nén, giữ nguyên file gốc và hiển thị lý do cụ thể trên UI. |
| **Bắt Video (`yt-dlp` / `ffmpeg`)** | `yt-dlp` bị chặn 403 hoặc site player tùy biến | Fallback 3 tầng: `yt-dlp` → **Media Sniffer (`.m3u8`/`.mpd`)** → **MSE Hook + fMP4 Muxer** → **Fast Buffer / Record (`MediaRecorder`)**. |
| **Native Messaging (Extension ↔ App)** | App chưa mở hoặc chưa đăng ký Native Host | Cảnh báo nhẹ trên popup, giữ link ở trình duyệt; với `blob:` fallback sang `downloads.download` / `<a download>`. |
| **Thư mục ẩn `.shielddm\` (Portable)** | Chạy từ thư mục/USB chỉ đọc (Read-Only) | Tự động fallback đường dẫn dữ liệu sang `%LOCALAPPDATA%\ShieldDM\.shielddm\`. |
| **JSON-RPC / Remote WebUI** | Port cấu hình bị tiến trình khác chiếm | Tự động bind port trống kế tiếp hoặc tắt RPC an toàn, không ảnh hưởng app chính. |

---

## 9. Kỹ thuật chuyên sâu & Bảo mật vận hành (Production Hardening)

Để ứng dụng chạy ổn định ở mức sản phẩm thực tế và an toàn trước các tệp/server độc hại:

1. **Sanitize tên tệp & `Content-Disposition` (RFC 5987):**
   - Giải mã chuẩn `filename*=UTF-8''...`, lọc bỏ `..\` (Path Traversal), ký tự cấm trên Windows (`<>:"/\|?*`), tên thiết bị đặc biệt (`CON`, `NUL`, `PRN`, `AUX`), và đặc biệt loại bỏ ký tự đảo chiều **Unicode RLO (`U+202E`)** dùng để giả mạo đuôi `.exe` thành `.pdf`/`.jpg`.
2. **Xác thực `If-Range` / `ETag` khi Resume:**
   - Luôn đối chiếu `ETag` và `Last-Modified` trước khi tải tiếp. Nếu tệp trên server đã thay đổi, cảnh báo người dùng hoặc tải lại từ đầu thay vì ghép đè gây hỏng tệp.
3. **Chống Zip Slip & Zip Bomb khi Auto-Unpack:**
   - Kiểm tra mọi đường dẫn entry trong file nén phải nằm gọn trong thư mục đích (chặn `../../`); giới hạn tổng dung lượng giải nén dự kiến so với dung lượng trống ổ đĩa để tránh treo máy.
4. **Single Instance & IPC qua Named Mutex + Named Pipe:**
   - Khi mở nhiều link từ trình duyệt hoặc double-click file `.torrent` từ Explorer, đẩy thẳng dữ liệu về 1 cửa sổ duy nhất đang chạy thay vì bật nhiều tiến trình trùng lặp.
5. **Quản lý Power & Dung lượng đĩa (`SetThreadExecutionState`):**
   - Giữ Windows không tự Sleep trong khi có tệp đang tải (`ES_CONTINUOUS | ES_SYSTEM_REQUIRED`) và nhả cờ ngay khi hoàn tất (hỗ trợ tùy chọn tự tắt máy/sleep sau khi xong).
   - Kiểm tra dung lượng trống thực tế trước khi Pre-allocate để tránh tràn ổ đĩa.
6. **Crash Recovery & Flush định kỳ:**
   - Ghi trạng thái offset các mảnh vào SQLite theo chu kỳ ngắn (hoặc trước khi `Dispose`) và giữ bản sao metadata dự phòng để mất điện đột ngột vẫn resume chính xác.
7. **Tối ưu Log & Dọn dẹp trong `.shielddm\`:**
   - Áp dụng **Log Rotation** (giới hạn kích thước/số ngày lưu log quét AV và lỗi mạng) để thư mục ẩn `.shielddm\` không phình to theo thời gian.
8. **Minh bạch với Windows SmartScreen:**
   - Đóng gói chuẩn .NET (không dùng UPX/packer hay obfuscator đáng ngờ), khai báo đầy đủ `AssemblyInfo` + `app.manifest`, và công bố `SHA-256` cho từng bản phát hành.



---

## 10. Lộ trình & Trạng thái Triển khai Thực tế

| Hạng mục | Trạng thái | Thành phần chính |
| :--- | :--- | :--- |
| **Giao diện IDM Classic + Security Column** | ✅ Hoàn thành | Avalonia UI, Dark/Light theme, `English / Tiếng Việt`, `Ctrl+A`, Confirm Delete đồng bộ ổ đĩa, Live Speed Graph + Segment Map, System Tray, Floating Drop Basket, Drag & Drop trực tiếp lên `MainWindow`, Desktop Toast. |
| **Lõi HTTP đa luồng & Mirror** | ✅ Hoàn thành | `HttpDownloadEngine` (Work-Stealing, `RandomAccess.WriteAsync`, `BandwidthLimiter`, `Proxy / SOCKS5`, `ValidateMirrorsAsync`, `Refresh Download Address`, `MetalinkService`). |
| **Torrent & Magnet** | ✅ Hoàn thành | `TorrentDownloadEngine` (`MonoTorrent`: hỗ trợ `magnet:?`, file `.torrent` cục bộ & HTTP `.torrent`). |
| **Video, Playlist & HLS** | ✅ Hoàn thành | `YtDlpEngine` (oEmbed title, Quality/Audio/Subtitles picker, `PlaylistWindow` tạo thư mục riêng), `YtDlpUpdaterService` (tự cài & `-U` ngầm), `HlsDownloadEngine` (`.m3u8` 8 luồng + `ffmpeg`). |
| **Lá chắn AV & Giải nén an toàn** | ✅ Hoàn thành | `UrlReputationService` (URLhaus + VT URL 0-byte), `AvScannerService` (MotW `ZoneId=3`, Authenticode `WinVerifyTrust`, AMSI Chunked 16MB, Defender CLI fallback, VT Hash), `ArchiveShieldService` (`SharpCompress` giải nén tạm + quét file nén có mật khẩu), `QuarantineWindow`, `AutoUnpackService` (Zip Slip / Zip Bomb). |
| **Extension MV3 & Native Host** | ✅ Hoàn thành | `ShieldDM.NativeHost` + Extension (Chromium + Firefox `onCreated`, Quality Dropdown, `mse-hook.js` `appendBuffer`, `MediaRecorder` Record/Stop, Recent Password Hints). |
| **Tiện ích & Vận hành** | ✅ Hoàn thành | `RemoteWebUiService` (LAN/Mobile + Token), `SiteGrabberWindow` (Online/Offline check), `BatchRenameService`, `BackupService` (Export/Import JSON), `StartupService` (HKCU Run + Startup folder fallback + `--minimized`), `LogMaintenanceService`, `PowerManagementService` (chống Sleep + Auto-Sleep), `NetworkMeteredService` (`PauseWhenMetered`), `AppPathsService` (`.portable` + Read-Only USB fallback), Missing File Indicator + `Re-download`, Release `dist\ShieldDM\` + `CHECKSUMS.sha256.txt`, `ShieldDM-Setup.iss` (Inno Setup 6). |
