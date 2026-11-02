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

## Nguyên tắc cho lượt thêm bản ghi tiếp theo

Resend có thể cấp CNAME hoặc bộ TXT/MX tùy cấu hình; lấy nguyên loại/tên/giá trị từ Records. Không tạo giá trị DKIM hoặc địa chỉ máy chủ theo phỏng đoán. Namecheap tự nối tên miền gốc vào Host; khi ánh xạ phải bảo toàn phần auth của tên miền con. Cần kiểm tra Mail Settings hiện có trước khi hướng dẫn thay đổi chế độ MX.

## Nguồn chính thức

- [Resend: thêm và xác minh tên miền](https://resend.com/docs/add-a-domain)
- [Resend: quản lý bản ghi và trạng thái](https://resend.com/docs/dashboard/domains/manage-domains)
- [Namecheap: TXT và trường Host](https://www.namecheap.com/support/knowledgebase/article.aspx/317/2237/how-do-i-add-txtspfdkimdmarc-records-for-my-domain/)
- [Namecheap: Mail Settings và MX](https://www.namecheap.com/support/knowledgebase/article.aspx/322/2237/how-can-i-set-up-mx-records-required-for-mail-service/)

Khôi phục mật khẩu trên C đã được nghiệm thu đến bước 107. Các bước DNS này không cấp thuê bao, đổi quyền quản trị hoặc cấu hình Meta. API công khai/HTTPS có quy trình riêng.
