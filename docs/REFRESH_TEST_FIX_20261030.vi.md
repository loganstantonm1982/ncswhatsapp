# NCS Connect — sửa kiểm thử làm mới phiên đăng nhập

Ngày bàn giao: 30/10/2026 (Việt Nam). Phạm vi: bộ kiểm thử nền tảng của bản 0.1.0.

## Nguyên nhân đã tái hiện

Trong tệp Program.cs được gửi, kiểm thử `Concurrent refresh requests perform a single refresh rotation` tạo `Guid.NewGuid()` bên trong hàm phản hồi HTTP giả lập. Lần đăng nhập và lần refresh vì vậy trả về hai User ID khác nhau. SupabaseSession kiểm tra danh tính, phát hiện sự thay đổi và ném SERVICE_UNAVAILABLE để từ chối kết quả đó.

Đã chạy đúng hai tệp bạn gửi và tái hiện `TOTAL 24 passed; 1 failed`. Sau sửa, vẫn dùng nguyên tệp DesktopClient.cs đã gửi và đạt `TOTAL 26 passed; 0 failed`.

## Thay đổi

- Tạo một User ID duy nhất cho toàn bộ kiểm thử làm mới phiên đồng thời. Vẫn có 8 lời gọi đồng thời và yêu cầu chỉ refresh một lần.
- Thêm kiểm thử: phản hồi refresh của người dùng khác phải bị từ chối; danh tính và refresh token gốc phải được giữ để lần làm mới hợp lệ sau đó phục hồi được.
- Chỉ thay `tests/Ncs.Connect.Tests/Program.cs`. Không cần thay tệp DesktopClient.cs.

## Hai bước áp dụng trên Windows bằng CMD

### Bước 25 — Áp dụng bản sửa

Lưu ZIP với tên `NCS_Connect_Refresh_Test_Fix_20261030.zip` trong Downloads. Đóng ứng dụng WPF và dừng API bằng Ctrl+C nếu chúng đang chạy. Chạy một dòng trong CMD:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && copy /y "tests\Ncs.Connect.Tests\Program.cs" "tests\Ncs.Connect.Tests\Program.cs.before-refresh-fix.bak" && tar.exe -xf "%USERPROFILE%\Downloads\NCS_Connect_Refresh_Test_Fix_20261030.zip" -C .
```

Điều kiện đạt: lệnh kết thúc không báo lỗi và đã có tệp Program.cs mới cùng bản sao lưu .bak. Giữ bản sao lưu này nếu cần khôi phục.

### Bước 26 — Chạy lại kiểm thử

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && dotnet run --project "tests\Ncs.Connect.Tests\Ncs.Connect.Tests.csproj" -c Release -- .
```

Điều kiện đạt: dòng cuối là `TOTAL 26 passed; 0 failed`. Gửi lại dòng TOTAL để xác nhận trên máy Windows trước khi đi tiếp.

## Bằng chứng và giới hạn

`validation/refresh-test-fix-20261030/before.log` và `after.log` là đầu ra thực của chương trình kiểm thử .NET; `Program.patch` ghi chênh lệch; `result.json` ghi môi trường, hash và kết quả.

Đã kiểm chứng trên Linux, SDK 10.0.403 / runtime 10.0.14. Khi build project kiểm thử độc lập trên Linux, đặt EnableWindowsTargeting=false để không yêu cầu gói tham chiếu WPF; các tệp C# được kiểm tra là tệp đã gửi và bản sửa đính kèm. Chưa chạy bản sửa trên Windows; trạng thái Not Windows-Verified cho lượt kiểm thử Windows này đến khi người dùng xác nhận Bước 26. Không thực hiện kiểm thử giao diện WPF trong bản sửa.

Các phản hồi HTTP trong kiểm thử được giả lập có kiểm soát; không gọi Meta/Supabase thật, không gửi tin WhatsApp và không sử dụng thông tin bí mật của Gabriela.

## Trạng thái để tiếp tục dự án

- API NCS, đăng nhập Supabase, mở WPF, lưu và đọc lại kết nối Gabriela: người dùng đã xác nhận hoạt động trước đây.
- Kiểm thử gốc trên Windows: 24 đạt / 1 lỗi; bản sửa hiện chờ xác nhận lại 26 / 0 trên Windows.
- Kiểm tra trực tiếp Meta bằng CMD: 5 yêu cầu đều bị trả API access blocked, code 200. Chưa xác định nguyên nhân cụ thể. Chưa nghiệm thu gửi/nhận WhatsApp thực tế.
- Ràng buộc: người dùng không có tài khoản Facebook phục vụ quản lý App và không có phương án nhờ người quản lý App. Không lặp lại những yêu cầu đó.
- Công việc kế tiếp sau khi Bước 26 đạt: tiếp tục nền tảng quản trị khách hàng, license và thuê bao. Các chức năng này chưa triển khai; sản phẩm chưa đủ điều kiện tuyên bố thương mại hoàn chỉnh.

Đây là bản vá kiểm thử, không phải bản phát hành đầy đủ hoặc portable mới của NCS Connect.
