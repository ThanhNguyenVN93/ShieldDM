# Case Study: Phân tích kiến trúc AVLDownloadMaster (`1.0.0.56-win-x64`)

Tài liệu này ghi nhận những kỹ thuật thực chiến rút ra từ việc phân tích cấu trúc đóng gói và bộ Browser Extension của **AVLDownloadMaster**.

---

## 1. Tech Stack đóng gói phía Desktop
- **Nền tảng:** **C# / .NET + Avalonia UI** (publish dạng single-file self-contained gồm `AVLDownloadMaster.exe` ~32.2 MB, `av_libglesv2.dll`, `libHarfBuzzSharp.dll`, `libSkiaSharp.dll`).
- **Lợi thế:** Nhẹ và khởi động nhanh hơn Electron rất nhiều, dễ gọi thẳng các Windows API (`IAttachmentExecute`, `amsi.dll`, `MpCmdRun.exe`) để quét mã độc sau khi tải.

---

## 2. Cơ chế bắt link tải xuống (Download Capture)
Trong `extension/chromium/background.js`:
- **Chromium vs Firefox:**
  - Trên Chromium dùng `chrome.downloads.onDeterminingFilename` (trả về `true` để trình duyệt chờ quyết định trước khi hiện hộp thoại Save As), sau đó `cancel` + `erase` nếu app desktop nhận tải.
  - Trên Firefox dùng `browser.downloads.onCreated` kết hợp `pause` → kiểm tra → `cancel` / `erase` (hoặc `resume` nếu bỏ qua).
- **Lấy Cookie đa tầng (`cookiesForUrl`):** Tự động lấy cookie cho cả `url`, `referrer`, và **parent domain** (vì nhiều host lưu file ở subdomain như `cdn.example.com` nhưng cookie đăng nhập nằm ở `example.com`).
- **Đồng bộ cấu hình động (`getSettings`):** Mỗi lần bắt link, extension gửi `sendNativeMessage(HOST, { type: "getSettings" })` để lấy danh sách `fileExtensions` mới nhất từ app desktop.
- **Loại trừ thông minh:**
  - Bỏ qua `blob:`, `data:`, `file:`, và các URL `/export/` của trình soạn thảo online (`isOfficeExportStream`) vì link tạo động một lần.
  - Tách riêng luồng Google Drive (`isGoogleDriveFileStream`) để tải bằng HTTP kèm cookie trình duyệt thay vì đẩy nhầm sang `yt-dlp`.
  - Bỏ qua các mảnh stream nhỏ (`.ts`, `.m4s`, `/seg-1`, hoặc `< 512 KB` không phải playlist) khi sniff bằng `webRequest.onHeadersReceived`.

---

## 3. Cơ chế bắt Video nâng cao (`mse-hook.js` & `content.js`)
Đây là phần giá trị nhất cho bài toán tải video trên các web hiện đại:
1. **Hook MediaSource (`mse-hook.js`, chạy ở `world: "MAIN"`, `document_start`):**
   - Hook `MediaSource.prototype.addSourceBuffer` và `SourceBuffer.prototype.appendBuffer` để thu thập các chunk Video & Audio không mã hóa DRM.
   - Không wrap `fetch`/`XHR` của trang web để tránh gây lỗi CSP; thay vào đó dùng `PerformanceObserver` (`type: "resource"`) để quan sát các playlist `.m3u8` / `.mpd` đã tải.
   - **Tích hợp sẵn fMP4 Muxer viết bằng JS thuần:** Tự parse các box MP4 (`ftyp`, `moov`, `trak`, `mvex`, `moof`, `mdat`, `tfdt`, `tfhd`) để ghép track Video fMP4 + track Audio fMP4 thành một file `.mp4` hoàn chỉnh có tiếng ngay trong trình duyệt.
2. **Nút nổi thông minh trên Video (`content.js`):**
   - Dùng **Closed Shadow DOM** (`attachShadow({ mode: "closed" })`) để CSS của trang web không làm hỏng giao diện nút nổi.
   - Xác định vị trí chuột so với bounding rect của `<video>` (kể cả video nằm trong open `shadowRoot`) để hiển thị nút **AVL / Ghi (Record) / Nạp nhanh (Fast Buffer)** ngay cả khi player có lớp phủ trong suốt đè lên.
   - **Record Video:** Dùng `video.captureStream()` + `MediaRecorder` để quay trực tiếp luồng phát.
   - **Fast Buffer:** Tăng `playbackRate = 4.0`, giảm âm lượng còn 5% và dùng thuật toán **Smart Gap Seeker** tự nhảy tới các khoảng chưa buffer trên thanh timeline cho đến khi đạt `>= 95%`, rồi gọi fMP4 Muxer xuất ra file `.mp4`.

---

## 4. Bài học áp dụng cho dự án của bạn
Nếu kết hợp kiến trúc Extension + Avalonia UI này với **Post-Download AV Security Pipeline** (gắn `ZoneId=3` qua `IAttachmentExecute` + quét `Defender/AMSI/VirusTotal`) và **hỗ trợ Torrent**, bạn sẽ có một trình tải toàn diện vượt trội cả về tốc độ, khả năng bắt video lẫn độ an toàn.
