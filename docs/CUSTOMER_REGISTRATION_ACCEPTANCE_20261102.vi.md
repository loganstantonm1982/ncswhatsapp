# Nghiệm thu đăng ký khách hàng — 2/11/2026

Phạm vi: nhánh feature/account-registration từ main 7c1372d, triển khai 9f5773c. Người vận hành xác nhận đạt tới bước 129. PR #3 đã hợp nhất vào main 475d5a06eec18684a5c59963710074ff96989093 và người vận hành xác nhận đồng bộ Windows sạch tại bước 131; đây không phải bản phát hành thương mại.

## Kết quả đã xác nhận

| Bước | Bằng chứng / kết quả | Nguồn |
| --- | --- | --- |
| 112–121 | Mẫu mã đăng ký; tên miền gửi auth.neasrforname.site verified; From noreply@auth.neasrforname.site; B/Yahoo nhận thư; mẫu Gmail C đạt SPF/DKIM/DMARC PASS | Xác nhận người vận hành và ảnh DNS đã cung cấp; không phải thử thư do trợ lý chạy |
| 122–123 | Windows build thành công; registration 50/0, recovery 56/0, MFA 30/0, Core 26/0; email/signup ON, bắt buộc Confirm Email | Người vận hành báo 122 123 ok theo điều kiện đã hướng dẫn |
| 124–125 | API/Desktop chạy; email mới D nhận mã đăng ký qua SMTP thật | Người vận hành báo 124 125 Ok |
| 126–127 | Cùng mật khẩu D bị chặn trước xác minh và dùng được sau xác minh; D không có connections, Subscription Not activated, không Administration | Người vận hành báo 126 127 ok |
| 128 | 9 kiểm tra quyền đọc A/D qua API và Supabase, 0 failed, COMPLETE=True; D nằm ở nhãn B của công cụ | Người vận hành báo 128 129 ok |
| 129 | Đăng ký lại email D với mật khẩu thử không thay mật khẩu gốc; mật khẩu thử thất bại, mật khẩu gốc đăng nhập được, D vẫn Not activated | Cùng xác nhận 128 129 ok |

Không nhận được log/JSON đầy đủ, email/UID/mật khẩu/OTP của D trong các xác nhận ngắn này. Ghi nhận đúng phạm vi điều kiện đã hướng dẫn; không chế tạo báo cáo live hoặc kết quả của những kiểm tra chưa chạy. Local HTTP fixtures và báo cáo syntax/preflight có phạm vi riêng trong validation/customer-registration-20261102.

## Phạm vi thay đổi

WPF Create account có EN/简体中文; Core client riêng kiểm tra Auth settings, gửi email/password một lần, resend thủ công có cooldown, xác minh signup OTP 6–10 chữ số, kiểm tra user từ Auth, thử đăng xuất phiên tạm scope=local rồi quay về đăng nhập bình thường. Không cấp subscription/trial/admin. Password recovery và MFA đã nghiệm thu được giữ nguyên. Không có migration/API route/dependency NuGet mới; không có thay đổi mã runtime sau lượt build/kiểm tra Windows. PR kèm hồ sơ email/DNS và nghiệm thu, không chứa credentials thực.

## Giới hạn còn lại

Kết quả trên chưa chứng minh mọi lỗi mất mạng/đóng ứng dụng/resend trên hosted, CAPTCHA, chống lạm dụng/năng lực email, mọi kích thước/ngôn ngữ UI, khôi phục mất MFA, cấp quyền ghi/realtime hoặc tải nhiều người dùng. Một số ca lỗi có HTTP fixture nhưng chưa có nghiệm thu hosted. DMARC vẫn p=none, chưa có địa chỉ nhận báo cáo tổng hợp.

Public HTTPS/deployment Ubuntu, backup/restore gồm khóa mã hóa, monitoring/support, ký/phát hành/update và đường WhatsApp Meta được phép vẫn là phần việc riêng. Không thao tác Meta callback/token trong lượt này và không suy ra sẵn sàng thương mại từ việc đăng ký đạt.

## Điểm tích hợp tiếp theo

130–131 đã đạt theo xác nhận người vận hành. Connector kiểm tra độc lập PR #3 merged, merge commit 475d5a06eec18684a5c59963710074ff96989093 đang là main; hai parent giữ baseline 7c1372d và nhánh đăng ký c28b702. Người vận hành xác nhận ancestry checks, working tree sạch và local/remote SHA khớp. Không triển khai server, đổi SQL hoặc chạy lại toàn bộ kiểm tra chỉ cho lượt hợp nhất này. Chuyển sang feature/deployment-readiness và kiểm tra SSH/inventory tại 132–133.
