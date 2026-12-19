# Kiến trúc tốc độ cao của IDM & Các lỗ hổng bảo mật

## 1. Tại sao IDM nhanh và mượt?

Tốc độ của IDM đến từ việc tối ưu đồng thời cả **tầng mạng**, **tầng ổ cứng** và **tích hợp trình duyệt**.

### 1.1. Tải đa luồng & Chia mảnh động (Dynamic Segmentation / Work Stealing)
- **Kiểm tra khả năng chia mảnh:** Gửi HTTP `HEAD` (hoặc `GET` với header `Range: bytes=0-0`) để kiểm tra xem server có trả về `Accept-Ranges: bytes` và `Content-Length` hay không.
- **Chia mảnh động:** Thay vì chia cố định 8 hoặc 16 phần từ đầu rồi để các luồng xong sớm ngồi chờ luồng chậm nhất ở mức 99%, IDM theo dõi tiến độ từng luồng. Khi một luồng hoàn thành phần của mình, nó sẽ **cắt đôi phần còn lại của luồng đang chậm nhất** để nhảy vào tải phụ. Điều này giúp tận dụng tối đa băng thông đến giây cuối cùng.

### 1.2. Ghi đĩa trực tiếp theo Offset (Zero-Merge Disk I/O)
- **Cấp phát trước (Pre-allocation):** Ngay khi biết `Content-Length`, tạo sẵn file đích với kích thước tương ứng (hoặc dùng sparse file trên NTFS).
- **Random Access Write:** Mỗi luồng mạng chỉ việc `seek` đến đúng vị trí offset của mảnh mình đang tải và ghi thẳng vào file đích, thay vì tạo 16 file tạm (`.part1`, `.part2`...) rồi cuối cùng mới copy ghép lại.
- **RAM Buffering:** Gom dữ liệu nhận từ socket vào bộ đệm RAM (ví dụ 512 KB – 2 MB mỗi luồng) trước khi flush xuống đĩa để giảm số lần syscall ghi I/O và hạn chế phân mảnh ổ cứng.

### 1.3. Tối ưu kết nối mạng
- Sử dụng **HTTP Keep-Alive / Connection Pooling** để giảm chi phí bắt tay TCP + TLS (handshake).
- Tận dụng **Async I/O** (trên Windows là IOCP) để quản lý hàng chục luồng tải nhẹ nhàng mà không tốn chi phí chuyển ngữ cảnh (context switch) của OS thread.
- Linh hoạt giữa HTTP/1.1 (nhiều kết nối TCP độc lập giúp vượt giới hạn băng thông *trên từng kết nối* của một số server) và HTTP/2.

### 1.4. Tích hợp trình duyệt & Bắt phiên làm việc (Session Sniffing)
- Browser Extension chặn sự kiện tải xuống và gửi sang ứng dụng desktop không chỉ URL mà kèm toàn bộ header quan trọng: `Cookie`, `User-Agent`, `Referer`, `Authorization`.
- Giao tiếp qua **Native Messaging** hoặc local endpoint có xác thực.

### 1.5. Khả năng phục hồi (Resilience & Resume)
- Lưu liên tục metadata tiến độ từng mảnh, `ETag` và `Last-Modified` để tiếp tục tải chính xác khi rớt mạng hoặc khởi động lại máy.
- Hỗ trợ cơ chế **Refresh Download Address** khi link tải có token hết hạn nhưng vẫn giữ nguyên phần dữ liệu đã tải.

---

## 2. Nhược điểm bảo mật của IDM và các trình tải truyền thống

Mặc dù rất nhanh, IDM và đa số trình tải truyền thống tồn tại các điểm yếu bảo mật khi đặt cạnh trình duyệt hiện đại (Chrome, Edge, Firefox):

| Tiêu chí | Trình duyệt hiện đại (Chrome / Edge) | IDM (mặc định) |
| :--- | :--- | :--- |
| **Kiểm tra URL/Hash đám mây** | Có (Google Safe Browsing / Microsoft SmartScreen) chặn ngay từ trước/trong khi tải | Không có sẵn |
| **Quét chủ động sau khi tải** | Tự động kích hoạt kiểm tra qua Windows Attachment Execution Services | Để trống mặc định (phụ thuộc Real-time AV của OS) |
| **Gắn nhãn Mark of the Web (`Zone.Identifier`)** | Luôn gắn chặt chẽ để Windows cảnh báo khi mở file tải từ Internet | Không đồng nhất bằng trình duyệt |
| **Phản hồi trạng thái an toàn trên UI** | Cảnh báo đỏ, chặn mở file nguy hiểm ngay tại thanh tải xuống | Không hiển thị trạng thái đã quét hay sạch/độc |

> **Ghi chú:** IDM thực tế có mục **Options → Downloads → Virus checking** cho phép trỏ tới CLI của phần mềm diệt virus (ví dụ `MpCmdRun.exe` của Windows Defender), nhưng mặc định không cấu hình sẵn nên đa số người dùng không sử dụng.
