# NCS Connect — trạng thái tiếp quản ngày 30/10/2026

## Mục tiêu và ràng buộc

Tiếp tục NCS Connect WPF English/Chinese cho Windows 10 x64 đến mức đủ điều kiện vận hành thương mại; API ASP.NET Core và Supabase. Mỗi lượt hướng dẫn đúng hai bước thực hiện, có điều kiện đạt, chờ người dùng xác nhận. Mọi lệnh hướng dẫn Windows là CMD một dòng, không dùng PowerShell.

Người dùng không có tài khoản Facebook phục vụ quản lý Meta App và không có phương án nhờ người quản lý App; không lặp lại yêu cầu tạo, dùng hoặc nhờ tài khoản Facebook. Mã hiện tại dùng mô hình BYO-App. Chưa có kết nối WhatsApp thật được nghiệm thu và chưa có giải pháp Meta khác đã được xác nhận thay thế.

## Những gì người dùng đã xác nhận

- WPF khởi động và đăng nhập qua API `https://localhost:5081` thành công.
- Supabase project WhatsApp / Tokyo, RLS trên ncs_connections, ncs_conversations, ncs_messages đã bật.
- Gabriela đã kết nối, lưu trong ncs_connections với enabled=true và đọc lại được sau Refresh.
- Bước 26: sau sửa dữ liệu User ID trong kiểm thử, chạy trên Windows được `TOTAL 26 passed; 0 failed`.
- Bước 27: đã tạo tài khoản NCS thử nghiệm B trong Supabase Auth.
- Bước 28: A thấy Gabriela; B có danh sách trống; đăng nhập lại A vẫn thấy Gabriela. Đây là kiểm tra hiển thị dữ liệu trong WPF, không tự chứng minh mọi đường API/RPC đã an toàn.
- Bước 29–30: đã chạy công cụ trên Windows với API/Supabase thật; người dùng gửi đủ 9 PASS và `TOTAL 9 passed; 0 failed; COMPLETE=True`, `READ ISOLATION CHECK PASSED`. Báo cáo cục bộ được tạo với tên `read-isolation-20261030-025423-365.json`. Đã xác nhận phạm vi chín kiểm tra quyền đọc kết nối/Webhook/RPC, chưa phải toàn bộ quyền dữ liệu hoặc WhatsApp.

## Chưa hoàn thành

- Năm yêu cầu GET kiểm tra Meta bằng CMD đều bị trả API access blocked, code 200. Chưa xác định nguyên nhân cụ thể; không kết luận token hết hạn hay App bị khóa vì lý do cụ thể.
- Chưa nghiệm thu Webhook công khai, nhận/gửi WhatsApp thật hoặc trạng thái giao nhận.
- Customer admin, PlatformAdmin, license/thuê bao, key trả trước, đối soát thanh toán và các hạng mục thương mại còn chưa triển khai.
- Không có bằng chứng đủ tải 5.000–10.000 khách và chưa được phép gọi bản 0.1.0 là sản phẩm thương mại hoàn chỉnh.

## Bước hiện tại

- Bước 30 đã đạt và được giữ nguyên kết quả nghiệm thu theo phạm vi trên.
- Yêu cầu mới: cho phép nhìn thấy mật khẩu khi nhập. Thêm `--live --show-password`; nhập bằng Console.ReadLine nên người dùng nhìn và sửa được nội dung. Mặc định `--live` vẫn ẩn mật khẩu. Báo cáo không lưu mật khẩu hoặc token.
- Áp dụng gói cập nhật và build lại không tăng dần để tránh chạy DLL cũ sau giải nén ZIP. Chờ người dùng xác nhận chế độ hiển thị mật khẩu trên Windows.
- Công cụ được kiểm thử nội bộ bằng HTTP fixtures; tài khoản và token thật không dùng trong các kiểm thử đó.

## Tiếp tục sau Bước 30

Nếu có FAIL, xử lý theo đúng đường API/RLS báo lỗi, không che lỗi hoặc tính lỗi mạng/401 là cách ly thành công. Khi bộ kiểm tra đạt, tiếp tục triển khai quản trị khách hàng và quyền dùng trả phí; danh tính admin phải lấy từ nguồn tin cậy phía server, không cho khách tự chỉnh user_metadata để thành admin. Mức giá, ngày dùng thử và chính sách kinh doanh chưa được phê duyệt; không tự hardcode như cam kết thương mại.

Giữ mã nguồn và các kiểm thử đã có. Bản vá kiểm thử User ID trước đó chỉ thay Program.cs của project test, không thay DesktopClient.cs. Công cụ mới không thay API, Core, WPF hay schema Supabase.
