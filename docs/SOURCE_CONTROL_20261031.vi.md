# Chuẩn bị Git cho NCS Connect

Repository mục tiêu do người dùng cung cấp: https://github.com/loganstantonm1982/ncswhatsapp.git. Không giả định tên ncs-connect trong hướng dẫn trước. Người dùng xác nhận Git đã cài và repository Private đã tạo. Kết nối GitHub của trợ lý trả 404 ngày 31/10/2026; chưa xác minh metadata/visibility/branch từ kết nối đó. Không cần đổi kho thành Public để làm các bước kiểm tra local.

## Công cụ SourceCheck

Console .NET 10, chỉ dùng thư viện chuẩn và Git đã cài. Không sửa các project ứng dụng và không cần NuGet bổ sung. Chạy độc lập qua đường dẫn csproj; chưa thêm vào solution chính.

- --self-test: kiểm tra các mẫu khóa và quy tắc trên repository tạm do công cụ tự tạo. Fixture tự tạo token giả theo hình dạng, không dùng khóa của người dùng. Git add/rm chỉ dùng bên trong repository fixture tạm này.
- --prepare PROJECT_ROOT: xác nhận đúng root solution NCS Connect đã có Orders.cs, kiểm tra root Git khớp; sao lưu .gitignore và nối khối quy tắc một lần; không ghi đè quy tắc riêng. Nếu khối đã có bị chỉnh khác, dừng để xem xét.
- PROJECT_ROOT: kiểm tra lại sau prepare mà không sửa .gitignore.
- Không thực hiện add/commit/push đối với project của người dùng, không gọi Supabase, Meta hoặc GitHub và không đọc User Secrets ngoài project.

Đọc danh sách Git theo chế độ cached + others + exclude-standard. Tệp đã tracked dù sau đó thêm vào ignore vẫn bị kiểm tra. Nếu index đã chứa thay đổi staged, công cụ chặn để tránh bỏ sót blob đã stage khác nội dung working tree. Không tự unstage hoặc sửa index của người dùng.

Quy tắc bỏ qua gồm bin/obj, node_modules, cấu hình local, secret JSON, private certificates, DB/HAR/log, archive/build output, Data/Portable, validation/backups, báo cáo live-isolation và báo cáo preflight. appsettings.json cơ sở vẫn được kiểm tra và có thể lưu nếu chỉ chứa cấu hình mặc định trống. Không tạo bản sao của User Secrets để lưu cùng mã nguồn.

Phát hiện các định dạng phổ biến của Supabase secret, Meta access token, GitHub token, Google API key, JWT và PEM private-key header, cùng literal gán cho các trường credential thông dụng. Chỉ báo đường dẫn và tên quy tắc, không báo giá trị. Placeholder rõ ràng và bốn chuỗi fixture giả đã đối chiếu chính xác được chấp nhận; không bỏ qua cả thư mục tests. Chuỗi khóa dài hơn dù có tiền tố giống fixture vẫn bị chặn. Khóa publishable không là khóa máy chủ. Không dùng kết quả này làm chứng nhận không còn mọi bí mật: obfuscation, định dạng chưa biết và mật khẩu không gắn nhãn vẫn có thể chưa bị phát hiện. Báo cáo cũng không xác minh quyền truy cập GitHub.

Tệp nhị phân ảnh/font được kiểm tra tên, kích thước, hash và mẫu token trong bytes; nhị phân loại khác cần xem xét. Tệp lớn hơn 5 MiB, tệp link, encoding chưa đọc được, tracked file đã xóa và lỗi I/O khiến kết quả chặn hoặc kiểm tra chưa hoàn tất. Không có thao tác tự xóa tệp nghi vấn.

Báo cáo JSON lưu tại validation/source-control, gồm đường dẫn tương đối, SHA256, kích thước, finding và phạm vi kiểm tra; không ghi nội dung nguồn hay credentials. Báo cáo được ignore. Kết quả chỉ áp dụng cho nội dung tại lúc chạy; cần kiểm tra lại nếu source đổi trước khi stage/commit.

## Tiếp theo sau bước 72

Xác nhận PREFLIGHT=PASS và quyền truy cập repository riêng tư, thiết lập danh tính commit, xem lại danh sách tệp định stage, tạo commit rồi push. Không tự dùng email đăng nhập NCS làm email Git. Không đặt mật khẩu/token vào remote URL, lệnh CMD hoặc source. Hướng dẫn từng lượt chỉ hai bước, sau khi người dùng xác nhận lượt trước.

## Kiểm chứng gói này

Công cụ được build và kiểm thử bằng SDK .NET 10 thật với Git thật trên Linux. Native Windows/CMD installer và chạy trên working tree riêng của người dùng vẫn chờ nghiệm thu bước 71–72. Kết quả chi tiết được đóng gói trong validation/source-prep-20261031; không tính lại các kiểm thử ứng dụng cũ thành kiểm thử mới.
