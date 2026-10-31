# NCS Connect — kiểm tra quyền đọc trực tiếp qua API

Ngày 30/10/2026. Dùng cho project phát triển hiện tại: API `https://localhost:5081`, Supabase `https://tpmagrnqjvfjkbdirytl.supabase.co`, kết nối Gabriela có Phone Number ID `1395315013655061`.

## Mục tiêu

Sau khi A nhìn thấy Gabriela, B thấy danh sách trống và đăng nhập lại A vẫn thấy Gabriela, cần xác minh B không đọc được dữ liệu bằng cách gọi API với ID kết nối của A. Đây là kiểm tra quyền đọc trên tài khoản thật; chưa phải nghiệm thu toàn bộ an toàn, chức năng thương mại hoặc WhatsApp.

Công cụ nằm trong `tools/Ncs.Connect.Checks`. Không thay mã WPF, Core, API hoặc database. Bật `--show-password` để mật khẩu A/B hiển thị khi nhập hoặc dán trong CMD, giúp kiểm tra và sửa trước khi nhấn Enter. Chạy chỉ với `--live` thì mật khẩu được ẩn. Không truyền giá trị mật khẩu qua tham số dòng lệnh hoặc ghi vào tệp cấu hình. Công cụ lấy publishable key từ `/api/config`, kiểm tra đúng địa chỉ Supabase trước khi gửi thông tin đăng nhập, giữ JWT trong bộ nhớ và tạo các phiên đăng nhập riêng. Khi xong, nó đăng xuất cục bộ các phiên do chính nó vừa tạo.

## Hai bước thực hiện

### Bước 29 — Cài công cụ vào source hiện tại

Lưu `NCS_Connect_API_Isolation_Check_20261030.zip` trong Downloads. Trong CMD chạy một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && tar.exe -xf "%USERPROFILE%\Downloads\NCS_Connect_API_Isolation_Check_20261030.zip" -C . && findstr /n /c:"show-password" "tools\Ncs.Connect.Checks\Program.cs"
```

Điều kiện đạt: lệnh kết thúc không lỗi và in ra các dòng có `show-password` trong Program.cs.

### Bước 30 — Kiểm tra bằng tài khoản A và B

Giữ API đang chạy từ Bước 28. Mở CMD thứ hai và chạy một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && dotnet build "tools\Ncs.Connect.Checks\Ncs.Connect.Checks.csproj" -c Release --no-incremental && dotnet run --project "tools\Ncs.Connect.Checks\Ncs.Connect.Checks.csproj" -c Release --no-build -- --live --show-password
```

Nhập lần lượt email A, mật khẩu A, email B, mật khẩu B; nhấn Enter sau mỗi mục. A là tài khoản NCS đang có Gabriela, B là tài khoản NCS mới tạo ở Bước 27. Màn hình phải có `Hien thi mat khau: BAT`; mật khẩu hiển thị đầy đủ để có thể kiểm tra và sửa bằng Backspace trước khi nhấn Enter. Không cần App Secret, Access Token WhatsApp hoặc Supabase secret key. Chế độ hiển thị chỉ áp dụng cho CMD, không đưa mật khẩu vào báo cáo JSON.

Điều kiện đạt:

```text
TOTAL 9 passed; 0 failed; COMPLETE=True
READ ISOLATION CHECK PASSED
```

Nếu có FAIL, gửi các dòng PASS/FAIL và TOTAL. Không coi HTTP 401, lỗi mạng, lỗi định dạng hoặc các mục chưa chạy là bằng chứng cách ly thành công. Nếu công cụ không chạy được, gửi lỗi build hoặc lỗi kết nối để xử lý trước khi tiếp tục.

Báo cáo được lưu vào `validation/live-isolation/read-isolation-<UTC>.json`, chỉ chứa tên kiểm tra, trạng thái, mã HTTP và mô tả cố định; không chứa mật khẩu, JWT, email, nội dung hội thoại hoặc token Webhook.

## Chín mục kiểm tra

1. A và B đăng nhập được và thực sự là hai User ID khác nhau.
2. A đọc được kết nối Gabriela; dùng đó làm đối chứng tài nguyên tồn tại.
3. A đọc được Webhook của chính kết nối đó; không xuất nội dung phản hồi nhạy cảm.
4. Danh sách kết nối của B không chứa kết nối của A.
5. B gọi trực tiếp Webhook theo ID kết nối A nhận 404 CONNECTION_UNAVAILABLE.
6. B truy vấn trực tiếp bảng ncs_connections qua Supabase bằng JWT của B vẫn không thấy bản ghi A.
7. B gọi RPC đọc bí mật chỉ dành cho service role bị từ chối HTTP 403. RPC này chỉ đọc theo migration hiện tại; công cụ không ghi nội dung phản hồi ra báo cáo.
8. Gọi API danh sách kết nối khi chưa đăng nhập bị từ chối HTTP 401.
9. Truy vấn trực tiếp bản ghi kết nối A qua Supabase với publishable key nhưng chưa đăng nhập bị từ chối HTTP 401 hoặc 403 theo quyền cấp trong migration hiện tại.

Nếu đối chứng A không đạt, công cụ dừng và ghi rõ chưa hoàn thành; một 404 của tài nguyên không tồn tại không được tính thành kiểm tra cách ly đạt.

## Phạm vi và giới hạn

- Chỉ kiểm tra phát hiện lộ dữ liệu và quyền đọc đối với kết nối hiện có. Không thử gửi tin, ngắt kết nối, đổi Webhook, thay quyền hoặc ghi dữ liệu hội thoại. Chưa kiểm chứng cách ly các bản ghi hội thoại/tin nhắn thực tế vì chưa có dữ liệu đối chứng của chúng; không coi mảng hội thoại trống là bằng chứng cho việc đó.
- Có tạo và kết thúc các phiên Supabase Auth riêng để kiểm tra A/B; không dùng phiên WPF hiện có.
- Không kiểm tra Graph API Meta, khả năng nhận/gửi WhatsApp, giới hạn tải, toàn bộ quyền ghi/RPC, khôi phục dữ liệu, license hoặc thanh toán.
- Đã build trên Linux bằng .NET SDK 10.0.403 / runtime 10.0.14; 14 ca tự kiểm tra bằng HTTP fixtures đều đạt. Các ca này có cả quyền bị lộ, thiếu đối chứng, B chưa xác thực, sai nguồn Auth, lỗi database và không để bí mật lọt vào báo cáo.
- Người dùng đã xác nhận bản công cụ ban đầu đạt `TOTAL 9 passed; 0 failed; COMPLETE=True` và `READ ISOLATION CHECK PASSED` trên Windows với API/Supabase thật. Bản cập nhật `--show-password` được build và chạy lại kiểm thử nội bộ trên Linux; cần xác nhận thao tác nhập hiển thị trên Windows. Bộ mã không chứa thông tin bí mật thực.

Tự chạy bộ kiểm thử của công cụ, khi cần phát triển tiếp:

```cmd
dotnet run --project "tools\Ncs.Connect.Checks\Ncs.Connect.Checks.csproj" -c Release -- --self-test
```

Kết quả mong đợi: `SELFTEST TOTAL 14 passed; 0 failed`. Đây là chế độ kiểm thử HTTP giả lập, tách biệt với chế độ `--live`.
