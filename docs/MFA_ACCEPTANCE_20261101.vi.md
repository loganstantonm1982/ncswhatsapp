# Mốc nghiệm thu MFA — 1/11/2026

Người dùng xác nhận hoàn thành bước 80–87 của NCS Connect. Đây là nghiệm thu phạm vi xác thực hai bước và phân quyền đọc quản trị trong môi trường phát triển, chưa phải chứng nhận thương mại hóa.

## Bằng chứng được ghi nhận

| Phạm vi | Kết quả | Nguồn xác nhận |
|---|---|---|
| Biên dịch Windows, Security và Core | Build succeeded; 30/0; 26/0 | Người dùng, bước 80–81 |
| TOTP của A và giao diện Administration | Thiết lập, xác minh và mở được | Người dùng, bước 82–83 |
| SQL006 và đăng nhập mới | mfa_gate_ready=true; cần mã trước khi mở Administration | Người dùng, bước 84–85 |
| Công cụ kiểm tra trực tiếp trên Windows | Build succeeded; 43/0 tự kiểm tra | Người dùng, bước 86 |
| API NCS và RPC Supabase trực tiếp | 22/0; COMPLETE=True; MFA API CHECK PASSED | Người dùng, bước 87 |

Phần mềm được kiểm tra ở các commit 4503b0f và ddf7fe1 trên nhánh feature/account-security. Người dùng báo kết quả đạt; trợ lý không đăng nhập bằng tài khoản thật và không tự chạy lại các kiểm tra trực tiếp. Báo cáo chi tiết vẫn ở validation/live-mfa trên máy người dùng và được Git bỏ qua. Bản ghi này không chứa email, mật khẩu, khóa thiết lập, mã TOTP hoặc token.

Các đối chứng yêu cầu phiên chỉ có mật khẩu của A bị từ chối qua API và RPC; phiên AAL2 đọc được cùng tài nguyên; token mật khẩu cũ, B và truy cập ẩn danh vẫn bị chặn. Không có phép cấp ngày, phát key, ghi thanh toán, thay đổi webhook hay gọi Meta trong công cụ này.

## Đưa phần đã nghiệm thu vào nhánh chính

Nhánh main hiện là mốc ban đầu. Yêu cầu hợp nhất mã (pull request) gom phần MFA đã kiểm tra từ feature/account-security vào main. Commit ghi nhận nghiệm thu chỉ cập nhật tài liệu.

**88 — Hợp nhất trên GitHub.** Mở pull request được cung cấp, kiểm tra base là main và compare là feature/account-security. Trong Files changed, đối chiếu phạm vi giao diện TOTP, token, SQL006, công cụ kiểm tra và tài liệu. Chọn Merge pull request, dùng Create a merge commit nếu có lựa chọn, rồi Confirm merge. Điều kiện đạt: pull request hiện Merged. Nếu GitHub báo xung đột hoặc không cho hợp nhất, giữ nguyên trạng thái và gửi thông báo để xử lý.

**89 — Đồng bộ main về máy.** Trong CMD, chạy một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && git switch main && git pull --ff-only origin main && git rev-parse HEAD && git ls-remote origin refs/heads/main && git status
```

Điều kiện đạt: đang ở main, hai SHA của HEAD và origin/main giống nhau, cuối cùng có nothing to commit, working tree clean. Không chạy lệnh xóa/reset cưỡng bức khi có thay đổi chưa lưu; gửi trạng thái để xử lý.

Git chỉ hợp nhất và đồng bộ mã nguồn. Hai bước này không áp dụng thêm SQL và không triển khai lên Ubuntu. Sau khi xác nhận 88–89, phần tiếp theo là thiết kế và triển khai vòng đời/khôi phục tài khoản.

## Phần còn lại trước thương mại hóa

Khôi phục tài khoản và yếu tố MFA, backup/restore gồm khóa mã hóa, triển khai HTTPS công khai, giám sát/hỗ trợ, chính sách gói/giá/đối soát, ký/cập nhật/rollback và kiểm thử tải vẫn chưa hoàn tất. Luồng Meta được phép và nghiệm thu WhatsApp thật cũng chưa được giải quyết. Việc hợp nhất MFA vào main không thay thế các điều kiện này.
