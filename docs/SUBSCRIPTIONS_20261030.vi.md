# NCS Connect — Thuê bao v1, ngày 30/10/2026

Đây là bản cập nhật mã nguồn cho dự án NCS Connect đang sử dụng. Có cơ chế cấp/gia hạn/tạm khóa thủ công, trang xem thuê bao WPF và kiểm quyền phía máy chủ. Chưa phải bản thương mại hoàn chỉnh: key trả trước, thanh toán, giao diện quản trị khách mua, đăng ký/khôi phục mật khẩu và vận hành Production còn phải triển khai.

## Tình trạng trước cập nhật đã được xác nhận

- Người dùng đã chạy 26/26 kiểm thử C# trên Windows.
- Bước 27–28: hai tài khoản A/B có danh sách kết nối riêng; A vẫn thấy Gabriela sau khi đăng nhập lại.
- Bước 29–30: kiểm tra trực tiếp API và Supabase đạt 9/9, `COMPLETE=True`. Lượt mới nhất có báo cáo `read-isolation-20261030-031003-513.json` theo log người dùng gửi.
- `--live --show-password` đã hiển thị mật khẩu đúng trên CMD. Không cần kiểm tra lại việc nhập mật khẩu.
- Chín kiểm tra này chứng minh phạm vi quyền đọc đã kiểm tra. Chưa chứng minh cách ly hội thoại có dữ liệu thực, quyền ghi toàn bộ, vận hành nhiều máy chủ hay tải 10.000 người dùng.
- Meta hiện trả `API access blocked`; chưa xác định được nguyên nhân chính xác. Không có tài khoản Facebook quản lý App và không có phương án nhờ chủ App. Nhánh này đang dừng, không lặp lại yêu cầu cung cấp tài khoản Facebook. Chưa nghiệm thu gửi/nhận tin thật.

## Nội dung đã triển khai

| Thành phần | Chức năng thực tế |
|---|---|
| `public.ncs_subscriptions` | Một kỳ hạn cho mỗi Auth user; RLS chỉ cho người đó đọc, khách không được tự ghi |
| `ncs_my_subscription()` | Tự xác định người gọi bằng JWT; trả trạng thái, thời hạn, giờ máy chủ và quyền gửi/kết nối |
| `ncs_admin_grant_subscription` | Service-only; cấp/gia hạn số ngày, ghi audit, chống cộng lại cùng request UUID |
| `ncs_admin_set_subscription_suspended` | Service-only; tạm khóa/mở khóa rõ ràng, giữ nguyên thời hạn |
| `GET /api/subscription` | Endpoint đã xác thực; giữ JWT của khách khi gọi RPC để xác định đúng người |
| `Subscription` / `订阅` trên WPF | Xem trạng thái, gói, thời hạn, giờ máy chủ; nút Refresh và Close, nội dung có xuống dòng/cuộn |
| Kết nối mới | API kiểm quyền trước khi gọi Meta; RPC đăng ký kiểm tra lại trước khi ghi dữ liệu |
| Xếp hàng gửi | RPC kiểm quyền bằng đồng hồ cơ sở dữ liệu; gọi thẳng Supabase cũng phải qua kiểm tra |
| Gửi từ worker | Kiểm tra lúc claim, rồi kiểm tra lại trước lời gọi Meta; tin không đủ quyền được đánh dấu thất bại, không tự gửi sau khi gia hạn |

### Quy tắc hiện tại

1. Không tự cấp trial hoặc gói trả phí khi chạy migration. Chưa chốt giá hoặc chính sách bán hàng.
2. `not_started` = chưa được cấp hạn; `active` = còn hạn; `expired` = hết hạn; `suspended` = bị tạm khóa.
3. Gia hạn khi còn hạn: nối từ hạn hiện tại. Gia hạn sau khi hết hạn: tính từ thời điểm máy chủ cấp.
4. Một ngày là đúng 24 giờ; thời điểm lưu theo PostgreSQL `timestamptz`. Không dựa vào đồng hồ Windows. Giới hạn kỹ thuật mỗi lần cấp là 1–3.650 ngày, không phải quy định gói bán.
5. Khi tạm khóa, thời hạn vẫn tiếp tục trôi; việc gia hạn không tự gỡ khóa. Chỉ thao tác mở khóa riêng mới làm việc đó.
6. Chưa kích hoạt/hết hạn/tạm khóa: vẫn đăng nhập và đọc dữ liệu đã lưu, đọc cấu hình webhook của mình, hoặc chủ động ngắt kết nối. Kết nối mới và tin gửi mới bị chặn.
7. Nhận/lưu webhook không bị dừng bởi hạn thuê bao trong bản phát triển này. Chính sách lưu giữ, xóa và chi phí khi hết hạn phải được hoàn thiện trước khi bán dịch vụ.
8. Yêu cầu gửi trùng đã có bản ghi được trả lại để khách biết kết quả trước đó; không tạo tin mới dù kỳ hạn vừa hết. Tin đã thất bại vì kỳ hạn không tự gửi lại sau khi gia hạn.
9. Tin đã bắt đầu gửi qua mạng không thể bị thu hồi chỉ vì có thao tác tạm khóa sau đó. Kiểm tra cuối được thực hiện ngay trước lời gọi gửi; không tuyên bố hai hệ thống có cùng một giao dịch nguyên tử.
10. Gói còn hạn không bảo đảm Meta khả dụng và không thay thế cửa sổ trả lời 24 giờ hoặc quyền WhatsApp hợp lệ.

## Áp dụng theo quy trình hai bước

### Bước 31 — Cập nhật mã nguồn

Đóng NCS Connect, dừng API bằng Ctrl+C, dừng Debug trong Visual Studio. Tải ZIP bản cập nhật vào Downloads. Mở CMD tại thư mục dự án, giải nén ZIP rồi gọi `Install.cmd` như hướng dẫn trong cuộc trò chuyện.

Installer kiểm tra đúng dự án và phiên bản xử lý mạng trước khi sao chép, sao lưu tất cả tệp sẽ ghi đè vào `validation\backups\subscriptions-v1-...`. Không chỉnh user-secrets, token, settings người dùng, hoặc ghi đè `DesktopClient.cs` và bộ 26 kiểm thử của bạn. `files.txt` là danh sách chính xác các tệp cập nhật.

Điều kiện đạt: hiện `SOURCE UPDATE COMPLETE`, có đường dẫn backup và có tệp migration mới. Chưa chạy lại API ở bước này.

### Bước 32 — Áp dụng migration bổ sung

Mở `supabase\migrations\202610300002_subscriptions.sql`. Trong project Supabase **WhatsApp**, vào SQL Editor, tạo query mới, dán toàn bộ nội dung tệp rồi Run.

Đây là migration bổ sung sau `202610270001_initial.sql`; không cần chạy lại migration ban đầu. Lệnh tự bật RLS cho bảng thuê bao và giữ dữ liệu kết nối, hội thoại, tin nhắn. Có thể chạy lại cùng migration mà không cấp thêm ngày hoặc xóa kỳ hạn hiện có.

Điều kiện đạt: một hàng kết quả có `component = subscriptions-v1`, `rls_enabled = true`, `customer_status_ready = true`, `dispatch_check_ready = true`. Nếu lỗi, gửi nguyên thông báo lỗi và chưa làm bước tiếp.

Sau khi người dùng xác nhận hai bước trên, bước tiếp mới là build/chạy trên Windows, xem trạng thái chưa kích hoạt và cấp kỳ hạn thử nghiệm có chủ đích. Không cấp hạn chỉ bằng việc xác nhận đã chạy migration.

## Quản trị thủ công bằng SQL Editor (giai đoạn phát triển)

Chức năng quản trị hiện chỉ dùng từ SQL Editor/backend tin cậy; WPF khách không cần và không được nhận Supabase secret key. Chưa có endpoint quản trị công khai hay nút quản trị khách hàng.

Các tệp mẫu trong `supabase/admin` có chỗ trống bắt buộc thay trước khi chạy. Mã `development` và 30 ngày là ví dụ kiểm thử, không phải gói giá hoặc trial tự động đã bán cho khách.

- Lấy UID người cần cấp từ Supabase Authentication → Users.
- Tạo một request UUID bằng `select gen_random_uuid();` và lưu lại cho giao dịch đang làm. Dùng lại UUID đó nếu thử lại chính giao dịch ấy. Giao dịch gia hạn thật sự khác phải có UUID khác.
- Điền UID, UUID, số ngày, mã gói và ghi chú vào mẫu cấp hạn. Không đặt mật khẩu, token hoặc App Secret vào ghi chú.
- `applied=true` nghĩa là giao dịch mới đã được ghi; `applied=false` nghĩa là yêu cầu ấy đã được áp dụng trước đó. Snapshot trả kèm luôn phản ánh trạng thái hiện tại.
- Cấp thêm ngày cho người bị tạm khóa trả `SUBSCRIPTION_SUSPENDED`. Dùng mẫu mở khóa riêng nếu quyết định mở lại; không đổi request UUID chỉ để vượt lỗi.
- Quyền quản trị ở bước này là quyền SQL/backend. Không dùng `user_metadata` do khách tự sửa để nhận diện admin.

## Build và kiểm thử

Các lệnh sau là CMD, mỗi lệnh một dòng. Chỉ chạy theo bước đang được hướng dẫn, sau khi migration đã thành công.

Build toàn solution trên Windows:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && dotnet build "NCS.Connect.sln" -c Release --no-incremental
```

Bộ kiểm thử thuê bao mới, tách biệt với bộ 26 kiểm thử hiện có:

```cmd
cd /d "C:\Users\vdnyt\Downloads\NCS_Connect" && dotnet run --project "tests\Ncs.Connect.Subscription.Tests\Ncs.Connect.Subscription.Tests.csproj" -c Release -- .
```

Kiểm thử SQL dùng Node/PGlite đã ghim trong `tests/sql/package.json`: sau khi cài dependency, chạy `node subscriptions.mjs` tại thư mục đó. Kiểm thử HTTP bổ sung cần Python `cryptography` và API đã build; gọi `tests/subscriptions-http.py` với root project và đường dẫn dotnet. Đây là công cụ cho người phát triển; không là thành phần cần có để chạy WPF.

### Bằng chứng trong môi trường soạn mã

- 31 ca PostgreSQL/PGlite cho migration và cơ chế quyền thuê bao.
- 11 ca .NET cho đọc trạng thái, dữ liệu lỗi, hủy thao tác và yêu cầu đăng nhập.
- 13 ca HTTP trên ASP.NET Core thật, JWT RSA thật, kết nối TLS tới fixture cục bộ có xác minh chứng chỉ.
- 42 ca Core và 22 ca SQL nền tảng vẫn đạt. Bộ 42 ca là bộ mở rộng nội bộ có NetworkRecoveryCases; patch này không thay bộ 26 ca người dùng đã nghiệm thu.
- Source Core build 0 cảnh báo/lỗi. Toàn source API được biên dịch bằng một project xác minh riêng, dùng DLL dependency đúng phiên bản từ bản build nền tảng đã có; không thêm stub. Việc restore/build csproj API gốc trên môi trường này chưa được xác minh lại do cache NuGet không còn đầy đủ.
- WPF mới đã kiểm tra cấu trúc XAML và đường gọi source; **Not Windows-Verified**. Chưa build WPF bản mới tại đây vì không có WindowsDesktop reference pack; chưa nghiệm thu thao tác, kích thước, ngôn ngữ hoặc DPI trên Windows.
- Không chạy kiểm thử trên Supabase thật của người dùng, không gọi Meta, không gửi tin thật. PGlite một session không chứng minh được nhiều worker, nhiều transaction đồng thời hoặc mức tải sản phẩm.

Không cộng các con số trên thành một chứng nhận sản phẩm thương mại. Báo cáo JSON ghi rõ phạm vi của từng bộ kiểm thử.

## Việc còn lại

Nghiệm thu cập nhật này trên Windows/Supabase dev; sau đó triển khai quản trị khách mua, key trả trước, đối soát thanh toán, tài khoản khách, cập nhật phần mềm và vận hành máy chủ. Giữ nguyên yêu cầu hoàn thành sản phẩm lâu dài. Gửi/nhận WhatsApp thật vẫn cần một tích hợp được phép và đang hoạt động; kết quả API A/B và thuê bao không thay thế nghiệm thu đó.
