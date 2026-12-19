# Tích hợp quét Antivirus (AV) trên Windows sau khi tải

Thay vì tự xây dựng bộ máy quét virus (vốn nặng nề và dễ lỗi thời), một trình tải hiện đại trên Windows nên **ủy quyền việc quét cho hệ thống bảo mật sẵn có trên máy**, đồng thời hiển thị kết quả rõ ràng cho người dùng.

---

## 1. Ba phương pháp gọi AV trên Windows

### Phương pháp A: Gọi CLI trực tiếp (Đơn giản, dễ triển khai)
Phù hợp cho giai đoạn MVP hoặc khi muốn đọc log/exit code trực tiếp từ Windows Defender.

- **Công cụ:** `MpCmdRun.exe` (thường nằm tại `C:\Program Files\Windows Defender\MpCmdRun.exe`).
- **Lệnh quét một file cụ thể:**
  ```powershell
  "C:\Program Files\Windows Defender\MpCmdRun.exe" -Scan -ScanType 3 -File "D:\Downloads\setup.exe"
  ```
- **Ưu điểm:** Dễ gọi từ mọi ngôn ngữ, dễ bắt trạng thái *Đang quét / Sạch / Phát hiện mối đe dọa* để cập nhật lên UI.
- **Nhược điểm:** Nếu người dùng cài AV hãng thứ 3 (Kaspersky, ESET, Bitdefender...), Windows Defender thường bị vô hiệu hóa; mỗi hãng AV lại có đường dẫn CLI và tham số riêng.

---

### Phương pháp B: Windows AMSI (`amsi.dll` - Antimalware Scan Interface)
Đây là giao diện chuẩn của Microsoft cho phép ứng dụng gửi dữ liệu tới **bất kỳ phần mềm AV nào đang đăng ký làm nhà cung cấp AMSI** trên máy.

- **API chính:** `AmsiInitialize` → `AmsiOpenSession` → `AmsiScanBuffer` → `AmsiCloseSession` → `AmsiUninitialize`.
- **Ưu điểm:** Độc lập với hãng AV (Defender, Kaspersky, ESET... đều hỗ trợ chuẩn này).
- **Nhược điểm:** Yêu cầu truyền buffer dữ liệu nằm trong RAM. Với file dung lượng rất lớn (vài GB đến hàng chục GB), không nên đọc toàn bộ file vào RAM để quét qua AMSI.

---

### Phương pháp C: `IAttachmentExecute` COM API (Chuẩn của Chrome / Edge)
Đây là cơ chế chính thống nhất của Windows dành cho các ứng dụng tải file từ Internet.

- **Cách hoạt động:** Sau khi file tải xong, ứng dụng khởi tạo COM object `CLSID_AttachmentServices` (`IAttachmentExecute`), gán nguồn tải (`SetSource` với URL gốc), đường dẫn file (`SetLocalPath`), rồi gọi `Save()`.
- **Tác dụng kép:**
  1. Tự động gắn Alternate Data Stream **`Zone.Identifier`** (Mark of the Web - `ZoneId=3`) để Windows biết file đến từ Internet.
  2. Tự động kích hoạt **Windows SmartScreen** và trình diệt virus đang hoạt động trên hệ thống kiểm tra file theo chuẩn bảo mật của Windows.

---

## 2. Chiến lược tối ưu hiệu năng & trải nghiệm

Để việc quét AV không làm chậm máy khi tải file lớn:

1. **Phân loại theo đuôi file (Risk-based Filtering):**
   - **Quét bắt buộc / ưu tiên cao:** Các file thực thi, script, tài liệu có macro và file nén:
     `.exe`, `.msi`, `.bat`, `.cmd`, `.ps1`, `.vbs`, `.js`, `.dll`, `.scr`, `.iso`, `.zip`, `.rar`, `.7z`, `.pdf`, `.docm`, `.xlsm`.
   - **Quét nhẹ hoặc chỉ gắn MotW:** File media dung lượng lớn (`.mp4`, `.mkv`, `.flac`, `.jpg`, `.png`...) để tránh nghẽn I/O ổ cứng.
2. **Xử lý bất đồng bộ (Async Post-Download Pipeline):**
   - Tách bước quét ra khỏi luồng tải chính. Khi tải xong 100%, chuyển trạng thái item trên UI sang `Scanning...` (tránh cho người dùng bấm `Open` ngay lập tức trước khi quét xong).
3. **Kiểm tra Hash qua VirusTotal API (Tùy chọn nâng cao):**
   - Tính `SHA-256` của file (đặc biệt với các file thực thi nhỏ dưới 100 MB) và truy vấn API của VirusTotal (`/api/v3/files/{id}`).
   - Không cần upload file, chỉ gửi mã hash để phát hiện các mã độc mới mà AV trên máy có thể chưa cập nhật chữ ký.
4. **Xử lý file nén đặt mật khẩu:**
   - AV trên máy không thể đọc nội dung bên trong `.zip`/`.rar` có mật khẩu. Cần hiển thị trạng thái trung thực trên UI (ví dụ: *"Đã quét vỏ file — File nén có mật khẩu, hãy quét lại sau khi giải nén"*).
