# NCS Connect — Đơn hàng và ghi nhận thanh toán thủ công v1

Ngày 30/10/2026. Đây là phần mở rộng trên nguồn hiện có, không phải sản phẩm thương mại hoàn chỉnh. Không tích hợp ngân hàng, không tự thu tiền, không xác nhận ảnh chuyển khoản và không phát hành hóa đơn thuế.

## Phân biệt ba trạng thái

- **Awaiting payment:** đã có đơn với khách, gói, số ngày, tổng tiền, tiền tệ và mô tả đã chốt; chưa ghi nhận thanh toán, chưa cộng thời hạn.
- **Payment recorded:** quản trị đã xác nhận một khoản thu toàn phần, khớp số tiền/tiền tệ của đơn và có nguồn nhận + mã giao dịch. Nếu cấp thời hạn được, hệ thống ghi nhận khoản thu và cấp thời hạn trong cùng giao dịch dữ liệu.
- **Payment recorded · activation pending:** khoản thu vẫn được giữ, nhưng khách đang Suspended hoặc có lỗi nghiệp vụ chặn cấp thời hạn. Không tự Resume. Sau khi giải quyết, quản trị chủ động dùng Fulfil paid order once; không bấm xác nhận một khoản thu thứ hai.

**Cancelled** chỉ áp dụng cho đơn chưa thanh toán. Không gọi hủy một đơn đã trả tiền như thể đã hoàn tiền. Hoàn tiền, trả một phần, đối soát tự động và hóa đơn là quy trình còn lại.

## Giao diện NCS quản trị

A → Administration → chọn khách → **Orders & manual payments**.

Tab **New quote / order** cho phép nhập Plan, Days, Currency, Agreed total, TEST và Order description. Mô tả đơn sẽ được khách đọc; không đưa thông tin nội bộ/bí mật vào đó. Chưa có danh mục giá được phê duyệt; giá của đơn do NCS quyết định theo thỏa thuận, chương trình không tự đặt giá bán. Không có chỉnh sửa âm thầm điều khoản sau khi tạo: hủy đơn chưa thu rồi tạo đơn mới để sửa.

**TEST order** mặc định bật trong bản phát triển này. Đơn và khoản thu thử có is_test=true, hiển thị TEST, không phải tiền thật/doanh thu thật. Khi triển khai cho khách thật phải có quyết định giá, quy trình đối soát và chủ động tạo đơn không phải TEST. Không dùng dữ liệu TEST để tính doanh thu. Hiện chưa có báo cáo doanh thu tự động.

Tab **Orders** có danh sách theo cursor, chi tiết có thể chọn/sao chép, nút Copy order number, các thao tác và lịch sử. Nếu chưa chọn khách ở Administration, vẫn xem được danh sách chung nhưng không tạo được đơn mới; quay lại chọn đúng khách trước.

Ghi nhận tiền bằng cách chọn đơn chưa thanh toán, nhập:

- **Amount received / Currency:** khoản thực nhận toàn phần, phải khớp đơn. Dùng dấu chấm thập phân và không có dấu phân cách hàng nghìn.
- **Receiving source ID:** mã định danh nguồn nhận ổn định, ví dụ BANK_MAIN, BANK_SECOND hoặc TEST_LEDGER. Đây là nhãn nguồn, không phải mật khẩu/số thẻ/khóa ngân hàng.
- **Actual transaction reference:** mã giao dịch thực tế, không lấy ảnh chụp làm bằng chứng duy nhất. Nguồn được chuẩn hóa chữ hoa; reference được chuẩn hóa chữ hoa và bỏ khoảng trắng ASCII. Đây là quy ước đối soát thủ công hiện tại; chưa có tích hợp cổng thanh toán dùng ID phân biệt hoa/thường.
- **Internal reason / payment note:** quản trị mới đọc được.
- Đánh dấu đã kiểm tra thực nhận, hoặc đang ghi một giao dịch TEST được đánh dấu rõ. Nhấn **Record verified payment & grant**.

Cùng một nguồn + reference chỉ được dùng cho một đơn trong cùng nhóm TEST/thật. Khác nguồn nhận có thể có reference trùng. Gửi lại xác nhận cho cùng đơn/cùng giao dịch không tạo khoản thu hay thời hạn mới. Mã nguồn không tự chứng minh tiền đã vào ngân hàng: quyền xác nhận thuộc quản trị, đối chiếu thực tế là bắt buộc trong vận hành.

## Giao diện khách hàng

B → Subscription → **My orders**. Khách chỉ đọc đơn của chính mình, kể cả khi biết ID đơn của khách khác. NCS admin khi vào My orders cũng chỉ đọc đơn cá nhân của chính tài khoản; quyền toàn hệ thống nằm ở cửa sổ Administration.

Khách thấy mô tả, số tiền, tiền tệ, số ngày, TEST/thật, thời điểm ghi nhận khoản thu và trạng thái cấp thời hạn. Nguồn nhận, reference, ghi chú thu tiền, người thực hiện và lý do hủy nội bộ không trả cho endpoint khách. Đây là lịch sử đơn, không có nút tự xác nhận đã trả tiền.

Đóng My orders sẽ đọc lại Subscription từ máy chủ. Thời hạn chỉ thay đổi khi cấp ngày thành công, theo logic thuê bao hiện có: còn hạn thì nối tiếp hạn cũ, đã hết hạn thì từ giờ máy chủ; mỗi ngày đúng 24 giờ.

## Độ chính xác và an toàn yêu cầu

Số tiền được lưu bằng bigint ở đơn vị nhỏ nhất. UI dùng decimal và kiểm tra chữ số thập phân trước khi chuyển thành số nguyên; không dùng double, không làm tròn phần lẻ âm thầm, kể cả chuỗi có quá nhiều chữ số vượt độ chính xác decimal. Hỗ trợ USD/CNY/EUR/GBP theo hai chữ số, VND/JPY theo số nguyên; đây là tập tiền tệ của bản này, không có quy đổi tỷ giá.

Mỗi thao tác có UUID bất biến, actor lấy từ JWT, kết quả cuối cùng lưu ở private order_commands. POST được thử tự động một lần. Trước khi gửi, WPF lưu yêu cầu bằng Windows DPAPI tại `%LOCALAPPDATA%\NCS\Connect\order-pending`, phân vùng theo máy chủ/tài khoản/mục đích. Nó không chứa token hay mật khẩu; metadata thu tiền được bảo vệ trong file này. Không ghi đè thao tác chưa xác nhận bằng thao tác mới.

Mở lại cửa sổ sẽ đọc trạng thái yêu cầu trước, không tự xác nhận lại tiền. Check / retry safely gửi cùng UUID và nội dung. Cancel pending request tạo quyết định hủy bền vững nếu chưa thực hiện; nếu đã thực hiện, trả kết quả thật, không giả vờ hoàn tác. Kết quả từ chối cuối cùng không tự biến thành thành công khi trạng thái khách thay đổi; dùng một thao tác mới có chủ ý.

Với khách Suspended, khoản thu được giữ là paid/pending activation; Resume không tự thực hiện đơn. Fulfil mới cấp ngày đúng một lần. Lỗi dữ liệu/hạ tầng không được nhận là thành công: giao dịch chưa hoàn tất rollback, file chờ vẫn được giữ để tra cứu/thử lại. Hai nhóm kiểm thử riêng xác minh trường hợp chặn nghiệp vụ và lỗi grant bất ngờ.

DPAPI bảo vệ theo Windows user, không là ranh giới trước người có toàn quyền cùng Windows login. Không xóa file chờ như một cách sửa lỗi; tra biên nhận máy chủ trước. Nếu không thể lưu/đọc file bảo vệ, ứng dụng không gửi thao tác mới.

## API và dữ liệu

Migration `supabase/migrations/202610300005_manual_orders.sql` chạy sau 001–004 đã có. Chỉ chạy 005 trong lượt này. Không có giá/đơn/khoản thu/ngày sử dụng được seed; A/B và key cũ giữ nguyên.

Ba bảng orders, order_payments, order_commands nằm trong ncs_private, bật RLS và thu hồi đọc/ghi trực tiếp của anon/authenticated/service_role. Hàm public yêu cầu JWT phù hợp và kiểm tra admin tại database cho từng thao tác. Chỉ customer RPC xác định khách bằng auth.uid(); không nhận owner tùy ý.

| Endpoint | Chức năng |
| --- | --- |
| GET /api/orders, GET /api/orders/UUID | Đọc danh sách/đơn của chính khách |
| GET /api/admin/orders?customerId=UUID&after=UUID | Quản trị đọc danh sách có filter/cursor |
| GET /api/admin/orders/UUID | Quản trị đọc đầy đủ chi tiết |
| GET /api/admin/orders/UUID/history | Lịch sử theo actor, giờ máy chủ và kết quả |
| POST /api/admin/orders/commands | create, confirm_payment, cancel hoặc fulfill |
| GET /api/admin/orders/commands/UUID | Tra quyết định của chính operator gửi yêu cầu |
| POST /api/admin/orders/commands/cancel-pending | Hủy bền vững yêu cầu chưa thực hiện |

Thu tiền và cấp ngày không đi qua Meta; không đổi webhook, WABA hoặc token. Key đã có tiếp tục hoạt động độc lập. Đây chưa phải hệ thống kế toán hoặc cổng thanh toán tự động.

## Kiểm thử và nghiệm thu

107 kiểm tra mới đạt trong môi trường phát triển: SQL 37, C# 33, HTTP 37. Hai ca DPAPI native bổ sung chỉ chạy trên Windows. Hồi quy 295 ca đạt: C# 107, SQL 116 sau năm migration, HTTP 72. Báo cáo tại validation/manual-orders-20261030 ghi rõ phạm vi.

Core/API nguồn thực biên dịch .NET 10. API offline dùng project validation riêng tham chiếu DLL JWT cố định sẵn có; csproj chính không đổi. HTTP chạy ASP.NET Core thật, JWT RSA và HTTPS fixture có CA tạm chỉ tiến trình con tin cậy; không tắt xác thực TLS. SQL chạy PostgreSQL/PGlite thực với fixture Auth, một session; không là hosted Supabase hay kiểm thử tải đồng thời. C# dùng HTTP kiểm soát, filesystem thực và AES-GCM fixture; không thay DPAPI trong sản phẩm.

WPF được parse XAML, kiểm tra resource English/Chinese và cú pháp Roslyn C# 14. **Giao diện đơn hàng và luồng DPAPI mới: Not Windows-Verified.** Người dùng đã nghiệm thu key đến bước 56, nhưng điều đó không thay nghiệm thu giao diện đơn hàng mới.

Tham khảo kỹ thuật: https://learn.microsoft.com/dotnet/api/system.decimal.tryparse ; https://www.postgresql.org/docs/16/datatype-numeric.html .
