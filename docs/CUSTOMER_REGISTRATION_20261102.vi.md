# Đăng ký tài khoản NCS Connect — 2/11/2026

Trên nhánh `feature/account-registration`, đã bổ sung **Create account** vào màn hình đăng nhập WPF, có tiếng Anh và tiếng Trung giản thể. Mã nguồn chưa nhập vào main. Người vận hành xác nhận Windows build và các bộ kiểm tra đạt tại 122; luồng cơ bản đăng ký/xác minh/đăng nhập và trạng thái khách hàng mới đã được người vận hành xác nhận tới bước 127. Kiểm tra phân quyền API/RLS cho D và đăng ký trùng đã được người vận hành xác nhận ở 128–129; hợp nhất vào main còn chờ.

## Luồng đã triển khai

1. Kiểm tra cấu hình công khai của Auth: email bật, cho đăng ký, bắt buộc xác nhận email. Thiếu trường hoặc bật tự xác nhận thì dừng trước khi tạo tài khoản.
2. Gửi email và mật khẩu tới `/auth/v1/signup` đúng một lần, không gửi metadata, vai trò hoặc thông tin thời hạn. Phản hồi tài khoản đã tồn tại vẫn dùng thông báo chung để tránh tiết lộ danh sách người dùng.
3. Nhập mã của email đăng ký mới nhất, 6–10 chữ số ASCII, giữ số 0 đầu. `/auth/v1/verify` dùng loại `signup` theo hợp đồng HTTP Auth hiện tại để không tiêu thụ mã khôi phục mật khẩu/magic link.
4. Kiểm tra token tạm bằng `/auth/v1/user`, đối chiếu ID/email và xác nhận email. Chỉ dùng phiên tạm để kiểm tra danh tính và thử đăng xuất `scope=local`; không dùng nó mở inbox hay thay mật khẩu. Đăng xuất từ xa thất bại được báo riêng; không diễn giải thành xác minh thất bại.
5. Quay về đăng nhập bằng mật khẩu. Đăng ký không cấp trial, subscription hay Administration. Những điều này vẫn thuộc các kiểm tra quyền và cấp thời hạn hiện có trên server/DB.

Gửi lại mã là thao tác thủ công `/auth/v1/resend`, không gửi lại mật khẩu. Chờ ít nhất 60 giây và tuân thủ Retry-After dài hơn. Không tự thử lại các POST. Nếu mất phản hồi tạo tài khoản, giữ bước nhập mã/kiểm tra hộp thư; nếu mất phản hồi xác minh, hướng dẫn thử đăng nhập trước thay vì tự tiêu thụ mã lần nữa. Đóng cửa sổ hủy tác vụ và xóa các ô mật khẩu/mã; dữ liệu này không được ghi Preferences hoặc báo cáo. Chuỗi .NET tạm không được cam kết xóa vật lý khỏi bộ nhớ.

Không thêm migration, API route, dependency NuGet hoặc thao tác tài khoản A/B/C. Bộ kiểm tra dùng HTTP giả lập, không kết nối Auth thật và không gửi email.

## Kết quả cục bộ

| Phạm vi | Kết quả |
| --- | --- |
| Registration: cấu hình, dữ liệu nhập, chống gửi trùng, lỗi mạng/rate limit, xác minh, danh tính, đóng cửa sổ, không gọi cấp quyền | 50 passed; 0 failed |
| Recovery | 56 passed; 0 failed |
| MFA | 30 passed; 0 failed |
| Core | 26 passed; 0 failed |
| C#14 syntax / XML XAML / kiểm tra tài nguyên bản dịch có phạm vi | Đạt; không thay cho biên dịch WPF |
| Windows build / bốn bộ kiểm tra | Người vận hành xác nhận bước 122 đạt; mục tiêu 50/0, 56/0, 30/0, 26/0 |
| Windows signup UI / Supabase signup cơ bản | Người vận hành xác nhận 124–127 đạt: nhận mã, chặn đăng nhập trước xác minh, xác minh và đăng nhập sau đó; D trống, Not activated, không Administration |
| API/RLS với D / đăng ký trùng email | Người vận hành xác nhận 128–129 đạt: 9/0 COMPLETE=True, mật khẩu thử bị từ chối, mật khẩu gốc còn dùng được, D vẫn Not activated |

SDK kiểm tra: .NET 10.0.403 trên Linux. Khi chạy console tại Linux, dùng override EnableWindowsTargeting=false; không dùng override này cho Windows. Báo cáo: `validation/customer-registration-20261102/`.

## Bước 122 — lấy mã, build và kiểm tra trên Windows

Đóng NCS Connect. Nếu cửa sổ API đang chạy thì nhấn Ctrl+C tại cửa sổ đó. Mở CMD, chạy nguyên một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && git switch feature/account-registration && git pull --ff-only origin feature/account-registration && dotnet build "NCS.Connect.sln" -c Release && dotnet run --project "tests\Ncs.Connect.Registration.Tests\Ncs.Connect.Registration.Tests.csproj" -c Release --no-build && dotnet run --project "tests\Ncs.Connect.Recovery.Tests\Ncs.Connect.Recovery.Tests.csproj" -c Release --no-build && dotnet run --project "tests\Ncs.Connect.Security.Tests\Ncs.Connect.Security.Tests.csproj" -c Release --no-build && dotnet run --project "tests\Ncs.Connect.Tests\Ncs.Connect.Tests.csproj" -c Release --no-build -- .
```

Điều kiện đạt: đúng nhánh, pull không lỗi, Build succeeded, lần lượt TOTAL 50/0, 56/0, 30/0, 26/0. Nếu bất kỳ phần nào lỗi, giữ output của phần lỗi để xử lý trước khi chạy đăng ký thật. Không reset/xóa mã đang sửa nếu Git báo có thay đổi cục bộ.

## Bước 123 — kiểm tra điều kiện đăng ký của Supabase

Mở [Authentication → Sign In / Providers của project WhatsApp](https://supabase.com/dashboard/project/tpmagrnqjvfjkbdirytl/auth/providers).

- Đặt **Allow new users to sign up** thành ON và lưu nếu đã thay đổi.
- Mở cấu hình provider **Email**; đặt **Enable Email provider** và **Confirm Email** thành ON. Lưu nếu đã thay đổi.
- Tải lại trang, mở Email lần nữa và kiểm tra cả ba giá trị vẫn ON. Giữ SMTP, mẫu email và MFA đã nghiệm thu.

Điều kiện đạt: cả ba tùy chọn lưu thành ON. Bước này không cần API đang chạy, không tạo tài khoản và không gửi thư. Người vận hành chỉ báo trạng thái, không gửi mật khẩu, mã hoặc token. Sau khi 122–123 được xác nhận mới hướng dẫn kiểm tra thật bằng email mới D do người vận hành kiểm soát: đăng ký, chặn đăng nhập trước xác minh, nhập mã, đăng nhập bình thường và xác nhận không có quyền/thời hạn tự cấp. Chưa đánh dấu các kiểm tra tương lai này là đạt.

## Hiện trạng email đã nghiệm thu tới 121

Người vận hành xác nhận Resend verified `auth.neasrforname.site`, From `noreply@auth.neasrforname.site`, thư thử B/Yahoo Delivered, TXT `_dmarc.auth` phân giải và thư mới C/Gmail đạt SPF/DKIM/DMARC PASS. Đây là mẫu thư, không chứng minh năng lực gửi đại trà. DMARC đang `p=none`, chưa áp dụng chặn thư và chưa có địa chỉ nhận báo cáo tổng hợp. Root DNS và MX Namecheap giữ nguyên. C vẫn dùng mật khẩu riêng đặt ở bước 106 và TOTP đã thiết lập.

## Nguồn hợp đồng và cấu hình

- [Supabase Auth general configuration](https://supabase.com/docs/guides/auth/general-configuration)
- [Supabase password authentication](https://supabase.com/docs/guides/auth/passwords)
- [Auth settings HTTP implementation](https://github.com/supabase/auth/blob/master/internal/api/settings.go)
- [Signup HTTP implementation](https://github.com/supabase/auth/blob/master/internal/api/signup.go)
- [Verify HTTP implementation](https://github.com/supabase/auth/blob/master/internal/api/verify.go)
- [Resend HTTP implementation](https://github.com/supabase/auth/blob/master/internal/api/resend.go)

Các hợp đồng HTTP đã đối chiếu mã nguồn upstream ngày 2/11/2026; khả năng tương thích phiên bản Auth đang hosted vẫn cần lượt nghiệm thu thật. Luồng HTTP dùng type signup có phạm vi hẹp; không tự đổi sang type email chung cho cả mã đăng ký và mã đăng nhập/khôi phục.

## Kết quả 122–123 và hai bước tiếp theo

Người vận hành báo **122 123 ok** ngày 2/11/2026: Windows build/bốn bộ kiểm tra đạt và ba tùy chọn đăng ký đều ON. Đây là xác nhận người vận hành; chưa có log đầy đủ trong lượt này. Không cần chạy lại các bộ kiểm tra chỉ vì cập nhật hồ sơ này.

### Bước 124 — mở API và ứng dụng

Nếu API đã hiện Now listening on: https://localhost:5081 thì giữ cửa sổ đó. Nếu chưa chạy, mở CMD và dùng một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && set "ASPNETCORE_ENVIRONMENT=Development" && set "DOTNET_ENVIRONMENT=Development" && dotnet run --project "src\Ncs.Connect.Api\Ncs.Connect.Api.csproj" -c Release --no-build --no-launch-profile -- --urls "https://localhost:5081"
```

Giữ API chạy. Trong một cửa sổ CMD khác, mở ứng dụng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && dotnet run --project "src\Ncs.Connect.Desktop\Ncs.Connect.Desktop.csproj" -c Release --no-build
```

Điều kiện đạt: API lắng nghe đúng 5081; màn hình đăng nhập hiện Create account; Server URL là https://localhost:5081. Không cần nhập tài khoản A/B/C.

### Bước 125 — tạo D và nhận mã, giữ trạng thái chưa xác minh

Chọn một email mới do người vận hành kiểm soát, chưa có trong Supabase, khác A/B/C; gọi là D. Nhấn Create account, điền email, mật khẩu riêng và Confirm password; nhấn Create account once đúng một lần. Kiểm tra thư đến (gồm Spam/Junk): thư mới nhất có tiêu đề NCS Connect - Email verification code, From noreply@auth.neasrforname.site và mã 6–10 chữ số.

Điều kiện đạt: không báo lỗi; nhận được thư đăng ký của D; cửa sổ cho nhập mã. Giữ chính cửa sổ đăng ký đang mở, chưa nhập mã/chưa Verify. Đây là tiền điều kiện để kiểm tra đăng nhập bị chặn khi chưa xác minh ở lượt sau, rồi tiếp tục xác minh trên cùng luồng mà không tạo lại tài khoản. Chỉ báo kết quả và email D nếu cần đối chiếu; không gửi mật khẩu, OTP hay token. Nếu báo lỗi hoặc thư chưa tới, ghi nhận đúng kết quả và dừng trước xác minh.

## Kết quả 124–125 và bước 126–127

Người vận hành báo **124 125 Ok** ngày 2/11/2026: API và Desktop chạy, D mới nhận được thư đăng ký; cửa sổ đăng ký đầu tiên vẫn mở và chưa xác minh. Đây là xác nhận người vận hành. Email/ID/mật khẩu/mã D chưa được cung cấp. Không tạo lại tài khoản hoặc chạy lại bộ kiểm tra trong lượt này.

### Bước 126 — thử đăng nhập trước xác minh

Giữ API và cửa sổ Create account đầu tiên. Mở CMD mới và chạy một dòng để mở ứng dụng thứ hai:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && dotnet run --project "src\Ncs.Connect.Desktop\Ncs.Connect.Desktop.csproj" -c Release --no-build
```

Trong ứng dụng thứ hai, nhập Server URL https://localhost:5081 và đúng email/mật khẩu D đã dùng ở 125, rồi Sign in. Điều kiện đạt: vẫn ở màn hình đăng nhập, hiện Sign-in failed. Check your email, password and verification status., không vào màn hình chính. Dùng cùng thông tin ở bước sau để đối chiếu việc chặn trước xác minh. Nếu vào được màn hình chính ngay lúc này, dừng và báo kết quả, chưa thực hiện 127. Khi kiểm tra bị từ chối đã đạt, đóng riêng ứng dụng thứ hai; giữ nguyên Create account đầu tiên.

### Bước 127 — xác minh rồi đăng nhập bình thường

Quay về cửa sổ Create account đầu tiên. Nhập mã từ thư đăng ký mới nhất và nhấn Verify email code một lần. Yêu cầu hiện Email verified. Return to sign in with your password. Subscription activation is separate. Nếu báo mã sai/hết hạn, dùng Resend signup code khi nút được phép, lấy mã mới nhất rồi xác minh; nếu có lỗi khác, ghi nhận thông báo trước khi tiếp tục.

Nhấn Return to sign in, dùng cùng email/mật khẩu D và Sign in. Kiểm tra email trên màn hình chính là D, danh sách WhatsApp accounts trống. Mở Subscription, yêu cầu Status = Not activated; trên màn hình chính không có nút Administration. Điều kiện đạt đủ các kiểm tra này. Không cấp key, trial, ngày sử dụng hoặc quyền quản trị cho D trong lượt này. Việc đọc UI không thay cho lượt kiểm tra RLS/API chuyên biệt sau đó. Chỉ báo kết quả; không gửi mã hoặc mật khẩu.

## Kết quả 126–127 và bước 128–129

Người vận hành báo **126 127 ok** ngày 2/11/2026, xác nhận các điều kiện ở trên. Không nhận được ảnh/log đầy đủ hay email/UID/mật khẩu/mã D trong lượt này. Đây là nghiệm thu luồng cơ bản, chưa phải hoàn tất bảo mật đăng ký hoặc sẵn sàng thương mại. Không chạy lại các bộ kiểm tra mã chỉ vì cập nhật hồ sơ.

### Bước 128 — kiểm tra quyền đọc A/D qua API và Supabase

Giữ API https://localhost:5081 chạy. Mở CMD mới và chạy một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && dotnet run --project "tools\Ncs.Connect.Checks\Ncs.Connect.Checks.csproj" -c Release -- --live --show-password
```

Email A / Mat khau A: tài khoản A sở hữu Gabriela, email vguitara6@yahoo.com và mật khẩu hiện tại. Email B / Mat khau B: nhập tài khoản D vừa đăng ký và mật khẩu gốc D; B ở đây là nhãn đầu vào của công cụ, không dùng lại tài khoản B cũ. Mật khẩu hiển thị theo lựa chọn đã yêu cầu trước đây, nhập trực tiếp tại CMD. Công cụ tạo/đóng các phiên kiểm tra riêng; không gửi tin hoặc sửa webhook/kết nối.

Điều kiện đạt: TOTAL 9 passed; 0 failed; COMPLETE=True và READ ISOLATION CHECK PASSED. A là đối chứng có dữ liệu; các mục B trong kết quả lần chạy này kiểm tra D. Nếu có FAIL, giữ tên mục và thông báo an toàn để xử lý trước bước 129. Chỉ gửi kết quả, không gửi những dòng nhập mật khẩu.

### Bước 129 — đăng ký trùng email không đổi mật khẩu D

Trong WPF đang đăng nhập D, Sign out. Mở Create account, nhập lại email D đã xác minh và một mật khẩu thử mạnh khác mật khẩu gốc, nhập lại ở Confirm password; nhấn Create account once một lần. Ghi nhận thông báo chung; không dùng luồng này làm khôi phục mật khẩu, không chờ thư hoặc nhập OTP cho lượt trùng email. Nhấn Return to sign in để đóng dialog.

Thử Sign in bằng email D + mật khẩu thử: yêu cầu thất bại. Sau đó dùng email D + mật khẩu gốc ở 125/127: yêu cầu vào được giao diện chính. Mở Subscription: vẫn Not activated. Nếu mật khẩu thử đăng nhập được hoặc mật khẩu gốc không còn dùng được, dừng và báo nguyên thông báo, không dùng Forgot password để làm mất dấu kết quả.

Supabase có thể trả về phản hồi đăng ký chung hoặc từ chối đăng ký trùng tùy cấu hình; tiêu chí của bước này là danh tính/mật khẩu gốc không bị ghi đè và không cấp thời hạn, không phải bắt buộc nhận thư mới. Đã đối chiếu signup.go upstream ngày 2/11: đường xử lý tài khoản email đã xác nhận dừng ở UserExistsError trước nhánh tạo/cập nhật; hành vi phiên bản hosted vẫn cần kết quả người vận hành. Không coi kết quả chờ này là đạt.

## Kết quả 128–129 và chuyển sang tích hợp

Người vận hành báo **128 129 ok** ngày 2/11/2026, xác nhận các điều kiện của hai bước trên. Hồ sơ nghiệm thu tổng hợp: [CUSTOMER_REGISTRATION_ACCEPTANCE_20261102.vi.md](CUSTOMER_REGISTRATION_ACCEPTANCE_20261102.vi.md). Không nhận được console/JSON đầy đủ hoặc thông tin đăng nhập D trong lượt này. Những mô tả 'chưa đạt/chờ' trong từng hướng dẫn cũ là tiền điều kiện của thời điểm đó; kết quả được xác nhận ở cuối mục này.

130: mở PR đăng ký đã chuẩn bị, base main / compare feature/account-registration, kiểm tra không có xung đột hoặc required check thất bại, dùng Create a merge commit / Merge pull request rồi Confirm merge; chỉ coi đạt khi GitHub hiện Merged. Giữ nhánh feature tới khi đồng bộ main xong.

131: đóng ứng dụng WPF và dừng API bằng Ctrl+C nếu đang chạy. Mở CMD, chạy một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && git switch main && git pull --ff-only origin main && git merge-base --is-ancestor 9f5773c829515937b33734afec4c1e1808768eaf HEAD && git merge-base --is-ancestor 7c1372d5d47a6ae73fa96cb61f68d04fd357d6d1 HEAD && git status --short --branch && git rev-parse HEAD && git ls-remote origin refs/heads/main
```

Điều kiện đạt: hai lệnh ancestry kết thúc thành công để dòng lệnh tiếp tục tới status/hash; status chỉ có dòng nhánh main/up-to-date, không có file sửa/thêm/xóa; hai SHA local/remote trùng nhau. Nếu có thay đổi cục bộ làm Git dừng, giữ thay đổi và báo output, không reset/xóa. Chỉ tích hợp mã và hồ sơ, không đổi runtime sau các kiểm tra đã đạt, nên không yêu cầu chạy lại toàn bộ bộ kiểm tra ở bước này. Sau khi 130–131 được xác nhận mới ghi nhận main tích hợp xong; quy trình thương mại vẫn tiếp tục.
