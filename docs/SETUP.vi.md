# NCS Connect — thiết lập GitHub, Supabase và máy chủ

Ngày 27/10/2026. Hướng dẫn dành cho source 0.1.0; các bước dùng tài khoản thật phải được kiểm tra trên môi trường phát triển trước. Chưa có repository được xuất bản, Supabase project được cấu hình hay dịch vụ được triển khai thay người dùng.

## 1. GitHub: lưu và bàn giao mã nguồn

Đăng nhập Supabase bằng GitHub không đồng nghĩa source NCS Connect đã ở GitHub. GitHub lưu mã; Supabase lưu danh tính và dữ liệu của ứng dụng.

1. Cài GitHub Desktop từ nguồn chính thức và đăng nhập tài khoản của bạn.
2. Giải nén source vào một thư mục làm việc ổn định, mở thư mục chứa `NCS.Connect.sln`.
3. Trong GitHub Desktop, chọn **File → Add Local Repository**. Nếu thư mục chưa là Git repository, dùng tùy chọn tạo repository tại chính thư mục source. Kiểm tra lại vị trí, tránh tạo thêm một lớp thư mục rỗng.
4. Xem danh sách file thay đổi. Không được có mật khẩu máy chủ, Meta Access Token/App Secret, `.env`, database dump, certificate private key hoặc dữ liệu hội thoại thật. `.gitignore` đã loại các dạng cấu hình và build thông thường, nhưng không thể nhận ra mọi bí mật được dán vào file tùy ý.
5. Commit với mô tả rõ, ví dụ `Initial development source; Windows verification pending`.
6. Chọn **Publish repository**, giữ **Keep this code private**. Mời đúng GitHub account của cộng tác viên qua Settings → Collaborators; không gửi mật khẩu tài khoản.
7. Mỗi thay đổi: xem diff → commit → push. Mỗi mốc: chạy kiểm thử, cập nhật `PROJECT_STATE.md`, tạo tag/release phù hợp. Chỉ push source và tài liệu, không push credentials.

Nếu bí mật đã vào Git history, xóa dòng trong commit mới là chưa đủ: thu hồi/thay bí mật, xử lý lịch sử và các bản sao liên quan. Các credentials từng được chia sẻ trong chat không được đóng gói trong source này.

## 2. Supabase: bước tiếp theo sau khi đăng nhập bằng GitHub

Nếu bạn mới chỉ dùng GitHub để đăng nhập Supabase, hãy tạo một **development project** riêng cho NCS Connect. Không áp dụng migration vào database đang phục vụ sản phẩm khác.

1. Tạo project, chọn region phù hợp vị trí máy chủ và khách sử dụng, đặt database password mạnh và giữ riêng.
2. Đợi project sẵn sàng. Ghi Project URL và **publishable key**. Backend công bố hai giá trị này cho WPF; chúng không phải quyền quản trị database.
3. Lấy **secret key** hiện hành cho backend. Source này yêu cầu `sb_publishable_…` và `sb_secret_…`. Không dùng secret key trong WPF, GitHub hay ticket hỗ trợ.
4. Trong Auth, dùng khóa ký JWT bất đối xứng được Supabase hỗ trợ (ES256/RS256). Source xác minh issuer, audience, chữ ký và thời hạn qua JWKS. Nó không chấp nhận dự án chỉ dùng token HS256 cũ; hãy cấu hình signing-key phù hợp trước pilot.
5. Mở SQL Editor, đọc migration rồi áp dụng `supabase/migrations/202610270001_initial.sql` **một lần** vào development project. Đây chưa là công cụ migration tự động có lịch sử; không chạy lại tùy ý. Schema có bảng riêng, owner RLS và service RPC hạn chế quyền.
6. Tạo một pilot user trong Authentication → Users bằng email bạn kiểm soát. UI hiện hỗ trợ đăng nhập, chưa có luồng tự đăng ký/quên mật khẩu. Cấu hình email xác minh/SMTP và recovery cần hoàn thiện trước khi cho khách tự đăng ký.
7. Tạo hai pilot user riêng để kiểm tra cách ly dữ liệu, kể cả khi gọi API bằng ID biết trước.

NCS Admin, Customers, Subscriptions, License Keys và Payments chưa có trong migration này. Không sửa trực tiếp trường hết hạn tưởng tượng trong Dashboard để coi đã có hệ thống thu phí.

## 3. Máy chủ Ubuntu và địa chỉ HTTPS

WPF là giao diện khách, nhưng nhận tin WhatsApp cần Webhook ở máy chủ hoạt động ngay cả khi WPF tắt. Bạn không cần website bán hàng để chạy inbox; vẫn cần một hostname HTTPS cho backend và các URL chính sách được yêu cầu trong luồng tích hợp Meta.

Phiên phát triển hiện không kết nối được SSH tới máy chủ đã cung cấp vì đường mạng của môi trường làm việc trả `Network is unreachable`. Chưa đăng nhập, chưa kiểm tra CPU/RAM/ổ đĩa/cổng và chưa thay đổi máy chủ. Không có kết quả benchmark 5.000–10.000 người dùng.

Để kiểm tra trên chính máy chủ, sau khi đưa source vào một thư mục bạn chọn:

```bash
bash deploy/inspect-server.sh
```

Script chỉ đọc OS, CPU, bộ nhớ, ổ đĩa và cổng đang nghe; không cài Docker, chỉnh SSH, tường lửa hoặc dừng dịch vụ. Khi chia sẻ kết quả, có thể ẩn hostname/IP nội bộ nếu cần.

Trước pilot, kiểm tra tương thích .NET 10 với OS/CPU thực tế. Đừng dựa riêng số lượng core. Một cấu hình khởi điểm để dự trù cho **pilot nhỏ** có thể là CPU hiện đại 4 vCPU, RAM 8 GB, SSD 80 GB, với database ở Supabase; đây là ngân sách kỹ thuật ban đầu, không phải phép đo sức chứa. Media, người online, lưu lượng giờ cao điểm và mức lưu giữ có thể làm nhu cầu tăng mạnh.

### Cấu hình template Docker/Caddy

Đây là template chưa được chạy Docker trong phiên hiện tại. Cần người quản trị kiểm tra Docker/Compose, DNS và các dịch vụ đang dùng cổng 80/443. Không ghi đè dịch vụ đang chạy.

1. Trỏ hostname API do bạn sở hữu tới máy chủ. Ghi hostname thực, không sao chép `api.example.com` làm địa chỉ dùng thật.
2. Từ thư mục chứa solution, tạo cấu hình riêng:

```bash
cp deploy/.env.example deploy/.env
chmod 600 deploy/.env
```

3. Sửa `deploy/.env` bằng editor, điền URL/key của development Supabase. Không dán chúng vào chat. Tạo khóa AES 32 byte dùng riêng server:

```bash
openssl rand -base64 32
```

Giữ khóa này riêng và có bản sao an toàn. Nó dùng giải mã Meta token/App Secret trong database. Không thay ngẫu nhiên sau mỗi lần restart; mất khóa thì bản backup database không tự khôi phục được credentials.

4. Điền `API_HOSTNAME`, `ACME_EMAIL` và `Public__BaseUrl` tương ứng. Kiểm tra DNS/cổng rồi mới chạy template:

```bash
docker compose --env-file deploy/.env -f deploy/compose.yaml up --build -d
docker compose --env-file deploy/.env -f deploy/compose.yaml ps
```

Chỉ Caddy công khai 80/443; API dùng mạng nội bộ container, database nằm ở Supabase. Template không cấu hình database công khai trên server. Trước production, pin digest image, bổ sung backup/restore, readiness và cảnh báo; không xem container đang `up` là chứng minh Meta/Auth hoạt động.

5. Từ một máy khác, kiểm tra `https://<hostname-thực>/health/live`. Endpoint này chỉ chứng minh tiến trình trả HTTP, không kiểm chứng database hoặc Webhook. Sau đó mở WPF và nhập hostname backend.

## 4. Kết nối WhatsApp thật một cách có kiểm soát

Với source hiện tại, nhập tên kênh, Meta App ID/App Secret, WABA ID, Phone Number ID và Access Token trong cửa sổ Connect. Đây là kết nối WhatsApp Business Platform API, không phải đăng nhập WhatsApp cá nhân bằng mật khẩu/QR.

Chương trình kiểm tra token thuộc App và số thuộc WABA bằng request đọc. Kiểm tra `App subscribed` chỉ cho biết quan hệ subscription có tồn tại, **không xác nhận callback đang trỏ về NCS**. Sau khi nối thành công, mở Webhook Setup để xem callback theo App và verify token.

Chỉ người có quyền Meta App mới có thể cấu hình callback, verify token và trường nhận sự kiện. Nếu App đang dùng IMX hoặc nhà cung cấp khác, kiểm tra việc thay callback có ảnh hưởng dịch vụ hiện có trước; source không tự ghi đè subscription. Token có quyền gửi tin không tự đồng nghĩa có quyền quản trị App/Webhook.

Trong chế độ BYO-App ban đầu, một App do khách kiểm soát chỉ thuộc một tài khoản NCS. Khách đó có thể nối nhiều số/App của chính họ. Nếu cùng một App được nhà cung cấp bán cho nhiều khách khác nhau, cần thiết kế onboarding/trust phù hợp; không bỏ kiểm tra owner chỉ để cho đăng ký chung.

### Bài kiểm tra end-to-end trước pilot

1. Đăng nhập user A, nối một số được phép; xác minh callback tới NCS.
2. Từ một số nhận thử có đồng ý, gửi tin vào số doanh nghiệp.
3. Kiểm tra Webhook tới backend, bản ghi receipt và tin được lưu, hội thoại hiện trên WPF.
4. Gửi một phản hồi văn bản trong cửa sổ cho phép; kiểm tra message ID và trạng thái thực nhận ở số nhận.
5. Tắt/mở WPF; lịch sử vẫn nằm ở server, đăng nhập lại đọc được.
6. User B không đọc/xem/gửi vào hội thoại của A qua WPF, API, RPC và realtime.
7. Phát lại Webhook hoặc cùng request xếp hàng không tạo tin trùng; trường hợp gửi chưa rõ kết quả không tự gửi lại.
8. Ngắt kết nối giữ lịch sử; xác minh không làm mất kết nối của khách khác.

Các bước trên **chưa được thực hiện với tài khoản thật trong phiên này**. Không có tin nhắn thử được gửi bằng credentials trong chat.

## 5. Từ pilot tới thu phí

Làm theo `COMMERCIAL_GUIDE.vi.md`: tài khoản + subscription là chính, key trả trước là cách cấp quyền. Bổ sung Admin/Customers/License/Billing, kiểm quyền ở API lẫn worker và kiểm thử chống gia hạn lặp trước khi bán. Giá, thời gian trial, chính sách lưu dữ liệu và điều kiện thiết bị cần chủ sản phẩm xác nhận.

## Tài liệu chính thức

- GitHub Desktop: https://docs.github.com/en/desktop/adding-and-cloning-repositories/adding-an-existing-project-to-github-using-github-desktop
- Supabase API keys: https://supabase.com/docs/guides/getting-started/api-keys
- Supabase signing keys: https://supabase.com/docs/guides/auth/signing-keys
- Supabase email/password: https://supabase.com/docs/guides/auth/passwords
- Supabase RLS: https://supabase.com/docs/guides/database/postgres/row-level-security
- .NET Windows requirements: https://learn.microsoft.com/en-us/dotnet/core/install/windows
- WhatsApp policy: https://whatsappbusiness.com/policy/
