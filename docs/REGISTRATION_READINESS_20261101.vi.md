# Chuẩn bị đăng ký khách hàng và email — 1/11/2026

Trạng thái cập nhật 2/11: chuẩn bị email/DNS đã được người vận hành xác nhận tới bước 121. Luồng đăng ký đã được triển khai trên nhánh feature/account-registration, kiểm tra cục bộ 50/0; chưa nghiệm thu Windows/đăng ký thật. Xem [hướng dẫn hiện tại](CUSTOMER_REGISTRATION_20261102.vi.md). Các bước 110–113 phía dưới là lịch sử.

Main đã nghiệm thu: `7c1372d5d47a6ae73fa96cb61f68d04fd357d6d1`. PR #2 đã Merged; người vận hành xác nhận bước 108–109 đạt và mã trên Windows sạch, đồng bộ. Nhánh chuẩn bị mới: `feature/account-registration`.

## Mục đích lượt này

Xác định tên miền gửi email hiện có để tiếp tục làm đăng ký tài khoản cho khách hàng. Đăng nhập, khôi phục mật khẩu và MFA đã có các bằng chứng riêng; giao diện khách tự đăng ký còn cần triển khai.

Sender thử `onboarding@resend.dev` chỉ gửi đến email gắn với tài khoản Resend. Để gửi đến địa chỉ khách khác, cần xác minh tên miền do người vận hành sở hữu và dùng From cùng tên miền đó. Ngày 2/11, người vận hành đã cung cấp neasrforname.site, Namecheap, Namecheap BasicDNS; phần thiết lập được tiếp tục tại [hướng dẫn tên miền gửi](SENDING_DOMAIN_SETUP_20261102.vi.md). Gmail/Yahoo không phải tên miền riêng của NCS.

## Bước 110 — lấy nhánh chuẩn bị

Mở CMD mới, chạy một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && git fetch origin && git switch feature/account-registration && git pull --ff-only origin feature/account-registration && git branch --show-current && git --no-pager log -1 --oneline
```

Điều kiện đạt: hiện feature/account-registration; lấy được commit Prepare customer registration and email readiness; không báo lỗi. Lượt này chỉ cập nhật hồ sơ trạng thái, không thay mã chạy.

## Bước 111 — kiểm tra tên miền trong Resend

Mở [Resend Domains](https://resend.com/domains), đăng nhập đúng tài khoản đã cấu hình SMTP. Ghi tên miền và trạng thái từng dòng, nếu có. Nếu danh sách trống, ghi Domains trống. Nếu đang sở hữu tên miền chưa thêm vào Resend, ghi tên miền đó, nơi quản lý DNS và có/không có quyền sửa bản ghi.

Kết quả cần báo:

- Tên miền trong Resend và trạng thái, hoặc Domains trống.
- Tên miền riêng đang sở hữu, hoặc Chưa có tên miền.
- Nơi quản lý DNS và có/không có quyền sửa, hoặc Không áp dụng.

Đây là kiểm kê hiện trạng. Giữ nguyên SMTP/mẫu thư đang hoạt động; chưa thực hiện mua tên miền hoặc sửa DNS trong lượt này. Nếu chưa có tên miền, báo đúng kết quả đó để quyết định bước tiếp theo. Không gửi API key, mật khẩu hoặc mã xác thực.

## Kết quả đã nhận và hai bước tiếp theo

110 được người vận hành xác nhận đạt. 111: danh sách Domains trong Resend trống trước khi thêm tên miền. Ngày 2/11, 112 được xác nhận đã lưu mẫu; 113 xác nhận tên miền neasrforname.site tại Namecheap, dùng Namecheap BasicDNS. Các bước 112–113 dưới đây được giữ làm lịch sử hướng dẫn; bước tiếp theo là 114–115.

### Bước 112 — lưu mẫu xác minh đăng ký

Trong project WhatsApp, mở lại Email Templates như bước 96 và chọn **Confirm sign up**. Subject: `NCS Connect - Email verification code`. Body dùng [mẫu HTML đã lưu](email-templates/confirm-signup.html), chứa `{{ .Token }}`, rồi Save.

Điều kiện đạt: lưu mẫu thành công, mở lại vẫn đúng subject và biến Token. Đây là chuẩn bị mẫu thư; chưa phải kiểm tra tạo tài khoản hay nhận thư xác minh thật. Mẫu Reset password đã nghiệm thu được giữ riêng.

### Bước 113 — xác định tên miền đang sở hữu

Nếu từng mua/đăng ký tên miền, kiểm tra tài khoản ở nơi quản lý để lấy tên miền, nhà cung cấp DNS và quyền sửa bản ghi. Nếu chưa có tên miền, chỉ cần báo **Chưa có tên miền riêng**. Danh sách trống trong Resend chỉ mô tả cấu hình của Resend; nó không xác định quyền sở hữu tên miền ở nơi khác. Lượt này không yêu cầu mua tên miền hoặc thay DNS.

Điều kiện đạt: có câu trả lời rõ đã có tên miền nào và quyền DNS, hoặc chưa có tên miền. Sau đó mới chọn hướng cấu hình gửi email phù hợp.

Mẫu Token được đối chiếu với [tài liệu Email Templates của Supabase](https://supabase.com/docs/guides/auth/auth-email-templates). Độ dài mã được quyết định bởi cấu hình Auth; không hardcode sáu chữ số từ ví dụ tài liệu.

## Điều kiện cho phần đăng ký tiếp theo

Khách tự đăng ký/xác minh email sẽ không tự có quyền quản trị hoặc thời hạn trả phí. Chính sách trial chưa được chốt; không tự tạo trial hoặc gia hạn. Khôi phục mật khẩu đã nghiệm thu phải tiếp tục hoạt động. Đăng ký cần được thử bằng địa chỉ email mới do người vận hành kiểm soát sau khi xác lập cách gửi thư phù hợp.

## Nguồn chính thức đã đối chiếu

- [Resend: giới hạn resend.dev](https://resend.com/docs/knowledge-base/403-error-resend-dev-domain)
- [Resend: tên miền đã xác minh](https://resend.com/docs/dashboard/domains/introduction)

Việc xác minh tên miền gửi email không tự triển khai API công khai hoặc giải quyết quyền Meta App. Các phần đó vẫn có trạng thái riêng trong [hồ sơ dự án](../PROJECT_STATE.md).
