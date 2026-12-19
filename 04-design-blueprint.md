# Bản thiết kế đề xuất: Trình tải tốc độ cao & An toàn trên Windows

Tài liệu này phác thảo kiến trúc cho một trình tải thay thế IDM trên Windows, kết hợp **tốc độ tải đa luồng động** với **quy trình kiểm tra an toàn tự động sau khi tải**.

---

## 1. Luồng xử lý tổng thể (End-to-End Pipeline)

```text
[Browser Extension]
   │  Bắt URL + Cookie + User-Agent + Referer
   ▼ (Native Messaging / Local WebSocket có Token)
[Desktop App - Download Coordinator]
   │  1. Gửi HEAD / Range 0-0 lấy Content-Length, Accept-Ranges, ETag
   │  2. Pre-allocate file đích trên ổ cứng
   ▼
[Dynamic Segmentation Engine (8–16+ luồng Async)]
   │  - Chia mảnh động (Work Stealing khi có luồng xong sớm)
   │  - RAM Buffer (512KB–2MB/luồng) ──► Random Access Write theo Offset
   │  - Lưu tiến độ liên tục vào SQLite để hỗ trợ Resume
   ▼ (Khi đạt 100% và flush xong buffer)
[Post-Download Security Pipeline]
   │  1. Gọi IAttachmentExecute::Save() -> Gắn Mark of the Web + kích hoạt AV/SmartScreen
   │  2. (Tùy chọn) Chạy MpCmdRun.exe hoặc AMSI để lấy kết quả tường minh lên UI
   │  3. (Tùy chọn) Tính SHA-256 kiểm tra VirusTotal API cho file thực thi
   ▼
[UI Status Badge]
   ├── Clean  -> Cho phép mở file / mở thư mục
   └── Threat -> Cảnh báo đỏ, chặn nút mở, đề xuất xóa/cách ly ngay
```

---

## 2. Lựa chọn Tech Stack gợi ý

### Phương án 1: C# / .NET 8 hoặc .NET 9 (Khuyên dùng cho Windows)
- **Mạng:** `HttpClient` với `SocketsHttpHandler` (hỗ trợ tốt HTTP/1.1, HTTP/2, connection pooling, async stream).
- **Ghi đĩa:** `RandomAccess.WriteAsync` (hiệu năng cao, thread-safe khi nhiều task cùng ghi vào các offset khác nhau trên cùng một `SafeFileHandle`).
- **Điều phối luồng:** `System.Threading.Channels` + `Task` async/await.
- **Tích hợp Windows AV:** Gọi P/Invoke hoặc COM Interop cho `IAttachmentExecute` và `amsi.dll` cực kỳ thuận tiện.
- **Giao diện (UI):** WPF / WinUI 3 / Avalonia.

### Phương án 2: Rust (Hiệu năng tối đa, ít RAM nhất)
- **Mạng:** `tokio` + `reqwest` hoặc `hyper`.
- **Ghi đĩa:** `tokio::fs` hoặc `std::os::windows::fs::FileExt::seek_write` trên `spawn_blocking`.
- **Tích hợp Windows:** Crate `windows` chính chủ từ Microsoft để gọi `IAttachmentExecute` và `AmsiScanBuffer`.
- **Giao diện (UI):** Tauri (WebView2 nhẹ hơn Electron rất nhiều) hoặc `egui` / `iced`.

---

## 3. Danh sách tính năng theo giai đoạn (Roadmap)

### Giai đoạn 1 — Core Engine (MVP)
- [ ] Tải đơn luồng & đa luồng qua HTTP `Range`.
- [ ] Pre-allocation + Random Access Write trực tiếp theo offset.
- [ ] Lưu metadata (URL, offset từng mảnh, `ETag`) xuống SQLite/JSON để Pause/Resume.
- [ ] Cơ chế retry tự động khi rớt mạng.

### Giai đoạn 2 — Tốc độ & Bảo mật (Điểm khác biệt cốt lõi)
- [ ] Thuật toán chia mảnh động (Work Stealing) chống nghẽn ở 99%.
- [ ] Post-download Security Pipeline: gắn `Zone.Identifier` qua `IAttachmentExecute` + quét AV và hiển thị badge trạng thái (`Scanning`, `Clean`, `Blocked`) trên UI.
- [ ] Bộ lọc thông minh theo đuôi file nguy hiểm + tùy chọn check `SHA-256` qua VirusTotal.

### Giai đoạn 3 — Tích hợp hệ sinh thái
- [ ] Browser Extension (Manifest V3) bắt link tải và truyền `Cookie`, `Referer`, `User-Agent` qua Native Messaging.
- [ ] Tính năng cập nhật URL mới (Refresh Link) giữ nguyên dữ liệu đã tải.
- [ ] Giới hạn băng thông, lên lịch tải và phân loại thư mục tự động (Programs, Video, Documents, Compressed).
