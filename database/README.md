# Cơ Sở Dữ Liệu DormFix (Database Guide)

Thư mục này chứa kịch bản khởi tạo lược đồ cơ sở dữ liệu (DDL) đầy đủ **26 bảng** tương ứng với Entity Framework Core Migrations của hệ thống **DormFix** cùng dữ liệu danh mục phi cá nhân (`buildings`, `rooms`, `equipment_categories`, `triage_keywords`).

> [!IMPORTANT]
> **Chính sách bảo mật dữ liệu:** Repository công khai **không lưu trữ** tài khoản người dùng (`users`), mật khẩu, khóa bí mật (`Jwt:SecretKey`, `SePay:WebhookApiKey`, `MicrosoftAuth:ClientSecret`), hay dữ liệu cá nhân của sinh viên (CCCD, ngày sinh, số điện thoại, thông tin phụ huynh). Các tệp `*.db` cục bộ và `.env` đều được loại trừ trong `.gitignore`.

---

## Các Tệp Trong Thư Mục `database/`

1. **`schema_sqlserver.sql`** (Microsoft SQL Server / Azure SQL):
   - Sinh trực tiếp từ EF Core Migrations (`__EFMigrationsHistory` + 26 bảng nghiệp vụ: KTX, sự cố, SOS, cư trú, điện nước, hóa đơn, giao dịch SePay, nhà xe MPS, thông báo vận hành).
   - Nạp sẵn dữ liệu danh mục phi cá nhân: 11 tòa nhà (`A1`–`A11`), 178 phòng từ `residency-topology.json`, danh mục thiết bị và từ khóa phân loại khẩn cấp.
2. **`schema_postgresql.sql`** (PostgreSQL):
   - Lược đồ 26 bảng tương đương cho PostgreSQL cùng dữ liệu danh mục phi cá nhân (không chứa tài khoản hay dữ liệu cá nhân).
3. **`docker-compose.yml` & `.env.example`**:
   - Cấu hình chạy PostgreSQL + pgAdmin cục bộ bằng biến môi trường trong `database/.env` (sao chép từ `.env.example` và đặt mật khẩu mạnh trước khi chạy).
4. **`verify_db.py`**:
   - Kiểm tra nhanh cấu trúc bảng và thống kê tòa/phòng trên tệp `dormfix.db` cục bộ (nếu có) mà không xuất thông tin cá nhân.

---

## Cấp Tài Khoản Khởi Tạo & Cấu Hình Bảo Mật Khi Triển Khai

- **Tài khoản Quản trị / Quản sinh / Nhà xe đầu tiên:** Cấu hình qua biến môi trường khi khởi chạy API (`Bootstrap:WardenLoginCode`, `Bootstrap:WardenPassword`, `Bootstrap:ParkingStaffLoginCode`, `Bootstrap:ParkingStaffPassword`). Hệ thống sẽ tự băm mật khẩu bằng PBKDF2 và yêu cầu đổi mật khẩu ở lần đăng nhập đầu tiên.
- **Tài khoản Sinh viên:** Được đồng bộ an toàn qua tính năng Import danh sách cư trú (khi `Security:CredentialIssuanceApproved=true`) hoặc xác thực qua Microsoft Entra ID SSO (`MicrosoftAuth:*`).
- **Cấu hình bí mật cục bộ (Local Development):** Tạo tệp `src/DormFix.Api/appsettings.Local.json` (đã nằm trong `.gitignore`) hoặc dùng `dotnet user-secrets` / biến môi trường để lưu chuỗi kết nối DB, khóa SePay và cấu hình phát triển mà không đưa lên Git.
