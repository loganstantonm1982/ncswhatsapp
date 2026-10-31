# NCS Connect — Key trả trước v1

Ngày: 30/10/2026. Đây là một phần triển khai tiếp theo trên dự án hiện có, không phải chứng nhận sản phẩm đã sẵn sàng thương mại.

## Quy trình sử dụng

**NCS quản trị:** đăng nhập A → Administration → chọn khách → Activation keys. Trong Create / recover key, chọn Plan, số ngày được cộng, số ngày được phép kích hoạt, người được phép dùng và ghi chú đơn hàng. Nhấn Create key once. Issuing không cộng thời gian sử dụng ngay.

Mặc định key được khóa cho khách đang chọn. Bỏ chọn Only this customer can activate để phát hành key không khóa người dùng. Key không khóa là thông tin mang quyền sử dụng: ai kích hoạt hợp lệ trước sẽ sử dụng nó. Quyền quản trị NCS không liên quan đến quyền quản lý Meta App.

Copy full key sao chép toàn bộ mã. Máy chủ chỉ lưu SHA-256 của mã đã chuẩn hóa, không có chức năng lấy lại toàn bộ mã. Máy Windows giữ một bản key hiện tại được DPAPI bảo vệ, theo máy chủ, Windows profile và tài khoản NCS. Đóng/mở lại cửa sổ sẽ kiểm tra bản lưu với máy chủ mà không tự tạo key mới. Sau khi lưu/giao key an toàn, đánh dấu I have saved this key securely và chọn New key / clear saved code để xóa bản cục bộ và tạo key tiếp theo. Việc xóa bản cục bộ không thu hồi key trên máy chủ.

**Khách hàng:** Subscription → Activate key → dán key → Activate key. Khách không cần quyền Administration. Đóng cửa sổ kích hoạt để Subscription đọc lại trạng thái hiện tại từ máy chủ.

**Thu hồi:** trong Issued keys, chọn key chưa dùng, nhập nguyên nhân và chọn Revoke selected unused key. Key bị thu hồi không thể kích hoạt. Key đã dùng không thể thu hồi theo thao tác này và không bị trừ ngày. Muốn tạm ngừng một khách, dùng Suspend trong Administration như bước 47 đã kiểm tra.

## Ý nghĩa số ngày

- Subscription days: thời hạn sử dụng được cộng khi kích hoạt, 1–3650 ngày; mỗi ngày đúng 24 giờ.
- Must be activated within: hạn sử dụng key tính từ lúc tạo thành công theo giờ máy chủ, 1–3650 ngày. Đây không phải thời hạn thuê bao.
- Nếu thuê bao còn hiệu lực, cộng ngày vào thời điểm hết hạn hiện tại. Nếu đã hết hạn/chưa kích hoạt, bắt đầu từ giờ máy chủ.
- Plan của key trở thành Plan của thuê bao sau khi kích hoạt; chưa có danh mục giá, tính chênh lệch nâng/hạ gói hay chính sách thương mại được phê duyệt.
- Khách Suspended không thể dùng key để bỏ trạng thái tạm ngừng. Key chưa bị tiêu thụ. Sau Resume, người dùng phải chủ động bắt đầu một yêu cầu kích hoạt mới nếu yêu cầu cũ đã bị từ chối.
- Khi tạm ngừng, đồng hồ hết hạn vẫn chạy. Resume không tự cộng bù ngày.
- Giờ ở giao diện chuyển sang giờ địa phương để hiển thị; quyền sử dụng do máy chủ xác định.

## Mất kết nối và đóng chương trình

Trước khi gửi yêu cầu tạo hoặc kích hoạt, ứng dụng lưu bản yêu cầu bất biến được DPAPI bảo vệ dưới `%LOCALAPPDATA%\NCS\Connect\key-operations`. Không có token đăng nhập hoặc App Secret trong tệp này. File khóa và ghi tệp nguyên tử ngăn hai thao tác ghi đè một yêu cầu chưa giải quyết.

Các POST không tự gửi lại. Check / retry safely dùng lại đúng mã và ID, không sinh yêu cầu gia hạn mới. Yêu cầu kích hoạt có biên nhận riêng cho người dùng; mở lại cửa sổ sẽ đọc biên nhận trước. Cancel pending activation ghi quyết định hủy trên máy chủ khi chưa thực hiện. Nếu máy chủ đã thực hiện trước đó, nút hủy trả về kết quả thật, không giả vờ hoàn tác.

Key đã được chính khách đó dùng không cộng thêm ngày khi nhập lại, kể cả yêu cầu có ID mới. Một key không khóa chỉ được một khách dùng. Cơ sở dữ liệu khóa dòng key và ghi việc cộng ngày/tiêu thụ key/biên nhận trong cùng giao dịch. Kiểm thử SQL hiện dùng một session PostgreSQL/PGlite; chưa phải bằng chứng tải đồng thời nhiều tiến trình.

Bản yêu cầu lỗi/mất quyền hoặc bị hỏng không bị âm thầm xóa. Khi không lưu/đọc được vùng bảo vệ, chương trình không gửi yêu cầu mới. Không xóa các tệp chờ như cách chữa lỗi thông thường; trước hết kiểm tra kết quả trên máy chủ. DPAPI bảo vệ theo Windows user, không cô lập hai tài khoản NCS trước người đang toàn quyền điều khiển cùng Windows login.

## Dữ liệu và quyền

Migration mới: `supabase/migrations/202610300004_activation_keys.sql`, chạy sau 001 → 002 → 003 đã có. Chỉ chạy 004 trong lượt cập nhật này. Không chạy lại 002 riêng sau 003.

Hai bảng `ncs_private.activation_keys` và `ncs_private.key_redemption_commands` bật RLS và không cấp đọc/ghi trực tiếp cho anon, authenticated hay service_role. Các RPC mới xác định khách/nhân viên quản trị từ JWT, không nhận actor/owner tùy ý từ WPF. Quyền quản trị được kiểm tra trong database mỗi lần gọi. Metadata cho quản trị chỉ trả phần cuối của key và thông tin phát hành/sử dụng/thu hồi, không trả hash hoặc mã đầy đủ.

Key gồm 32 byte ngẫu nhiên mật mã, hiển thị `NCSC-` và tám nhóm hex. Chấp nhận khác biệt chữ hoa/thường, dấu gạch và khoảng trắng ASCII. API không đặt key trên URL. Không ghi key vào ghi chú đơn hàng, log hoặc ảnh báo cáo. Không bật ghi toàn bộ request body khi vận hành thật.

Giới hạn chống lạm dụng riêng việc kích hoạt: tối đa 20 yêu cầu mới/phút/khách ở database, kể cả gọi trực tiếp RPC. Biên nhận có sẵn vẫn đọc/gửi lại được. Giới hạn này không phải giới hạn tin nhắn WhatsApp.

## API đã định nghĩa

| Method / path | Quyền / tác dụng |
| --- | --- |
| GET /api/admin/activation-keys?after=UUID | Admin; danh sách metadata theo cursor |
| POST /api/admin/activation-keys | Admin; phát hành một key theo ID bất biến |
| POST /api/admin/activation-keys/check | Admin; chỉ kiểm tra bản yêu cầu đã lưu, không phát hành |
| POST /api/admin/activation-keys/revoke | Admin; thu hồi key chưa dùng, không hoàn tác ngày đã cấp |
| POST /api/activation-keys/redeem | Khách đã đăng nhập; kích hoạt key cho chính mình |
| POST /api/activation-keys/cancel | Khách đã đăng nhập; hủy yêu cầu chờ chưa thực hiện |
| GET /api/activation-keys/redemptions/UUID | Chỉ khách sở hữu biên nhận |

## Kiểm thử và giới hạn nghiệm thu

- 36 ca SQL mới: quyền, dữ liệu hash, deadline, dùng lại, đổi payload, sai khách, key tự do, thu hồi, hủy, tạm ngừng và giới hạn RPC.
- 32 ca .NET mới: định dạng, hợp đồng HTTP, POST một lần, xử lý phản hồi, file mã hóa/khóa/hỏng và phục hồi bản yêu cầu. Hai ca DPAPI native bổ sung chỉ chạy trên Windows; chưa chạy trong môi trường Linux này.
- 34 ca HTTP với ASP.NET Core thật, JWT ký RSA và HTTPS fixture có CA chỉ được tiến trình kiểm thử tin cậy. Database của nhóm HTTP là fixture; logic SQL được nhóm SQL kiểm chứng riêng. Không tắt kiểm tra TLS.
- Hồi quy: Core 42 (bộ nội bộ, không thay bộ 26 ca đã được người dùng chạy); subscription client 11; admin client 22; SQL core 22, subscription 31, admin 27 sau đủ bốn migration. Các báo cáo đều ghi phạm vi riêng.
- API và Core biên dịch thực .NET 10. API trong môi trường offline dùng source thực và DLL dependency cố định sẵn có, không thay csproj chính.
- XAML parse và resource EN/Chinese được kiểm tra; Roslyn C# 14 kiểm tra cú pháp WPF. Chưa có WindowsDesktop reference pack để biên dịch/điều khiển giao diện mới trên Linux.
- **Not Windows-Verified đối với giao diện key mới và DPAPI trong luồng key.** Không suy diễn từ WPF Administration cũ đã đạt 45–48 sang giao diện key mới.

Chạy kiểm thử .NET trên Windows bằng CMD, một dòng:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && dotnet run --project "tests\Ncs.Connect.Key.Tests\Ncs.Connect.Key.Tests.csproj" -c Release -- .
```

Trên Windows, khi không có lỗi, bộ mới có 34 PASS gồm hai ca DPAPI native; trên Linux có 32 PASS và hai SKIP. Chạy lại test trên thư mục đã cài đầy đủ bản vá. Python HTTP cần thư viện cryptography, các test SQL cần PGlite theo package.json; đây là công cụ phát triển, không phải dependency mới của WPF.

## Các việc chưa có

Đây là cấp quyền thuê bao trả trước, chưa có cổng thanh toán, đối soát, hóa đơn, đại lý, tạo hàng loạt, kho bí mật đa thiết bị, MFA bắt buộc hoặc danh mục gói/giá chính thức. Thông tin thanh toán không được xác nhận tự động khi phát hành key. Không tự trừ tiền hoặc gửi key qua email/WhatsApp. Meta API/webhook thật còn chưa nghiệm thu; key NCS không thay đổi quyền hay tình trạng Meta.

Nguồn kỹ thuật đối chiếu: https://learn.microsoft.com/dotnet/api/system.security.cryptography.randomnumbergenerator.getbytes ; https://www.postgresql.org/docs/16/functions-binarystring.html ; https://supabase.com/docs/guides/database/functions .
