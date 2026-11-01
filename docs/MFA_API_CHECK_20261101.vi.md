# Kiểm tra MFA trực tiếp tại API và Supabase

Trạng thái cập nhật 1/11/2026: người dùng đã xác nhận bước 86–87 đạt, gồm biên dịch công cụ trên Windows, tự kiểm tra 43/0 và kiểm tra trực tiếp 22/0 với COMPLETE=True / MFA API CHECK PASSED. Trước đó, Windows build, Security 30/0, Core 26/0, TOTP của A, SQL006 và luồng đăng nhập mới đã được xác nhận ở bước 80–85. Các lệnh bên dưới là bản ghi quy trình đã hoàn thành, không phải yêu cầu chạy lại.

## Mục đích

`Ncs.Connect.Checks --live-mfa` tạo hai phiên đăng nhập mới của A/B. Trước khi hỏi mã TOTP, nó xác nhận A có vai trò quản trị, B không có vai trò đó, và sáu phép đọc quản trị bị từ chối với đúng lỗi ADMIN_MFA_REQUIRED: ba qua API, ba qua RPC Supabase trực tiếp. Sau đó chương trình nhận một mã TOTP của A, xác minh phiên và thực hiện lại chính các phép đọc đó với token AAL2. Cuối cùng, nó thử token mật khẩu cũ, B với ID đã biết và truy cập ẩn danh. Phải hoàn thành đủ 22 mục mới được báo đạt.

Công cụ không gửi tin nhắn, gọi Meta, đổi webhook, cấp thời hạn, phát key, tạo/hủy đơn, ghi thanh toán hay thay đổi yếu tố MFA. Các yêu cầu POST tới ba RPC là thao tác đọc: ncs_platform_customer, ncs_platform_activation_keys và ncs_platform_orders. Các POST Auth chỉ dùng đăng nhập, challenge/verify của yếu tố đã xác minh và logout phạm vi local cho hai phiên do công cụ tạo.

Địa chỉ được cố định là https://localhost:5081 và project Supabase hiện tại, được đối chiếu trước khi gửi mật khẩu. TLS vẫn kiểm tra chứng thư; không theo chuyển hướng. TOTP xác minh một lần, không tự gửi lại sau lỗi mạng/giới hạn. Đóng WPF khi chạy công cụ để tránh nhầm phiên đang kiểm tra.

## Bước 86 — Tải và tự kiểm tra công cụ

Đóng WPF, giữ cửa sổ API chạy. Trong CMD, chạy một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && git switch feature/account-security && git pull --ff-only origin feature/account-security && dotnet build "tools\Ncs.Connect.Checks\Ncs.Connect.Checks.csproj" -c Release && dotnet run --project "tools\Ncs.Connect.Checks\Ncs.Connect.Checks.csproj" -c Release --no-build -- --self-test-mfa
```

Điều kiện đạt: pull không xung đột, Build succeeded và `MFA SELFTEST TOTAL 43 passed; 0 failed`. Đây là dữ liệu giả lập, không hỏi mật khẩu hay mã thật. Commit có thông điệp `Add live read-only MFA API acceptance checker`.

## Bước 87 — Kiểm tra trực tiếp

Giữ API https://localhost:5081 chạy. Mở CMD khác, chạy một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && dotnet run --project "tools\Ncs.Connect.Checks\Ncs.Connect.Checks.csproj" -c Release --no-build -- --live-mfa --show-password
```

Nhập lần lượt email A, mật khẩu A, email B, mật khẩu B; mỗi mục nhấn Enter. A là quản trị viên đã thiết lập TOTP, B là tài khoản khách hàng cũ. Mật khẩu được hiển thị theo lựa chọn --show-password của người dùng. Không đưa thông tin đăng nhập vào chính dòng lệnh.

Chương trình kiểm tra phiên chỉ có mật khẩu trước. Khi xuất hiện `Ma TOTP 6 so hien tai cua NCS Connect A (hien thi):`, mở mục NCS Connect A trong ứng dụng xác thực trên điện thoại, nhập mã hiện tại rồi Enter. Đây là yếu tố đã thiết lập; không tạo khóa mới. Có thể sửa bằng Backspace; Ctrl+C hủy việc chờ mã.

Điều kiện đạt:

```text
TOTAL 22 passed; 0 failed; COMPLETE=True
MFA API CHECK PASSED
```

Báo cáo JSON được lưu trong `validation\live-mfa\`, được Git bỏ qua. Báo cáo không chứa email, mật khẩu, mã TOTP, token, ID người dùng, nội dung dữ liệu quản trị hay phản hồi nguyên văn. Khi gửi kết quả, chỉ gửi các dòng PASS/FAIL và TOTAL; bỏ các dòng nhập thông tin.

Nếu gặp FAIL, giữ đúng tên mục lỗi. Công cụ dừng ở điều kiện chưa đạt; các mục chưa chạy không được tính thành công. Lỗi đăng nhập, sai mã, mất mạng hay HTTP 503 không được coi là bằng chứng phân quyền thành công. Nếu báo sai mã, dùng mã mới khi chạy lại thủ công; công cụ không tự gửi lại mã cũ.

## Bằng chứng phát triển

- 43 tự kiểm tra bằng HttpMessageHandler giả lập: trường hợp đúng; mở sai quyền ở từng API/RPC; thiếu đối chứng AAL2; cùng tài khoản; nhầm vai trò; sai/giới hạn mã; mất phản hồi; hủy; bảo mật báo cáo; lỗi dọn phiên. Không phải kết quả trên Supabase thật.
- 14 tự kiểm tra của chế độ --live cũ vẫn đạt.
- Kiểm tra CLI từ chối đầu vào chuyển hướng và tùy chọn không hợp lệ; không nhận mật khẩu từ tệp/pipe.
- Console build .NET10 trên Linux không lỗi. Người dùng đã xác nhận Windows và thao tác nhập thật của công cụ ở bước 86–87. Core/API/WPF và SQL006 dùng bản đã nghiệm thu; không có migration mới trong bản này.

Vượt qua kiểm tra này chỉ nghiệm thu phạm vi phân quyền MFA đọc. Quy trình khôi phục tài khoản, vận hành/backup, triển khai, ký/cập nhật, kiểm thử tải và đường tích hợp Meta hợp lệ vẫn cần hoàn thành trước khi cung cấp dịch vụ thật.
