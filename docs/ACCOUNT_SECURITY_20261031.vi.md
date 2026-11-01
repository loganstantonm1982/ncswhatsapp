# Xác thực hai bước cho quản trị viên NCS

Trạng thái cập nhật 1/11/2026: người dùng đã xác nhận bước 80–85, gồm Windows build, Security 30/0, Core 26/0, TOTP của A, áp dụng SQL006 và kiểm tra đăng nhập mới. Các hướng dẫn 80–81 bên dưới là bản ghi đã hoàn thành. Kiểm tra API/RPC trực tiếp tiếp tục ở [bước 86–87](MFA_API_CHECK_20261101.vi.md). Chưa phải bản thương mại.

## Hành vi của bản cập nhật

Ứng dụng có nút **Account security** để thiết lập hoặc xác minh mã động TOTP cho tài khoản Supabase đang đăng nhập. Có thể nhập khóa thiết lập thủ công vào ứng dụng xác thực hỗ trợ TOTP; không cần tích hợp dịch vụ Meta. Khóa thiết lập chỉ hiện trong lần thiết lập đó và không được NCS lưu xuống đĩa. Mã động không được ghi vào báo cáo kiểm tra. Sau khi xác minh thành công, cả access token và refresh token trong phiên được thay bằng kết quả Supabase trả về.

Khi A mở **Administration**, ứng dụng yêu cầu phiên đã xác minh hai bước (AAL2). Đăng nhập bằng mật khẩu tạo phiên AAL1. Quyền quản trị vẫn lấy từ danh sách quản trị viên trong cơ sở dữ liệu: xác minh TOTP không biến B thành quản trị viên. Khách hàng vẫn có thể xem dữ liệu thuộc tài khoản của mình theo quyền hiện có; đây là chính sách yêu cầu MFA cho quản trị, chưa phải chính sách bắt buộc MFA cho toàn bộ dữ liệu khách hàng.

Cửa sổ hỗ trợ xóa mục thiết lập **chưa xác minh** nếu bỏ dở. Không hỗ trợ xóa yếu tố đã xác minh hay khôi phục tài khoản tự phục vụ. NCS phải thiết kế và nghiệm thu quy trình khôi phục đáng tin cậy trước khi thương mại hóa; không dùng cách cấp quyền quản trị cho tài khoản khác qua dữ liệu tự khai báo.

Yêu cầu enroll/challenge/verify/delete chỉ gửi một lần. Lỗi mạng hoặc giới hạn lượt gọi không làm chương trình tự gửi lại mã. Nút Refresh chỉ đọc trạng thái hiện tại. Đăng xuất trong lúc xác minh sẽ loại bỏ kết quả trả về muộn, không tạo lại phiên đã đăng xuất.

## Thứ tự triển khai

Kiểm tra biên dịch và bộ kiểm tra mới trên Windows trước. Sau khi được xác nhận, mở giao diện và hoàn thành thiết lập TOTP của A trên Supabase thật. Chỉ khi phiên A xác minh thành công mới áp dụng SQL006 và kiểm tra từ chối trực tiếp tại API/cơ sở dữ liệu.

SQL006 thay cổng kiểm tra chung `ncs_private.require_platform_admin()`: yêu cầu đồng thời vai trò được cấp trong cơ sở dữ liệu và claim AAL2 trong JWT đã được Supabase xác minh. Tất cả RPC quản trị thuê bao/key/đơn hàng, gồm đọc lịch sử, tra cứu và phát lại yêu cầu cũ, đi qua cổng này. `ncs_platform_access()` vẫn cho phép đọc cờ vai trò ở AAL1 để ứng dụng có thể hướng dẫn thiết lập. Các RPC giới hạn cho worker/service giữ nguyên quyền cũ. Migration không tạo thời hạn hay giao dịch thanh toán.

Bản mã nguồn trước SQL006 chưa có cổng MFA tại cơ sở dữ liệu; người dùng đã xác nhận áp dụng SQL006 ở bước 84. Đưa file SQL vào Git không đồng nghĩa đã bật quy tắc trên Supabase. JWT hợp lệ vẫn tuân theo vòng đời access token của Supabase; không có cam kết thu hồi tức thì mọi token đã phát hành.

## Hai bước 80–81 đã được người dùng xác nhận

**80 — Tải mã nguồn về nhánh hiện có.** Đóng WPF và dừng API bằng Ctrl+C. Mở CMD và chạy một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && git switch feature/account-security && git pull --ff-only origin feature/account-security && git log -1 --oneline
```

Điều kiện đạt: đúng nhánh `feature/account-security`, không có xung đột, commit mới có thông điệp `Add administrator TOTP setup and staged MFA enforcement`.

**81 — Biên dịch và kiểm tra đăng nhập.** Trong CMD chạy một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && dotnet build "NCS.Connect.sln" -c Release && dotnet run --project "tests\Ncs.Connect.Security.Tests\Ncs.Connect.Security.Tests.csproj" -c Release --no-build && dotnet run --project "tests\Ncs.Connect.Tests\Ncs.Connect.Tests.csproj" -c Release --no-build -- .
```

Điều kiện đạt: `Build succeeded`, bộ mới `TOTAL 30 passed; 0 failed`, bộ Core `TOTAL 26 passed; 0 failed`. Đây là kiểm tra dùng dữ liệu giả lập, không yêu cầu mật khẩu A/B, không gọi Supabase/Meta thật. Người dùng đã xác nhận hai bước này và sau đó hoàn thành thiết lập/giao diện/SQL006 ở 82–85.

## Bằng chứng kiểm tra trong môi trường phát triển

- Client/ánh xạ lỗi cơ sở dữ liệu: 30/0, .NET 10 trên Linux. Kiểm tra xoay cả hai token, nhận diện AAL theo đúng tài khoản, mã lỗi, mất mạng, hủy, kết quả về sau đăng xuất và truy cập đồng thời.
- SQL006: 26/0, PostgreSQL trong PGlite với các hàm Auth giả lập. Chặn 13 RPC đặc quyền ở AAL1, chặn B ở AAL2, giữ việc đọc của chủ sở hữu, kiểm tra lại quyền trước phát lại và giữ cấp thời hạn đúng một lần.
- HTTP: 49/0, chạy API ASP.NET Core thật, JWT RSA ký cho fixture và kết nối TLS có kiểm tra chứng thư tới fixture cơ sở dữ liệu. Token AAL2 giả chữ ký bị chặn trước khi gọi DB. Fixture không thay thế nghiệm thu trên Supabase thật.
- Hồi quy C#: Core 26/0, Subscription 11/0, Admin 22/0, Key 32/0, Order 33/0 trên Linux. Key và Order bỏ qua mỗi bộ 2 kiểm tra DPAPI cần Windows; không cộng chúng vào số đã chạy.
- Hồi quy SQL001–005: 22/0, 31/0, 27/0, 36/0 và 37/0. Không phải thay đổi dữ liệu thật.
- API/Core biên dịch không lỗi. API được biên dịch ngoại tuyến với các assembly JWT đã có đúng phiên bản; kiểm tra cú pháp C#14/XML không thay thế build WPF trên Windows.

Báo cáo chỉ có tên ca, số lượng và kết quả; không chứa mã TOTP, khóa thiết lập, mật khẩu hay token thật. Xem `validation/account-security-20261031/`.

## Tài liệu gốc

- [Supabase — MFA](https://supabase.com/docs/guides/auth/auth-mfa)
- [Supabase — TOTP](https://supabase.com/docs/guides/auth/auth-mfa/totp)
- [Supabase Auth — hợp đồng REST OpenAPI](https://github.com/supabase/auth/blob/master/openapi.yaml)
- [Supabase — mã lỗi Auth](https://supabase.com/docs/guides/auth/debugging/error-codes)
