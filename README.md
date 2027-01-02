# Nghiên cứu IDM & Trình tải mã nguồn mở (Download Manager Research)

Thư mục này tổng hợp các tài liệu kỹ thuật về kiến trúc của **Internet Download Manager (IDM)**, so sánh các **trình tải mã nguồn mở** tiêu biểu, và bản thiết kế đề xuất để tự xây dựng một trình tải tốc độ cao trên Windows có tích hợp **quét mã độc chủ động** sau khi tải.

## Mục lục tài liệu

1. **[01-idm-architecture-and-security-gaps.md](./01-idm-architecture-and-security-gaps.md)**
   - Cơ chế giúp IDM đạt tốc độ tối đa (Dynamic Segmentation, Random Access Disk I/O, Browser Sniffing, Resume).
   - Các điểm yếu bảo mật thực tế của IDM so với trình duyệt hiện đại.
2. **[02-opensource-download-managers.md](./02-opensource-download-managers.md)**
   - Tổng hợp và so sánh các trình tải mã nguồn mở phổ biến (`aria2`, `AB Download Manager`, `Motrix`, `Persepolis`, `wget2`, `yt-dlp`).
   - Kiến trúc, ngôn ngữ phát triển và bài học thiết kế.
3. **[03-windows-av-integration.md](./03-windows-av-integration.md)**
   - Các phương pháp tích hợp quét virus trên Windows sau khi tải (`MpCmdRun.exe`, `AMSI`, `IAttachmentExecute` / Mark of the Web).
   - Chiến lược lọc file rủi ro cao và kiểm tra hash qua VirusTotal API.
4. **[04-design-blueprint.md](./04-design-blueprint.md)**
   - Bản thiết kế tổng thể (Architecture Blueprint) cho một trình tải thế hệ mới trên Windows.
   - Gợi ý Tech Stack (C# .NET 8/9 hoặc Rust) và pipeline xử lý từ bắt link đến quét an toàn.
5. **[05-avldm-case-study.md](./05-avldm-case-study.md)**
   - Case Study phân tích kiến trúc đóng gói và Browser Extension (MSE Hook, fMP4 Muxer, Native Messaging) của AVLDownloadMaster.
6. **[06-shielddm-full-spec.md](./06-shielddm-full-spec.md)**
   - Tài liệu đặc tả đầy đủ cho **ShieldDM**: giao diện IDM Classic, lõi HTTP/Torrent, lá chắn hậu kiểm AV, Extension bắt link/video, các tính năng mở rộng từ mã nguồn mở, lưu trữ trong thư mục ẩn `.shielddm\`, ma trận Fallback bắt buộc, và kỹ thuật Production Hardening.

## Tải về & Tích hợp trình duyệt (ShieldDM)

- **Ứng dụng Windows (Installer / Portable)**: [GitHub Releases](https://github.com/ThanhNguyenVN93/ShieldDM/releases/latest)
- **Extension chính thức**:
  - [Chrome Web Store](https://chromewebstore.google.com/detail/bdcbgblmpfhcainimbfbplckjbohgjem)
  - [Microsoft Edge Add-ons](https://microsoftedge.microsoft.com/addons/detail/oiahbiipeggjdjioknnmnoogfclhniii)
