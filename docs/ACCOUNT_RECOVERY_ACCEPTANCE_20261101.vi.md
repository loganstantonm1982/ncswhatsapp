# Nghiệm thu khôi phục mật khẩu — 1/11/2026

Phần khôi phục mật khẩu của tài khoản hiện có đã được người vận hành xác nhận qua bước 107 trên Windows WPF và Supabase Auth thật. Mã triển khai: `60b33ed2dcf7b56c1b7175325ce1464b68a227f6`, nhánh `feature/account-recovery`. Đây là nghiệm thu một chức năng trong quá trình phát triển.

## Bằng chứng và giới hạn

| Bước | Kết quả được người vận hành xác nhận |
| --- | --- |
| 98–99 | Tải mã; build solution Windows thành công; Recovery 56/0, Security 30/0, Core 26/0. |
| 100–101 | C nhận mã email mới, đổi mật khẩu; mật khẩu cũ bị từ chối, mật khẩu mới đăng nhập được. |
| 102–103 | Mã sai bị chặn; mã đúng cho phép tiếp tục. Đóng rồi mở lại cửa sổ xóa trạng thái khôi phục và các ô mã/mật khẩu; mật khẩu hiện tại vẫn dùng được. |
| 104–105 | C thiết lập TOTP riêng; hủy hộp thoại MFA sau xác minh email không đổi mật khẩu. |
| 106–107 | Mã MFA đúng cho phép đổi mật khẩu; mật khẩu trước đó bị từ chối. Factor vẫn Verified, xác thực lại đạt AAL2; C không có Administration. |

Các kết quả trên là xác nhận trực tiếp của người vận hành sau từng cặp bước. Trợ lý không tự đăng nhập C hoặc gửi email để lặp lại kiểm tra. Báo cáo máy ban đầu trong `validation/account-recovery-20261101/` vẫn giữ nguyên môi trường Linux; kết quả thủ công được ghi riêng tại `operator-acceptance.json`.

Mật khẩu hiện tại của C là mật khẩu người vận hành tự đặt ở bước 106; mục TOTP của C vẫn được giữ trong ứng dụng xác thực. Không ghi mật khẩu, mã email, mã TOTP, setup key, đường dẫn recovery hoặc token vào tài liệu/báo cáo.

Yêu cầu đăng xuất các phiên khác sau đổi mật khẩu đã được triển khai; chưa có kiểm tra riêng về vòng đời mọi phiên/JWT đã cấp. Không suy ra khả năng vô hiệu hóa tức thì mọi access JWT từ các tình huống trên.

## Bước 108 — hợp nhất chức năng đã nghiệm thu

Mở pull request từ `feature/account-recovery` vào `main`. Kiểm tra đúng hai nhánh, phạm vi chức năng và các kết quả trên. Chọn **Merge pull request**, dùng **Create a merge commit** nếu có lựa chọn, rồi **Confirm merge**.

Điều kiện đạt: pull request hiển thị **Merged**. Chưa xóa nhánh chức năng trong lượt này.

## Bước 109 — đồng bộ main trên máy Windows

Mở CMD mới và chạy một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && git switch main && git pull --ff-only origin main && git rev-parse HEAD && git ls-remote origin refs/heads/main && git status
```

Điều kiện đạt: ở nhánh main; SHA từ git rev-parse trùng SHA đứng trước refs/heads/main; git status có nothing to commit, working tree clean. Dừng để xác nhận 108–109 trước khi tiếp tục.

Commit nghiệm thu cuối nhánh chỉ thay tài liệu/báo cáo, không thay mã chạy. Các bước hợp nhất này không yêu cầu migration mới hoặc kiểm tra lại mã đã được nghiệm thu.

## Công việc còn lại

Khôi phục khi mất ứng dụng xác thực, xóa factor đã xác minh theo quy trình tin cậy và tự đăng ký chưa được triển khai. Sender Resend đang là cấu hình phát triển cho email của người vận hành; gửi thương mại và domain gửi cần nghiệm thu riêng. Triển khai, backup/restore, giám sát, cập nhật phần mềm và tích hợp WhatsApp được phép vẫn chưa hoàn tất. Chưa phải nghiệm thu thương mại toàn dự án.
