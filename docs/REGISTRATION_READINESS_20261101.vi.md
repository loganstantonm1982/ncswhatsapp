# Chuẩn bị đăng ký khách hàng và email — 1/11/2026

Main đã nghiệm thu: `7c1372d5d47a6ae73fa96cb61f68d04fd357d6d1`. PR #2 đã Merged; người vận hành xác nhận bước 108–109 đạt và mã trên Windows sạch, đồng bộ. Nhánh chuẩn bị mới: `feature/account-registration`.

## Mục đích lượt này

Xác định tên miền gửi email hiện có để tiếp tục làm đăng ký tài khoản cho khách hàng. Đăng nhập, khôi phục mật khẩu và MFA đã có các bằng chứng riêng; giao diện khách tự đăng ký còn cần triển khai.

Sender thử `onboarding@resend.dev` chỉ gửi đến email gắn với tài khoản Resend. Để gửi đến địa chỉ khách khác, cần xác minh tên miền do người vận hành sở hữu và dùng From cùng tên miền đó. Kiểm tra tên miền hiện tại trước; tên miền/DNS chưa được người vận hành cung cấp. Gmail/Yahoo không phải tên miền riêng của NCS.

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

## Điều kiện cho phần đăng ký tiếp theo

Khách tự đăng ký/xác minh email sẽ không tự có quyền quản trị hoặc thời hạn trả phí. Chính sách trial chưa được chốt; không tự tạo trial hoặc gia hạn. Khôi phục mật khẩu đã nghiệm thu phải tiếp tục hoạt động. Đăng ký cần được thử bằng địa chỉ email mới do người vận hành kiểm soát sau khi xác lập cách gửi thư phù hợp.

## Nguồn chính thức đã đối chiếu

- [Resend: giới hạn resend.dev](https://resend.com/docs/knowledge-base/403-error-resend-dev-domain)
- [Resend: tên miền đã xác minh](https://resend.com/docs/dashboard/domains/introduction)

Việc xác minh tên miền gửi email không tự triển khai API công khai hoặc giải quyết quyền Meta App. Các phần đó vẫn có trạng thái riêng trong [hồ sơ dự án](../PROJECT_STATE.md).
