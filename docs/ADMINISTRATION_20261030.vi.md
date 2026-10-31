# NCS Connect — Quản trị khách hàng và thuê bao v1

Ngày 30/10/2026. Bản cập nhật phát triển tiếp trên mã nguồn đang dùng. Chưa phải bản thương mại hoàn chỉnh.

## Tiến độ đã nghiệm thu trước bản cập nhật này

Người dùng đã xác nhận bước 31–38 trên Windows/Supabase thật: cài Subscription Patch, áp dụng migration 002, build thành công, 11/11 kiểm thử mới đạt, API chạy, cửa sổ Subscription hiển thị và Refresh thành công. A được cấp 30 ngày thử nghiệm; chạy lại cùng mã không cộng ngày; B vẫn chưa kích hoạt. Tạm khóa rồi mở lại A đều đúng và không đổi ngày hết hạn. Hiện A Active, B Not activated.

Chín kiểm tra quyền đọc API/Supabase A/B trước đó vẫn được ghi nhận. Chưa nghiệm thu gửi/nhận WhatsApp thật. Các tài khoản Meta hiện có vẫn trả API access blocked, nguyên nhân chưa được chứng minh. Không lặp lại yêu cầu người dùng cung cấp tài khoản Facebook quản lý App hoặc nhờ chủ App, vì phương án đó không có.

## Chức năng mới

- Nút **Administration / 管理** chỉ hiện khi API xác nhận người đăng nhập có quyền NCS Admin.
- Danh sách người mua dựa trên các tài khoản Supabase Auth đã tồn tại: email, mã khách, ngày tạo, trạng thái, gói và thời hạn. Không trả mật khẩu, token, App Secret, metadata đầy đủ hoặc dữ liệu hội thoại qua API quản trị.
- Tìm theo email, phân trang 50 khách/lượt với cursor theo UUID. Kết quả tìm là chuỗi ký tự thực, không diễn giải `%` hoặc `_` thành ký tự đại diện.
- Chọn khách rồi **Grant days / 增加天数**, **Suspend / 暂停**, **Resume / 恢复**. Mỗi thao tác cần ghi lý do/mã đơn tham chiếu. Một thao tác mới tạo UUID riêng; thử lại giữ nguyên UUID và toàn bộ nội dung.
- Lịch sử gần nhất 50 thao tác của khách, gồm người thực hiện, thời gian, lý do và kết quả. Bao gồm giao dịch SQL trước khi có giao diện; các giao dịch ấy được ghi là SQL/server.
- Khi kết quả chưa xác nhận được, giữ thao tác trước khi gọi API, tra trạng thái rồi mới thử lại. Có xử lý hủy bền vững: nếu đã hoàn tất thì trả kết quả đã hoàn tất; nếu chưa thực hiện thì ghi quyết định hủy để yêu cầu đến muộn không cấp thêm ngày.

Phiên bản này chưa có sửa hồ sơ/tên khách, tự tạo/mời Auth user, phân cấp nhân viên, cấp quyền admin từ WPF, key trả trước, đối soát thanh toán hoặc cổng thanh toán. Những phần đó vẫn thuộc lộ trình sản phẩm, không được tính là hoàn thành nhờ màn hình danh sách này.

## Quyền quản trị

`ncs_private.platform_admins` là nguồn quyết định quyền. Migration không tự chọn ai làm admin. Chủ project sẽ gán rõ một tài khoản đã có bằng SQL Editor trong bước riêng.

Quyền này khác quyền quản lý Meta App, quyền service-role của Supabase và thuê bao có trả phí của khách. Một NCS Admin không cần thuê bao còn hạn để mở quản trị; người mua có thuê bao Active cũng không tự trở thành admin.

Các endpoint `/api/admin/*` được xác thực JWT và gọi RPC bằng chính JWT của người thao tác. Không nhận `actor_id` từ khách. RPC kiểm tra vai trò Auth và bản ghi admin còn hiệu lực trong cơ sở dữ liệu ở mỗi yêu cầu. Bảng admin và bảng lệnh có RLS, không cấp quyền đọc/ghi trực tiếp cho khách. Các hàm nội bộ bị thu hồi quyền thực thi từ bên ngoài. Quyền Platform Admin cũng không cấp quyền gọi RPC lấy App Secret hoặc worker.

Giao diện ẩn nút là tiện ích sử dụng; kiểm quyền thật nằm trong RPC. Thu hồi bằng SQL:

```sql
update ncs_private.platform_admins
set enabled = false
where user_id = 'REPLACE_USER_UID'::uuid;
```

Yêu cầu quản trị tiếp theo bị từ chối, dù cửa sổ cũ vẫn mở. Thao tác đã commit trước khi thu hồi không bị coi như đã được hoàn tác. Việc gán/thu hồi admin hiện làm qua quyền quản trị SQL của chủ project; chưa có giao diện quản trị các admin hoặc yêu cầu MFA được tích hợp. Cần hoàn thiện yêu cầu bảo vệ tài khoản quản trị trước khi khai thác thương mại.

## Ghi nhận thao tác và xử lý mất mạng

`ncs_private.admin_commands` lưu mã yêu cầu, người thực hiện, khách, nội dung và quyết định cuối cùng. Tất cả thuộc cùng transaction với cập nhật thuê bao. Một UUID không được đổi người thực hiện, khách hoặc nội dung. Quyết định bị từ chối cũng được lưu: ví dụ grant lúc Suspended bị từ chối thì thử lại mã ấy sau Resume vẫn là giao dịch đã bị từ chối. Muốn tạo giao dịch mới phải có thao tác mới.

Các hàm cấp hạn SQL/service cũ giữ nguyên chữ ký, quyền và cách chống cộng trùng. Phần nghiệp vụ dùng chung được đưa vào helper riêng; lịch sử cũ và kỳ hạn đã cấp được giữ lại. Tất cả migration phải áp dụng theo thứ tự 001 → 002 → 003. Không chạy lại riêng migration cũ sau khi đã nâng cấp 003.

WPF lưu yêu cầu chưa xác nhận trong `%LOCALAPPDATA%\NCS\Connect\admin-pending`, theo server và NCS user ID. File chứa mã khách, mã yêu cầu, loại thao tác, ngày/gói/lý do; không chứa access token, mật khẩu hoặc App Secret. Nội dung được bảo vệ bằng Windows DPAPI cho Windows user hiện tại. Đây không phải cơ chế bảo vệ khỏi người cố ý chiếm cùng tài khoản Windows. Không thay cơ chế xác thực/kiểm quyền phía server.

File được ghi trước lời gọi thay đổi, có khóa file, ghi tạm/flush/đổi tên. Lỗi truy cập bản ghi chặn tạo thay đổi mới. Đóng cửa sổ không xóa thao tác đang chờ. Khi mở lại:

1. Tra UUID với server. Nếu đã có quyết định thì nhận kết quả, không gửi lại thay đổi.
2. Nếu chưa có, dùng **Check / retry safely** để gửi cùng UUID, hoặc **Resolve / cancel request**.
3. Hủy sau khi thao tác đã hoàn tất trả kết quả đã hoàn tất; không hứa hoàn tác kỳ hạn.

DPAPI và thao tác phục hồi qua đóng/mở WPF mới vẫn **Not Windows-Verified** tại thời điểm bàn giao. Các kiểm thử journal trên Linux sử dụng một test protector AES-GCM thật, không giả rằng đã chạy DPAPI Windows. Source gọi CryptProtectData/CryptUnprotectData thực được biên dịch trong bộ kiểm thử; không có stub bảo vệ trong mã phát hành.

## Áp dụng theo hai bước tiếp theo

### Bước 39 — Cài Admin Patch

Đóng WPF, dừng Debug, dừng API bằng Ctrl+C. Tải và giải nén `NCS_Connect_Admin_Patch_20261030.zip` rồi chạy `Install.cmd` từ thư mục gốc NCS_Connect bằng CMD. Installer kiểm tra đã có bản Subscription v1, sao lưu các tệp ghi đè vào `validation\backups\admin-v1-...` rồi chép source mới.

Điều kiện đạt: `SOURCE UPDATE COMPLETE` và đường dẫn Backup. Chưa mở lại API.

### Bước 40 — Migration bổ sung

Trong Supabase project WhatsApp, chạy toàn bộ `supabase/migrations/202610300003_platform_admin.sql` trong SQL Editor.

Điều kiện đạt: `component = platform-admin-v1`, `admin_access_ready = true`, `customer_list_ready = true`, `subscription_actions_ready = true`. Migration không tự gán admin và không thay ngày hết hạn. Sau xác nhận sẽ hướng dẫn gán quyền cho tài khoản quản trị cụ thể, build và kiểm tra trên Windows. Chưa coi giao diện quản trị đã nghiệm thu.

## Build/test và phạm vi bằng chứng

Trên Windows, build solution như trước. Bộ kiểm thử admin tách biệt với bộ 26 ca người dùng đã nghiệm thu; không thay tệp Program.cs của bộ đó.

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && dotnet run --project "tests\Ncs.Connect.Admin.Tests\Ncs.Connect.Admin.Tests.csproj" -c Release -- .
```

| Bộ kiểm tra | Kết quả | Phạm vi |
|---|---|---|
| PostgreSQL admin | 27/27 | PGlite thật, fixture Auth; không phải Supabase hosted hoặc nhiều session |
| C# admin client/journal | 22/22 | .NET thật, HTTP điều khiển được, file/khóa thật, test protector AES-GCM |
| HTTP admin | 25/25 | ASP.NET Core thật, JWT RSA, TLS fixture có xác minh chứng chỉ; không gọi Meta |
| SQL nền tảng sau nâng cấp | 22/22 | Chạy cả schema 002 và 003 |
| SQL thuê bao sau nâng cấp | 31/31 | Các hành vi cũ vẫn đạt sau 003 |
| Core nội bộ | 42/42 | Bộ mở rộng nội bộ, không thay bộ 26 ca Windows |
| C# thuê bao | 11/11 | Đọc trạng thái và xử lý lỗi |
| HTTP thuê bao | 13/13 | Các route thuê bao tiếp tục đạt |

Core build bình thường trên Linux; toàn source API được biên dịch trong project xác minh offline với các dependency đúng phiên bản từ build nền tảng hiện có, không có stub. Original API csproj restore và full WPF build mới chưa được xác minh tại đây vì thiếu cache NuGet/WindowsDesktop reference pack. XAML đã parse; resource EN/Chinese không trùng khóa và tham chiếu mới có định nghĩa. **Chưa nghiệm thu WPF mới, DPI, native DPAPI hoặc Sleep/network recovery của màn hình admin trên Windows.**

Chạy SQL admin: sau khi cài dependency `tests/sql/package.json`, dùng `node platform-admin.mjs`. Bộ SQL nền tảng và thuê bao có tùy chọn `--with-admin`. Kiểm thử HTTP admin nằm trong `tests/platform-admin-http.py`, cần Python cryptography và API đã build. Báo cáo nằm trong `validation/platform-admin-20261030`.

## Truy vết phạm vi mới

| ID | Yêu cầu | Source và bằng chứng | Trạng thái |
|---|---|---|---|
| ADM-001 | Quyền admin từ dữ liệu server | Migration 003, AdministrationRoutes, SQL/HTTP negative cases | Implemented; live acceptance pending |
| ADM-002 | Danh sách, tìm email, phân trang | ncs_platform_customers, AdministrationClient/Window | Implemented; Not Windows-Verified |
| ADM-003 | Cấp hạn đúng khách, chống trùng, ghi người thực hiện | admin_commands, helper nghiệp vụ, SQL/C#/HTTP | Implemented; live acceptance pending |
| ADM-004 | Suspend/Resume giữ hạn | helper dùng chung, cửa sổ admin | Implemented; new GUI pending |
| ADM-005 | Xem lịch sử gần nhất | ncs_platform_customer_history, HistoryList | Implemented; Not Windows-Verified |
| ADM-006 | Giữ yêu cầu khi lỗi/đóng app | AdminPendingJournal, WindowsAdminJournalProtection | Implemented; Windows DPAPI/reopen pending |
| ADM-007 | Hủy bền vững, không áp dụng lại yêu cầu đến muộn | ncs_platform_change_subscription/status, SQL/HTTP/C# | Implemented; Windows workflow pending |

Những dòng chưa được nghiệm thu live/Windows không được tính như hoàn tất toàn sản phẩm. Việc còn lại gồm key trả trước, đối soát thanh toán, hồ sơ khách, Auth khách, bảo vệ admin/MFA, support, dữ liệu/retention, vận hành/backup, cập nhật và tích hợp WhatsApp hoạt động thật. Giữ đầy đủ phạm vi ban đầu trong `docs/REQUIREMENTS.md`.

## Nguồn chính thức đã đối chiếu

- Supabase: https://supabase.com/docs/guides/auth/managing-user-data
- Supabase user metadata và Auth: https://supabase.com/docs/guides/auth/users
- PostgreSQL/RLS trên Supabase: https://supabase.com/docs/guides/database/postgres/row-level-security
- Microsoft Windows data protection: https://learn.microsoft.com/dotnet/api/system.security.cryptography.protecteddata
