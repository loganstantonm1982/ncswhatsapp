# Khôi phục mật khẩu bằng mã email — 1/11/2026

Trạng thái: trên nhánh `feature/account-recovery`, bắt đầu từ main `3f67db43979d3e23e052ad83f302d9ee080868ba`. Người vận hành đã xác nhận build Windows và các tình huống khôi phục trên Supabase thật qua bước 107. Chờ hợp nhất vào main tại bước 108–109. Không có migration mới.

## Những gì đã được xác nhận

- 88–90: MFA đã được hợp nhất vào main; nhánh account-recovery đã được tạo và đẩy lên GitHub.
- 92–95: SMTP Resend đã lưu, C được tạo/xác nhận và nhận được thư. Địa chỉ localhost:3000 trong thư cũ không có trang đổi mật khẩu.
- 96–97: mẫu Reset password dùng `{{ .Token }}` đã lưu. Thư mới chứa mã **8 chữ số**. Không lưu mã, đường dẫn khôi phục, khóa SMTP hoặc token trong tài liệu/báo cáo.

Người nhận thử hiện tại là C, `slashxmr1@gmail.com`, cũng là email của tài khoản Resend. Sender thử `onboarding@resend.dev` chưa phải cấu hình gửi thương mại. Không thay đổi vai trò hoặc thời hạn C.

## Hành vi được bổ sung

Tại đăng nhập, **Forgot password?** mở cửa sổ riêng: **Send reset code** → **Verify email code** → **Set new password** → **Return to sign in**. Mã email chấp nhận 6–10 chữ số ASCII, giữ số 0 ở đầu. Mã TOTP từ ứng dụng xác thực vẫn là 6 chữ số và là bước khác.

Luồng gửi mã dùng publishable key, không có khóa máy chủ. HTTP thành công chỉ hiển thị thông báo chung, không tiết lộ email có tồn tại hay không. Gửi lại phải chờ tối thiểu 60 giây và tôn trọng Retry-After dài hơn. Mật khẩu mới phải khớp xác nhận; chính sách độ mạnh do Supabase quyết định.

Phiên khôi phục chỉ ở bộ nhớ, không trở thành phiên đăng nhập của cửa sổ chính. Kiểm tra danh tính/claim trả về là kiểm tra tính nhất quán của phản hồi HTTPS, không thay thế xác minh chữ ký JWT tại API. Thời gian thao tác sau xác minh email tối đa 10 phút. Nếu đã có yếu tố MFA được xác minh, phải dùng yếu tố hiện có trước khi đổi mật khẩu; không cho tạo/xóa yếu tố trong cửa sổ khôi phục. Supabase cũng thực thi yêu cầu AAL khi cập nhật người dùng.

Không tự gửi lại yêu cầu xác minh mã hoặc đổi mật khẩu. Nếu phản hồi đổi mật khẩu bị mất/hỏng hoặc là lỗi máy chủ, kết quả được coi là chưa xác định: trở về đăng nhập thử mật khẩu mới, không bấm lặp lệnh cũ. Đóng cửa sổ hủy thao tác đang chờ và xóa phiên cục bộ; phản hồi muộn không phục hồi phiên. Sau phản hồi đổi mật khẩu đã xác nhận, ứng dụng yêu cầu đăng xuất toàn bộ phiên và báo riêng nếu yêu cầu đó không được xác nhận. Access JWT đã cấp có thể còn hiệu lực đến khi hết hạn.

## Quy trình đã hoàn thành: bước 98 — lấy bản cập nhật

Đóng NCS Connect WPF. Trong cửa sổ CMD đang chạy API, nhấn Ctrl+C và đợi trở lại dấu nhắc. Chạy một dòng CMD:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && git switch feature/account-recovery && git pull --ff-only origin feature/account-recovery && git log -1 --oneline
```

Điều kiện đạt: đang ở feature/account-recovery; pull không báo lỗi; commit mới có thông điệp `Add isolated email-code password recovery`.

## Quy trình đã hoàn thành: bước 99 — build và kiểm tra trên Windows

Trong CMD, chạy một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && dotnet build "NCS.Connect.sln" -c Release && dotnet run --project "tests\Ncs.Connect.Recovery.Tests\Ncs.Connect.Recovery.Tests.csproj" -c Release --no-build && dotnet run --project "tests\Ncs.Connect.Security.Tests\Ncs.Connect.Security.Tests.csproj" -c Release --no-build && dotnet run --project "tests\Ncs.Connect.Tests\Ncs.Connect.Tests.csproj" -c Release --no-build -- .
```

Điều kiện đạt, theo thứ tự: `Build succeeded`, Recovery `TOTAL 56 passed; 0 failed`, Security `TOTAL 30 passed; 0 failed`, Core `TOTAL 26 passed; 0 failed`. Các kiểm tra này dùng dữ liệu giả, không gửi email, không đổi mật khẩu thật và không gọi Meta. Người vận hành đã xác nhận 98–99 đạt; sau đó hoàn thành thử nghiệm WPF/Supabase trên C qua bước 107. Xem [hồ sơ nghiệm thu](ACCOUNT_RECOVERY_ACCEPTANCE_20261101.vi.md).

## Phạm vi kiểm tra

`validation/account-recovery-20261101/` chứa kiểm tra HTTP giả lập cho xác minh/đổi mật khẩu/MFA, các hồi quy console, kiểm tra cú pháp C#14 và XML/tài nguyên. Các báo cáo tự động ban đầu dùng Linux, không có Windows Desktop reference pack, nên không phải bằng chứng build/chạy WPF trên Windows. Kết quả Windows và Supabase thật được người vận hành xác nhận riêng trong operator-acceptance.json, không suy ra từ các kiểm tra Linux. Không thay đổi SQL, route API hoặc các quy trình thanh toán, key, thuê bao, webhook.

Khôi phục khi mất ứng dụng xác thực, xóa yếu tố MFA đã xác minh, tự đăng ký, gửi email thương mại và nghiệm thu WhatsApp thật vẫn chưa hoàn thành.
