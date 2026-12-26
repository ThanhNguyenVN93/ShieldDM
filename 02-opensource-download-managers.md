# Tổng hợp các trình tải mã nguồn mở (Open-Source Download Managers)

Dưới đây là các dự án mã nguồn mở tiêu biểu liên quan đến tăng tốc tải xuống, quản lý hàng đợi và bắt link đa nền tảng.

---

## 1. aria2 (`aria2/aria2`)
- **Ngôn ngữ:** C++
- **Vai trò:** Công cụ tải dòng lệnh (CLI) & daemon RPC nhẹ, mạnh mẽ nhất trong thế giới mã nguồn mở.
- **Đặc điểm kỹ thuật:**
  - Hỗ trợ HTTP/HTTPS, FTP, SFTP, BitTorrent, Metalink.
  - Hỗ trợ tải đa kết nối (`-x`, `-s`), tiếp tục tải dở (`-c`), cấp phát trước dung lượng (`--file-allocation=falloc/trunc`).
  - Cung cấp **JSON-RPC / XML-RPC API** để các ứng dụng GUI khác điều khiển ở tầng backend.
- **Điểm hạn chế so với IDM:**
  - Chỉ chia mảnh cố định (static segmentation), không có cơ chế chia mảnh động (work stealing) mạnh như IDM.
  - Không có sẵn Browser Extension chính chủ hoàn chỉnh cho việc bắt video/link phức tạp và không tự tích hợp quét AV sau khi tải (chỉ có hook `--on-download-complete` để tự gọi script ngoài).

## 2. AB Download Manager (`amir1376/ab-download-manager`)
- **Ngôn ngữ:** Kotlin (Compose Multiplatform / JVM)
- **Vai trò:** Ứng dụng desktop mã nguồn mở hướng tới thay thế trực tiếp IDM trên Windows và Linux.
- **Đặc điểm kỹ thuật:**
  - Tự viết engine tải đa luồng, hỗ trợ chia mảnh động, hàng đợi tải xuống, giới hạn băng thông và lên lịch tải.
  - Có Browser Extension đi kèm cho Chrome/Firefox để bắt link và truyền header/cookie.
  - Giao diện hiện đại (Dark/Light mode).
- **Bài học rút ra:** Chứng minh hoàn toàn có thể xây dựng một trình tải đa nền tảng thay thế IDM mà không cần phụ thuộc `aria2`, miễn là kiểm soát tốt HTTP range và disk I/O.

## 3. Motrix (`agalwood/Motrix`)
- **Ngôn ngữ:** TypeScript / Electron (UI) + `aria2` (Core Engine)
- **Đặc điểm kỹ thuật:**
  - Giao diện đẹp, dễ dùng, hỗ trợ cả HTTP lẫn Torrent.
  - Dùng `aria2c` chạy ngầm và giao tiếp qua RPC.
- **Điểm hạn chế:**
  - Phụ thuộc hoàn toàn vào giới hạn của `aria2` (không có dynamic segmentation).
  - Tiêu tốn RAM nhiều hơn app native vì chạy trên Electron.

## 4. Persepolis Download Manager (`persepolisdm/persepolis`)
- **Ngôn ngữ:** Python (PySide/Qt) + `aria2` (Core Engine)
- **Đặc điểm kỹ thuật:**
  - Là một GUI wrapper rất lâu đời cho `aria2`, bổ sung quản lý hàng đợi, lên lịch, và tích hợp trình duyệt.
  - Dễ đọc code để học cách bọc `aria2` và quản lý tiến trình con (subprocess).

## 5. wget2 (`rockdaboot/wget2`) & curl (`curl/curl`)
- **Ngôn ngữ:** C (`libwget`, `libcurl`)
- **Đặc điểm kỹ thuật:**
  - `wget2` hỗ trợ tải đa luồng HTTP/2, nén dữ liệu, mirror website cực nhanh.
  - `libcurl` (đặc biệt là `curl_multi` interface) là thư viện mạng chuẩn công nghiệp, cực kỳ ổn định nếu muốn viết engine tải bằng C/C++ hoặc Rust FFI.

## 6. yt-dlp (`yt-dlp/yt-dlp`)
- **Ngôn ngữ:** Python
- **Vai trò:** Chuyên trị tải video/audio và luồng stream (HLS `.m3u8`, DASH `.mpd`) từ hàng nghìn nền tảng web.
- **Bài học rút ra:** Nếu muốn bắt và tải video stream như IDM (ghép segment video + audio bằng `ffmpeg`), tham khảo cách `yt-dlp` parse manifest và xử lý DRM/signature là cực kỳ giá trị.

## 7. Xtreme Download Manager (`subhra74/xdm`)
- **Ngôn ngữ:** Kotlin / Java (`xdm-core`, `xdm-capture`, `xdm-manager`, `xdm-app` dùng Swing + FlatLaf; từng thử nghiệm C#/.NET ở XDM 8).
- **Đặc điểm kỹ thuật:**
  - Tách module sạch sẽ không phụ thuộc UI, hỗ trợ chế độ chạy dòng lệnh không giao diện (`--headless`).
  - Ghi trực tiếp theo offset (Direct Stream Writing), hỗ trợ HLS/DASH muxing qua `ffmpeg` + bọc `yt-dlp`.
  - Hỗ trợ **Refresh Expired Link** (cứu file tải dở khi URL hết hạn), Scheduler + tắt/ngủ máy sau queue, Speed Limiter, và Proxy/Authentication.
- **Điểm cần rút kinh nghiệm:**
  - Cần parse chuẩn RFC 5987 `Content-Disposition` sau chuỗi redirect để tránh lỗi tên file; cẩn thận lỗi MV3 Service Worker `contextMenus` (`duplicate id`) và state trong RAM bị mất khi SW ngủ; ưu tiên Native Messaging thay cho cổng HTTP `127.0.0.1` không xác thực.

## 8. Cyberdrop-DL (`Cyberdrop-DL/cyberdrop-dl`)
- **Ngôn ngữ:** Python (async/`aiohttp`, tối thiểu Python 3.12), license GPL-3.0.
- **Vai trò:** Bulk downloader chuyên bắt link/album từ hàng chục file-host (bunkr, cyberdrop, gofile, mega, pixeldrain, reddit, twitter...), không phải trình tải đa năng kiểu IDM.
- **Kiến trúc crawler-per-site:** mỗi site là 1 class trong `crawlers/`, kế thừa `Crawler(ABC)`. `__init_subclass__` tự đăng ký class vào `Registry` ngay khi định nghĩa (không cần sửa file trung tâm khi thêm site mới), và assert bắt buộc khai báo `PRIMARY_URL`, `DOMAIN`, `SUPPORTED_DOMAINS` để fail sớm nếu thiếu cấu hình. Mỗi crawler tự khai báo `rate_limit` riêng qua decorator `@HTTPConfig`.
- **Resume bằng HTTP Range thật sự:** file tạm `.part`; nếu tồn tại và có size > 0 thì gửi `Range: bytes=<size>-`, mở file ở chế độ append; nhận `206` thì cộng dồn size, nhận `416` thì xoá `.part` trừ khi `Content-Range: bytes */<n>` báo file đã đủ; bất kỳ response nào không phải `206` khi đang resume → xoá `.part` và tải lại từ đầu.
- **Phát hiện tải "đứng hình"**: nếu tốc độ dưới ngưỡng `slow_speed` liên tục quá 10 giây, hoặc file `.part` không tăng dung lượng giữa 2 lần retry, thì chủ động huỷ và coi là lỗi cần retry — không chờ timeout TCP bị động.
- **Phân loại lỗi rõ ràng để quyết định retry:** `TimeoutError`, `ConnectionResetError`, `ClientError`... map thành lỗi có cờ `retry=True`; các lỗi khác (sai Content-Type, response lỗi vĩnh viễn) raise thẳng không retry. Giới hạn số lần thử theo từng file (mặc định 2).
- **3 lớp giới hạn đồng thời:** lock riêng theo host (tuỳ chọn) → semaphore theo domain (`concurrency_per_domain`, mặc định 5) → semaphore toàn cục (`downloads.concurrency`, mặc định 15); tách biệt với semaphore giới hạn số tác vụ *scrape* (tìm link) để một site bị chặn không làm nghẽn toàn bộ hàng đợi.
- **Dedupe sau khi tải:** hash `xxh128` (nhanh) + tuỳ chọn `md5`/`sha256`, cache theo `(path, size)` trong SQLite để không hash lại file không đổi; dedupe chỉ chạy một lần ở cuối phiên (không realtime), so khớp theo `(hash, size)` và xoá bản trùng vào thùng rác (`send2trash`). **Điểm yếu đã xác nhận:** chọn "bản gốc" không có `ORDER BY` → không xác định (non-deterministic).
- **Kiểm tra sau tải:** xác minh `Content-Type` của response để chặn trường hợp site trả trang HTML lỗi nhưng mã 200 OK (tưởng nhầm là file nhị phân); có danh sách "placeholder file" theo size đã biết (file thông báo đã xoá/bảo trì) để tự động phát hiện và loại bỏ.
- **Tự dừng khi đĩa gần đầy** (`min_free_space`, mặc định 5GiB) và theo dõi dung lượng trống trước mỗi chunk ghi.
- **Không có bất kỳ cơ chế quét virus/malware nào** — xác nhận qua toàn bộ codebase và `SECURITY.md` (chỉ là chính sách báo lỗ hổng chuẩn). Đây là khoảng trống mà ShieldDM đang nhắm tới lấp.
- **Bài học rút ra:** Logic resume/retry/stall-detection của Cyberdrop-DL rõ ràng và dễ audit, phù hợp áp dụng trực tiếp vào core của ShieldDM (xem phần triển khai trong `src/ShieldDM`). Không có gì để học ở mảng bảo mật hậu tải — đây chính là lợi thế cạnh tranh của ShieldDM.

---

## Bảng so sánh nhanh

| Dự án | Ngôn ngữ | Engine tải | Dynamic Segmentation | Quét AV tích hợp |
| :--- | :--- | :--- | :--- | :--- |
| **aria2** | C++ | Tự viết | Không (chia tĩnh) | Không (chỉ có script hook) |
| **AB Download Manager** | Kotlin | Tự viết | Có | Không |
| **XDM (`subhra74/xdm`)** | Kotlin / Java | Tự viết + `yt-dlp` | Có | Không |
| **Motrix** | TS (Electron) | `aria2` | Không | Không |
| **Persepolis** | Python (Qt) | `aria2` | Không | Không |
| **wget2** | C | Tự viết (`libwget`) | Không | Không |
| **Cyberdrop-DL** | Python (async) | Tự viết (`aiohttp`) | Không (nhưng resume Range + stall-detect tốt) | Không |

**Nhận xét chung:** Hầu hết các trình tải mã nguồn mở hiện nay đều tập trung vào **tốc độ tải** hoặc **giao diện**, nhưng **bỏ trống khâu hậu kiểm bảo mật (Post-Download Security Pipeline)** như gọi AV hệ thống, gắn chuẩn Mark of the Web hay kiểm tra hash đám mây. Đây chính là khoảng trống rất tốt để cải tiến.
