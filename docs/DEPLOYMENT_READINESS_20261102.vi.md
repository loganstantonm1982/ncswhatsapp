# Chuẩn bị triển khai Ubuntu — 2/11/2026

Điểm xuất phát là main 475d5a06eec18684a5c59963710074ff96989093 sau PR #3 và xác nhận Windows sạch qua bước 131. Chưa triển khai dịch vụ lên máy chủ. Nhánh công việc mới: feature/deployment-readiness.

## Mục đích của lượt 132–133

Xác nhận Windows kết nối SSH được và lấy cấu hình hiện tại của máy Ubuntu trước khi chọn cách chạy API, sao lưu/khôi phục và HTTPS. Script inventory chỉ đọc; chưa cài Docker/.NET, mở cổng, chạy container hoặc sửa DNS. Thông tin OS/CPU cũ do người vận hành cung cấp được giữ làm bối cảnh, không thay kết quả kiểm tra SSH/Docker/ports hiện tại.

## Bước 132 — lấy nhánh chuẩn bị và nhập địa chỉ SSH

Mở CMD, chạy nguyên một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && git fetch origin && git switch feature/deployment-readiness && git pull --ff-only origin feature/deployment-readiness && ssh -V && set /p "NCS_SSH_TARGET=Nhap tai khoan SSH theo dang user@IP: " && set /p "NCS_SSH_PORT=Nhap cong SSH (thuong la 22): "
```

Khi hỏi user@IP, nhập tài khoản SSH **trên Ubuntu** và địa chỉ máy chủ đang truy cập được từ Windows, ví dụ định dạng user@IP (không dùng tài khoản Windows). Khi hỏi cổng, nhập cổng SSH thực tế; nếu dùng mặc định, gõ 22 rồi Enter. Hai giá trị không được để trống. Chưa nhập mật khẩu trong bước này. Giữ nguyên cửa sổ CMD để biến môi trường còn hiệu lực cho 133.

Điều kiện đạt: đúng nhánh feature/deployment-readiness, pull không lỗi, ssh -V hiện phiên bản OpenSSH và đã nhập đúng target/port. Nếu chưa biết một trong các thông tin SSH, báo đúng phần chưa biết; không suy đoán địa chỉ, tài khoản hay cổng. Nếu Windows chưa có ssh, dừng ở lỗi đó để xử lý trước 133.

## Bước 133 — đọc cấu hình máy chủ qua SSH

Trong **chính cửa sổ CMD vừa dùng**, chạy một dòng:

```cmd
ssh -p "%NCS_SSH_PORT%" "%NCS_SSH_TARGET%" "bash -s" < "deploy\inspect-server.sh"
```

Nếu SSH hỏi mật khẩu/passphrase, nhập riêng tại CMD rồi Enter; ký tự không hiện là hành vi của SSH. Khi kết nối lần đầu, đối chiếu host-key fingerprint với thông tin máy chủ trước khi chấp nhận; giữ cơ chế kiểm tra host key, không dùng StrictHostKeyChecking=no. Không gửi mật khẩu hay private key vào chat. Nếu máy dùng private key chưa được SSH nhận tự động, giữ lỗi để chọn cấu hình đúng thay vì tự đoán đường dẫn khóa.

Script hiển thị các phần Operating system, CPU, Memory, Storage, Listening TCP ports, Docker/Compose availability và .NET availability. Docker server version probe cũng cho biết tài khoản hiện tại có truy cập được daemon hay không; lỗi quyền hoặc daemon chưa chạy là dữ liệu cần xử lý. Docker CLI not installed / .NET CLI not installed cũng là kết quả hợp lệ của inventory, không phải yêu cầu cài vội.

Điều kiện đạt: kết nối SSH và nhận đủ các phần báo cáo (kể cả thông báo chưa cài). Gửi phần kết quả inventory để xác định bước tiếp; chưa kết luận host chạy được .NET/container hoặc công bố dịch vụ. Script không dump môi trường/config/credentials và không thay đổi dịch vụ.

## Bản script

.gitAttributes giữ *.sh ở LF cho bản checkout Windows. deploy/inspect-server.sh thêm phép đọc Docker server version và dùng dotnet --list-sdks / --list-runtimes thay vì --info để không dump biến môi trường .NET. bash -n đạt tại môi trường trợ lý; chưa chạy trên máy Ubuntu của người vận hành. Không có thay đổi C#/DB/migration hay dependency mới.

## Sau inventory

Chọn cách triển khai theo OS/CPU, dung lượng, Docker và cổng thực tế; thiết kế backup/restore thử trong môi trường riêng gồm DB và khóa mã hóa lưu riêng; chuẩn bị cấu hình bí mật ngoài Git, địa chỉ công khai và HTTPS rồi kiểm tra vận hành. Bảo toàn DNS/MX gửi thư đã đạt và dịch vụ hiện hữu. Đường WhatsApp Meta được phép, khôi phục mất MFA và các kiểm tra phát hành/vận hành vẫn là phần việc riêng; đăng ký thành công không tự hoàn thành các phần đó.
