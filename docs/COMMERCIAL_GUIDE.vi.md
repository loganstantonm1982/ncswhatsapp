# NCS Connect — hướng dẫn vận hành phần mềm trả phí

Ngày 27/10/2026. Dành cho người lần đầu xây dựng dịch vụ thương mại bằng C# WPF. Đây là thiết kế vận hành và danh sách việc cần bổ sung; không phải tuyên bố bản mã 0.1.0 đã có thanh toán, license hoặc đã sẵn sàng bán cho 10.000 khách.

## 1. Mô hình phù hợp

Đề xuất: khách có tài khoản NCS Connect, mua quyền sử dụng theo thời hạn, đăng nhập WPF rồi kết nối các số WhatsApp API mà họ được phép sử dụng. Máy chủ quản lý thuê bao, dữ liệu và việc gửi/nhận tin.

Phương án thiết kế mặc định: **kết hợp thuê bao theo tài khoản và key trả trước**. Tài khoản là danh tính; subscription là quyền sử dụng; license key là cách cấp quyền trả trước. Key không phải Access Token của Meta. Không cần tạo key mới mỗi tháng nếu khách gia hạn trực tiếp trên tài khoản.

Theo yêu cầu hiện tại, không xây tính năng nhân viên/phân công hoặc bán gói theo số nhân viên. Ban đầu một tài khoản khách mua có một vùng dữ liệu riêng. Việc thêm tổ chức, nhiều nhân viên và quyền cộng tác chỉ triển khai nếu sau này được yêu cầu.

```mermaid
flowchart TD
    C["Khách mua: WPF"] --> B["C# API: danh tính và quyền sử dụng"]
    A["NCS Admin: WPF"] --> B
    P["Thanh toán được xác nhận"] --> B
    B <--> D["Supabase: khách mua và thuê bao"]
    B <--> W["WhatsApp Cloud API"]
```

Chỉ có giao diện WPF không có nghĩa toàn bộ hệ thống chạy trên máy khách. Backend/Webhook phải có địa chỉ HTTPS công khai, ổn định. Địa chỉ ấy phục vụ API, không buộc phải xây một website bán hàng hoặc giao diện web.

## 2. Phân biệt các đối tượng và các loại key

| Đối tượng | Vai trò |
|---|---|
| Khách mua phần mềm | Cá nhân/doanh nghiệp trả tiền cho NCS; có hồ sơ, thuê bao và lịch sử giao dịch |
| Tài khoản đăng nhập | Danh tính Supabase Auth, mật khẩu/phiên đăng nhập; gắn với khách mua |
| Số WhatsApp API | Một kênh liên lạc: Meta App, WABA, Phone Number ID và quyền API |
| Liên hệ WhatsApp | Người nhắn tới số của khách mua; thuộc danh bạ/hộp thư riêng của khách đó |

Không tạo Supabase Auth user cho mỗi người nhắn WhatsApp. Cũng không gộp người mua dịch vụ với danh bạ WhatsApp vào một bảng Customers.

| Thông tin | Nơi dùng |
|---|---|
| License key NCS | Kích hoạt/gia hạn quyền dùng NCS Connect |
| Meta Access Token | Gọi WhatsApp API với quyền được cấp |
| Meta App Secret | Bí mật ứng dụng Meta, gồm xác minh chữ ký Webhook |
| Supabase publishable key | Định danh ứng dụng công khai; không tự cấp quyền đọc dữ liệu khách khác |
| Supabase secret key | Chỉ dùng ở backend; quyền cao, không đưa vào WPF hoặc GitHub |
| Webhook verify token | Chuỗi NCS tạo để Meta kiểm tra endpoint khi cấu hình; khác các key trên |

## 3. Quản lý khách hàng bằng gì?

Dùng **Supabase Auth + Supabase PostgreSQL + màn quản trị riêng của NCS**. Auth lo danh tính và phiên; PostgreSQL lưu hồ sơ, gói, kỳ hạn, key, đơn hàng và giao dịch. GitHub giữ source code và phiên bản, không thay cơ sở dữ liệu khách hàng.

Ban đầu có thể dùng Dashboard của Supabase để tạo tài khoản thử và kiểm tra dữ liệu. Khi vận hành thật, NCS Admin nên là một cửa sổ WPF chỉ dành cho người có quyền quản trị. Không phát Supabase secret key cho người sử dụng màn quản trị; họ vẫn gọi API có kiểm quyền.

Màn Customers cần: mã khách cố định, tên, email liên hệ, ngày đăng ký, gói, ngày hết hạn, trạng thái, số kênh kết nối, lần hoạt động gần nhất, giao dịch, ticket và ghi chú hỗ trợ. Mật khẩu không được hiện trong bảng này; dùng quy trình đặt lại mật khẩu của Auth.

Vai trò đầu tiên chỉ cần PlatformAdmin và Customer. Không xác định admin bằng một checkbox trên WPF hoặc trường user_metadata mà khách có thể tự sửa. Quyền admin phải được máy chủ kiểm tra từ nguồn quản trị đáng tin cậy.

## 4. License và thuê bao nên hoạt động ra sao?

Đề xuất bắt đầu với một gói Paid theo thời hạn, cộng gói Trial. Chưa cần chia Starter/Professional/Business với nhiều luật chưa được xác nhận. Có thể bán kỳ 30/90/365 ngày hoặc kỳ tháng/năm; phải ghi rõ kỳ theo số ngày hay tháng lịch, vì chúng không luôn giống nhau. Chưa chốt giá bán.

Ví dụ: khách đang còn hạn 10 ngày, mua thêm 30 ngày thì kỳ mới được tính tiếp từ ngày hết hạn hiện tại; khách đã hết hạn thì tính từ lúc kích hoạt. Máy chủ dùng thời gian UTC để tính, không dựa đồng hồ Windows của khách.

| Trạng thái | Quy tắc đề xuất |
|---|---|
| Trial | Dùng thử đến hạn đã cấu hình; ngày bắt đầu do máy chủ ghi nhận |
| Active | Có quyền dùng các chức năng trong gói |
| Expired | Chặn gửi/kết nối mới; giữ khả năng xem/xuất dữ liệu theo chính sách đã công bố |
| Suspended | NCS tạm khóa theo quyết định quản trị; nhập key không được tự vượt khóa |
| Cancelled | Không gia hạn kỳ tiếp theo; quyền kỳ hiện tại xử lý theo điều khoản đã công bố |

Chính sách giữ/tiếp nhận tin đến sau khi hết hạn cần chốt riêng, gồm khoảng gia hạn và thời gian lưu. Không xóa lịch sử ngay khi hết thuê bao; cũng không hứa lưu media vô thời hạn mà chưa có ngân sách và cơ chế lưu giữ.

### Key trả trước

1. Khách đăng ký/đăng nhập tài khoản NCS.
2. NCS nhận tiền và đối soát được giao dịch.
3. Admin cấp key gắn khách mua, gói và thời hạn.
4. Khách nhập key trên WPF; WPF gửi qua HTTPS.
5. Backend kiểm tra khách, key, hạn kích hoạt, trạng thái và việc đã dùng.
6. Một transaction duy nhất ghi lần sử dụng key, gia hạn thuê bao và ghi audit.
7. Gửi lại cùng yêu cầu không được gia hạn thêm lần nữa.

Key nên được tạo bằng bộ sinh số ngẫu nhiên mật mã với entropy đủ cao, hiển thị một lần, lưu hash thay vì plaintext và có thể ràng buộc với tài khoản mua. Mã minh họa không được dùng như key thật. Thu hồi key chưa dùng khác với khóa một thuê bao đã được kích hoạt; cần hai thao tác quản trị rõ ràng.

Khách không được tự sửa plan, expiry, paid hoặc quyền admin. Cả API và các RPC có thể truy cập trực tiếp đều phải kiểm quyền. Worker phải kiểm lại quyền gửi trước khi gọi Meta, vì một tin có thể được xếp hàng trước khi thuê bao hết hạn.

Kiểm tra license chỉ trong WPF không bảo vệ được dịch vụ. Hệ thống phải từ chối cả lời gọi API trực tiếp từ tài khoản hết hạn, không chỉ làm mờ nút Send.

## 5. Thanh toán: triển khai đơn giản trước

Giai đoạn đầu: tạo đơn có mã tham chiếu, khách thanh toán theo phương thức đã thống nhất, NCS kiểm tra tiền thực nhận, Admin xác nhận và backend cấp/gia hạn quyền. Ảnh chụp chuyển khoản không tự là bằng chứng đã nhận tiền.

Mỗi giao dịch cần mã riêng, khách, số tiền, tiền tệ, kỳ/gói mua, trạng thái, thời điểm và người xác nhận. Không cộng tiền của các đồng tiền khác nhau vào một tổng doanh thu. Thanh toán lỗi, trùng, hoàn tiền và khoản điều chỉnh cần bản ghi riêng.

Khi tích hợp cổng thanh toán, chỉ chọn sau khi biết quốc gia kinh doanh và thị trường khách. Backend xác minh chữ ký Webhook, số tiền/tiền tệ/đơn hàng, chống trùng payment event và đối soát. Không kích hoạt chỉ từ URL “payment success” hoặc kết quả do WPF tự gửi.

“Gia hạn tự động” chỉ bật khi đã có cơ chế thu tiền định kỳ và sự đồng ý phù hợp. Một checkbox không tự tạo khả năng trừ tiền. Ở giai đoạn đối soát thủ công, gửi nhắc gia hạn thay vì giả có auto-renew.

## 6. Những chức năng cần trước khi thu phí

| Nhóm | Khách hoặc NCS cần làm được |
|---|---|
| Tài khoản | Đăng nhập/đăng xuất, xác minh email, đặt lại mật khẩu, quản lý phiên; MFA cho quản trị |
| Khách mua | Tìm khách, xem kỳ hạn/giao dịch, sửa thông tin phù hợp, khóa/mở có lý do |
| Thuê bao | Dùng thử, kích hoạt, hết hạn, gia hạn, xử lý tạm khóa; quyền kiểm tra phía server |
| Key | Tạo/cấp/thu hồi key, xác minh tài khoản nhận và chống kích hoạt lặp |
| Thanh toán | Đơn, đối soát, lịch sử, hoàn tiền/điều chỉnh; tiền tệ và mã giao dịch rõ |
| WhatsApp | Tình trạng kết nối, token hết hạn, Webhook, nhiều số, dữ liệu không lẫn nhau |
| Tin nhắn | Lưu bền, chống trùng, trạng thái chưa xác nhận, hàng đợi, retry có phân loại |
| Hỗ trợ | Ticket, phiên bản app, mã lỗi có thể tra; không yêu cầu khách gửi token vào ticket |
| Giám sát | API/DB, Webhook ngừng nhận, tuổi hàng đợi, lỗi gửi, tài nguyên và chi phí |
| Dữ liệu | Sao lưu, thử khôi phục, xuất dữ liệu, quy tắc lưu/xóa và quyền truy cập |
| Cập nhật | Bản phát hành có phiên bản, kiểm tra nguồn/chữ ký, rollback và migration có kiểm soát |
| Quản trị | Audit ai đã gia hạn, sửa quyền, khóa khách, xác nhận tiền hoặc truy cập hỗ trợ |

Đặt lịch nhắc trước hạn là tính năng sản phẩm chạy ở backend, không phụ thuộc việc WPF của khách đang mở. Hết hạn không được âm thầm xóa dữ liệu.

Không cần khóa HWID/mainboard ngay từ bản đầu. Quản lý phiên đăng nhập, thiết bị và thu hồi phiên thường dễ hỗ trợ hơn; chính sách số phiên đồng thời phải được chốt, không tự đặt giới hạn tài khoản WhatsApp hoặc số nhân viên trái yêu cầu hiện tại.

## 7. Schema thương mại cần bổ sung

Những bảng dưới đây là đề xuất cho bước tiếp theo, không phải các bảng đã có đầy đủ trong migration 0.1.0.

| Bảng | Nội dung |
|---|---|
| customers | Hồ sơ người mua, liên kết với danh tính Auth |
| plans | Tên gói, thời hạn/quyền, phiên bản điều kiện |
| subscriptions | Trạng thái và thời điểm hết quyền |
| license_keys | Hash key, tài khoản được nhận, thời hạn kích hoạt, trạng thái |
| license_redemptions | Lần kích hoạt bất biến để chống cộng hạn lặp |
| orders, payments, payment_events | Đơn, tiền thực nhận và sự kiện đối soát |
| invoices/receipts | Chứng từ phù hợp mô hình kinh doanh, không thay tư vấn nghĩa vụ địa phương |
| support_tickets | Yêu cầu hỗ trợ của khách mua |
| audit_events | Ai làm gì, khi nào, với bản ghi nào |
| usage_records | Mức dùng phục vụ vận hành/đối soát, không tự là quota theo ngày |

Không cần tenant_members/phân công nhân viên trong scope hiện tại. Bản code 0.1.0 cách ly bằng owner_id gắn Auth user. Nếu sau này một bên trả tiền quản lý nhiều tài khoản nhân viên, cần bổ sung mô hình Customer/Workspace và memberships có migration rõ ràng.

Supabase RLS và kiểm quyền ở API phải bảo vệ cả bảng, RPC, exports, realtime và media. Dùng secret key ở backend không tự chứng minh cách ly: nó có quyền cao, nên các thao tác quản trị/worker cần điều kiện owner và tests truy cập chéo.

## 8. Không giới hạn nghĩa là gì?

Giữ yêu cầu không đặt trần số WhatsApp theo license và không bán quota tin/ngày trong NCS. Vẫn cần phân trang, hàng đợi, giới hạn tốc độ kỹ thuật, chống lạm dụng và giám sát tài nguyên. Chúng khác với việc bán gói “tối đa 5 số”.

Không quảng cáo “không giới hạn miễn phí”: phí NCS, Meta/BSP, Supabase, media/egress, AI/dịch và máy chủ là những khoản khác nhau. Đề xuất giai đoạn đầu khách tự thanh toán Meta/BSP; nếu NCS thu hộ thì phải có sổ đối soát và thỏa thuận rõ, không tự coi NCS đã có credit line cho toàn bộ khách.

Đã đối chiếu nguồn chính thức ngày 27/10/2026: FAQ WhatsApp có mô tả thay đổi phí service từ 01/10/2026, trong khi trang Pricing còn có đoạn mô tả miễn phí service. Vì nguồn công khai chưa nhất quán, không hardcode giả định miễn phí hoặc báo một đơn giá chung. Cần đối chiếu rate card, điều kiện và billing của tài khoản trước khi chốt báo giá. Báo cáo NCS phải tách doanh thu phần mềm với chi phí WhatsApp.

5.000–10.000 tài khoản đăng ký không đồng nghĩa 5.000–10.000 người online đồng thời. Cần đo số online, messages/second giờ cao điểm, số kết nối realtime, dung lượng/lưu giữ media, độ dài hàng đợi và DB latency. Chưa đọc được cấu hình máy chủ qua SSH trong phiên này; không có benchmark để cam kết tải.

## 9. Quy trình vận hành hằng ngày

NCS kiểm tra dịch vụ/DB/Webhook và queue trước; xem giao dịch chưa đối soát, khách sắp hết hạn và tickets; xác nhận tiền thực nhận; ghi mọi thay đổi quyền có lý do; theo dõi lỗi API/chi phí/dung lượng; kiểm tra backup và định kỳ thử khôi phục.

Backup mã nguồn trên GitHub không thay backup database. Backup database cũng không mặc định chứa bytes của toàn bộ ảnh/tệp ở Storage. Khóa giải mã token và cấu hình phục hồi phải được giữ riêng an toàn; mất khóa có thể làm token đã mã hóa không dùng được dù database còn nguyên.

Admin chỉ nên nhìn metadata cần cho hỗ trợ. Việc xem nội dung hội thoại của khách cần quyền và quy trình rõ ràng, không mặc nhiên vì có tài khoản quản trị. Không ghi tin nhắn, Access Token, App Secret hoặc mật khẩu vào log.

## 10. Lộ trình nên thực hiện

1. Xác minh một số thật: quyền Meta App, Webhook HTTPS, nhận một tin, gửi một phản hồi được phép và nhận trạng thái. Chưa thay cấu hình IMX/nhà cung cấp cũ khi chưa làm rõ quyền và ảnh hưởng.
2. Ổn định WPF, Auth, nhiều số và cách ly dữ liệu. Bản mã 0.1.0 đang thực hiện bước này; tests cục bộ không thay kiểm thử Windows/Meta/Supabase thật.
3. Bổ sung Customers, PlatformAdmin, Trial/Subscription, key và việc từ chối API/worker khi hết quyền. Chưa thu phí trước khi kiểm chứng bước này.
4. Thêm đối soát thanh toán thủ công, audit, backup/restore, hỗ trợ và một nhóm pilot nhỏ.
5. Hoàn thiện media, CRM/nhãn/ghi chú, quick replies, rules, templates/campaigns và các chức năng đã yêu cầu. AI/dịch có ngân sách và kiểm soát dữ liệu riêng.
6. Kiểm thử tải và vận hành trước khi mở rộng hàng nghìn người dùng; sau đó tích hợp thanh toán tự động nếu cần.

Trước khách ngoài tổ chức, còn phải xác minh luồng Meta cho nhà cung cấp dịch vụ, quyền/App Review/Embedded Signup và URL chính sách riêng tư phù hợp. Có một bộ token thử không tự chứng minh quyền onboarding hàng nghìn doanh nghiệp. BYO-App thủ công hiện tại khác với onboarding tự phục vụ đã được Meta chấp thuận.

### Mười tiêu chí kiểm tra trước thu phí

1. Sửa đồng hồ Windows không kéo dài quyền server.
2. Gọi API trực tiếp bằng khách hết hạn vẫn bị từ chối chức năng trả phí.
3. Hai khách không đọc được dữ liệu nhau, kể cả biết ID.
4. Nhập cùng key nhiều lần không cộng hạn nhiều lần.
5. Key đã gắn khách A không kích hoạt cho B.
6. Thanh toán/Webhook lặp không kích hoạt/gia hạn hai lần.
7. Khách đang bị khóa không tự mở khóa bằng nhập key.
8. Timeout sau gửi không tự tạo tin trùng.
9. Backup đã được thử khôi phục cùng các khóa giải mã cần thiết.
10. Người phụ trách tiếp quản được source/config/runbook mà không cần đoán.

## Nguồn tham chiếu

- Supabase Auth: https://supabase.com/docs/guides/auth
- API keys: https://supabase.com/docs/guides/getting-started/api-keys
- RLS: https://supabase.com/docs/guides/database/postgres/row-level-security
- Backups: https://supabase.com/docs/guides/platform/backups
- WhatsApp FAQ: https://whatsappbusiness.com/resources/faq/
- WhatsApp Pricing: https://whatsappbusiness.com/products/platform-pricing/
- WhatsApp Messaging Policy: https://whatsappbusiness.com/policy/
- GitHub secret scanning: https://docs.github.com/en/code-security/concepts/secret-security/secret-scanning

Chưa chọn cổng thanh toán, giá bán, thời hạn trial, thời gian lưu dữ liệu hoặc chính sách thiết bị thay cho chủ sản phẩm. Những mục đó được chốt trước khi triển khai Billing/Subscription, không để một ví dụ trở thành cam kết thương mại ngoài ý muốn.
