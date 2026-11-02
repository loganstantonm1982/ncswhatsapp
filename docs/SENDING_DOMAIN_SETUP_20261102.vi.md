# Thiết lập tên miền gửi thư — 2/11/2026

## Hiện trạng đã xác nhận

- Bước 112: người vận hành đã lưu mẫu Confirm sign up dùng `{{ .Token }}`.
- Bước 113: tên miền riêng **neasrforname.site**, nhà đăng ký **Namecheap**, dịch vụ nameserver **Namecheap BasicDNS**.
- Domains trong Resend được báo trống trước lượt thêm tên miền này.
- Nhánh làm việc: `feature/account-registration`. Signup UI chưa được triển khai; chưa có nghiệm thu DNS/SMTP thương mại.

Tên miền gửi dự kiến: **auth.neasrforname.site**. Địa chỉ From dự kiến sau xác minh: **noreply@auth.neasrforname.site**. SMTP đang hoạt động chỉ được đổi sau khi xác minh Sending đạt.

## Bước 114 — thêm tên miền gửi trong Resend

Mở [Resend Domains](https://resend.com/domains), chọn **Add Domain**, nhập **auth.neasrforname.site**. Giữ lựa chọn Region và Return-Path mặc định trong lượt hướng dẫn này, rồi thêm tên miền. Mở tab **Records** để thấy các bản ghi được cấp cho chức năng gửi.

Điều kiện đạt: tên miền con đã xuất hiện và bảng DNS hiện Type, Name, Value/Content. Trạng thái chưa xác minh ở thời điểm này là bình thường.

## Bước 115 — chuẩn bị đúng vùng DNS Namecheap

Đăng nhập Namecheap, mở **Domain List**, chọn **Manage** bên cạnh **neasrforname.site**, rồi **Advanced DNS**. Xác định phần **Host Records** và **Mail Settings**.

Gửi ảnh bảng **Records** của Resend và phần **Host Records/Mail Settings** hiện tại ở Namecheap. Cần đọc rõ loại bản ghi và tên; giá trị dài có thể dùng nút Copy khi thêm ở bước tiếp theo. Chỉ cần các bảng cấu hình DNS.

Điều kiện đạt: có bảng bản ghi thật do Resend sinh và xác định được vùng DNS chỉnh sửa. Giữ nguyên các bản ghi/Mail Settings hiện có trong lượt này; hướng dẫn thêm sẽ dựa trên đúng loại bản ghi được cấp.

## Ảnh đối chiếu đã nhận — bước 114–115 đạt

Resend đã tạo **auth.neasrforname.site**. Sending bật, Receiving tắt. Các bản ghi bắt buộc trong ảnh là một TXT ở DKIM và hai CNAME có Host **rsend.auth**, **send.auth**. Host/Value DKIM và các đích CNAME bị rút gọn; lấy toàn bộ bằng Copy trong Resend.

Namecheap hiện có www CNAME tới parkingpage.namecheap.com và URL Redirect @. Mail Settings đang là Custom MX, @ tới mail.unlimitmail.com, priority 10. Giữ nguyên các dòng này.

## Bước 116 — thêm ba Host Records

Trong Host Records, chọn **Add New Record** để tạo từng dòng:

| Type trong Namecheap | Host | Value | TTL |
| --- | --- | --- | --- |
| TXT Record | Copy đầy đủ Host của dòng DKIM trong Resend | Copy đầy đủ Value của cùng dòng DKIM | Automatic |
| CNAME Record | rsend.auth | Copy đầy đủ Value dòng rsend.auth | Automatic |
| CNAME Record | send.auth | Copy đầy đủ Value dòng send.auth | Automatic |

Namecheap tự nối neasrforname.site vào Host. Nếu chuỗi Host được Copy có đuôi .neasrforname.site thì bỏ đúng phần đuôi đó, giữ phần auth. Value được Copy nguyên vẹn. Không nhập dấu […] của ảnh.

Lưu từng dòng bằng dấu kiểm hoặc Save All Changes. Điều kiện đạt: ba dòng mới tồn tại sau tải lại trang, các dòng cũ/MX vẫn giữ nguyên. DMARC Optional được xử lý ở lượt sau xác minh.

## Bước 117 — xác minh DNS trên Resend

Mở lại tên miền trong Resend, dùng nút **Verify DNS Records** hoặc **I've added the records** nếu giao diện hiển thị, rồi kiểm tra trạng thái.

Điều kiện đạt: DKIM và hai CNAME gửi đều được xác minh, tên miền Sending đạt Verified. Nếu còn Pending, giữ các bản ghi và kiểm tra lại sau 15–30 phút; gửi ảnh trạng thái còn lỗi để đối chiếu. Đây là thời điểm kiểm tra lại, không phải cam kết DNS sẽ hoàn tất trong khoảng đó. SMTP/Sender được giữ nguyên trong lượt này.

## Kết quả 116–117 — đã đạt

Người vận hành xác nhận đạt và gửi ảnh Resend: TXT resend._domainkey.auth, CNAME rsend.auth và CNAME send.auth đều **Verified**. Hai đích CNAME đọc được là rsend-apne1.forge.rmta.net và send.forge.rmta.net. Giá trị TXT vẫn rút gọn; không cần ghi lại khóa từ ảnh.

## Bước 118 — đổi địa chỉ gửi trong Supabase

Mở [SMTP Settings của project WhatsApp](https://supabase.com/dashboard/project/tpmagrnqjvfjkbdirytl/auth/smtp). Đặt **Sender email** thành **noreply@auth.neasrforname.site**, **Sender name** là **NCS Connect**. Giữ custom SMTP và các thông số host/port/user/password đã chạy được, rồi Save.

Điều kiện đạt: lưu thành công; mở lại vẫn đúng địa chỉ gửi. Cấu hình hiện có là smtp.resend.com / 465 / resend và API key đã lưu riêng; không đưa key vào báo cáo hoặc mã nguồn.

## Bước 119 — thử gửi thư đến B

Mở [Authentication Users](https://supabase.com/dashboard/project/tpmagrnqjvfjkbdirytl/auth/users), tìm **alaniromero@yahoo.com**, mở chi tiết và nhấn **Send password recovery** một lần. Kiểm tra hộp thư B, gồm Spam/Junk, và bản ghi cùng người nhận trong [Resend Emails](https://resend.com/emails).

Điều kiện đạt: B nhận thư mã khôi phục từ **noreply@auth.neasrforname.site**; bản ghi Resend tương ứng là Delivered. Giữ nguyên mật khẩu B. Chỉ báo kết quả và From, không gửi OTP. Thao tác trên Dashboard không cần khởi chạy API/WPF cục bộ.

Đây là nghiệm thu gửi thư tới địa chỉ B khác email tài khoản Resend C; chưa phải nghiệm thu signup. DMARC vẫn còn trong danh sách việc cần cấu hình.

## Nguyên tắc cho lượt thêm bản ghi tiếp theo

Resend có thể cấp CNAME hoặc bộ TXT/MX tùy cấu hình; lấy nguyên loại/tên/giá trị từ Records. Không tạo giá trị DKIM hoặc địa chỉ máy chủ theo phỏng đoán. Namecheap tự nối tên miền gốc vào Host; khi ánh xạ phải bảo toàn phần auth của tên miền con. Cần kiểm tra Mail Settings hiện có trước khi hướng dẫn thay đổi chế độ MX.

## Nguồn chính thức

- [Resend: Supabase SMTP](https://resend.com/docs/send-with-supabase-smtp)
- [Supabase: custom SMTP](https://supabase.com/docs/guides/auth/auth-smtp)

- [Resend: thêm và xác minh tên miền](https://resend.com/docs/add-a-domain)
- [Resend: quản lý bản ghi và trạng thái](https://resend.com/docs/dashboard/domains/manage-domains)
- [Namecheap: TXT và trường Host](https://www.namecheap.com/support/knowledgebase/article.aspx/317/2237/how-do-i-add-txtspfdkimdmarc-records-for-my-domain/)
- [Namecheap: Mail Settings và MX](https://www.namecheap.com/support/knowledgebase/article.aspx/322/2237/how-can-i-set-up-mx-records-required-for-mail-service/)

Khôi phục mật khẩu trên C đã được nghiệm thu đến bước 107. Các bước DNS này không cấp thuê bao, đổi quyền quản trị hoặc cấu hình Meta. API công khai/HTTPS có quy trình riêng.
