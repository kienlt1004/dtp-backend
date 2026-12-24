---
phase: 1
title: "Bảo mật"
status: completed
priority: P1
effort: ""
dependencies: []
---

# Phase 1: Bảo mật

Nhánh: `fix/security-hardening`

## Goal
Chặn truy cập trái quyền, gỡ khóa bí mật khỏi code và dựng bộ test làm nền cho các phase sau.

## Cần có trước
Docker Desktop đang chạy (Testcontainers).

## Tasks & Steps

- [x] **1.1 Bộ test**
  - Create: `tests/Api.IntegrationTests/Api.IntegrationTests.csproj`; thêm vào `dtp-backend.sln`.
  - MySQL, Redis, RabbitMQ thật bằng Testcontainers; giả lập PayOS, `IFcmService`, `ICloudinaryService`.
  - `Api/Program.cs` nạp cấu hình từ DB lúc khởi động, nên fixture phải chạy migration trước khi tạo host.
- [x] **1.2 Dữ liệu mẫu**
  - Modify: `Infrastructure/DataModelConfig/WalletConfiguration.cs`, `VoucherConfiguration.cs`, `UserConfiguration.cs`, `CategoryConfiguration.cs`, `CompanyConfiguration.cs`, `DestinationConfiguration.cs` (cùng thư mục).
  - Thay `Guid.NewGuid()`/`DateTime.Now` bằng đúng giá trị trong `Infrastructure/Migrations/DtpDbContextModelSnapshot.cs`. Password hash cũng đổi mỗi lần chạy, nên phải cố định hoặc bỏ khỏi seed.
  - Bỏ mật khẩu mặc định khỏi code; tạo admin đầu tiên từ cấu hình. Migration không được xóa user admin đang tồn tại (ví bị xóa cascade theo user).
  - Kiểm tra: tạo migration thử phải rỗng, rồi bỏ migration thử đó.
- [x] **1.3 Khóa bí mật**
  - Modify: `Api/appsettings.json`, `Application/DependencyInjection.cs` (RabbitMQ đang viết cứng), `Infrastructure/Contexts/AppDbContextFactory.cs` (chuỗi kết nối trong comment).
  - Đọc từ biến môi trường hoặc user-secrets; thiếu thì dừng khi khởi động với tên cấu hình bị thiếu.
  - **Người dùng tự làm:** đổi khóa JWT, PayOS, Cloudinary, DB, Redis, RabbitMQ. Xóa khỏi file không đủ vì khóa đã vào lịch sử git.
- [x] **1.4 Quyền tour và công ty**
  - Modify: `Api/Controllers/TourController.cs`, `Api/Controllers/CompanyController.cs`, các handler trong `Application/Features/Tour/Commands/`, `Application/Features/Company/Commands/`.
  - API ghi của tour: đúng vai trò và `tour.CompanyId` khớp công ty người gọi; admin được qua. Báo cáo admin chỉ cho admin.
  - Xóa công ty chỉ cho admin; chỉ admin đổi `CommissionRate`.
  - Giữ đăng ký công ty cho khách, thêm giới hạn tần suất; bỏ qua hoa hồng do khách gửi.
- [x] **1.5 Người dùng**
  - Modify: `Application/Features/Users/Commands/UpdateProfile.cs`, `DeleteUser.cs`, `CreateUser.cs`, `Api/Controllers/UserController.cs`, `Infrastructure/Repositories/Persistence/UserRepository.cs`, `Infrastructure/Repositories/Persistence/CompanyRepository.cs`.
  - Chỉ sửa hồ sơ của mình (admin được sửa người khác); đổi email phải xác nhận lại.
  - `GET /api/user/{id}` và xóa user: chính chủ hoặc quản lý đúng phạm vi.
  - Operator chỉ tạo nhân viên cho công ty mình, không lấy `CompanyId` từ body.
  - Thay mật khẩu mặc định bằng link đặt mật khẩu. Message `UserCreated` đang có `DefaultPassword`: phối hợp với dịch vụ gửi email trước khi bỏ trường này.
- [x] **1.6 Đăng nhập và phiên**
  - Modify: `Infrastructure/Services/AuthenticationService.cs`, `JwtTokenService.cs`, `UserContextService.cs`, `Api/Controllers/AuthenticationController.cs`, `Api/Middlewares/JwtBlacklistMiddleware.cs`.
  - Kiểm tra `IsActive` khi đăng nhập và làm mới; bật khóa tạm khi sai nhiều lần; giới hạn tần suất.
  - Bỏ `[Authorize]` ở refresh; xử lý trường hợp không có access token; lưu refresh token dạng băm, tra trực tiếp thay vì quét Redis.
  - `GetCompanyId()` trả null khi claim rỗng (hiện `Guid.Parse` lỗi với user không có công ty).
  - Token hỏng trả 401.
- [x] **1.7 OTP rút tiền**
  - Modify: `Application/Features/Wallet/Commands/OtpUserConfig.cs`, `Api/Controllers/WalletController.cs`, `Api/Filters/OtpAuthorizeFilter.cs`.
  - Trả QR dạng `data:image/png;base64,...`, không tải lên Cloudinary. Tạo khóa mới phải có OTP cũ; mỗi mã OTP chỉ dùng một lần.
  - Xóa QR cũ trên Cloudinary và DB, đặt lại mọi khóa OTP. Việc xóa cần người dùng xác nhận trước.
- [x] **1.8 Thông báo đúng người**
  - Modify: `Application/Contracts/Firebase/IFcmService.cs`, `Infrastructure/Services/FcmService.cs` và 3 nơi gọi: `Application/Features/Order/DomainEvents/OrderPaidHandler.cs`, `OrderCanceledHandler.cs`, `Application/Features/Company/Commands/CreateCompany.cs`.
  - Gửi theo userId hoặc vai trò. Lỗi gửi thông báo không được làm hỏng thanh toán.
- [x] **1.9 Bề mặt còn lại**
  - `Api/Program.cs`: Hangfire chỉ cho admin; Swagger và OData route debug chỉ ở môi trường phát triển.
  - `Infrastructure/DependencyInjection.cs`: CORS theo danh sách cấu hình.
  - `Api/Middlewares/ErrorHandlingMiddleware.cs`: không trả stack trace.
  - `Application/Features/FeedbackRating/`: ẩn email; chỉ đánh giá đơn của mình, đã hoàn tất, sao 1-5; danh sách feedback cần quyền quản lý.
  - `Api/Controllers/MediaController.cs`: kiểm tra loại, dung lượng, số file; tên file do server tạo.
  - `Api/Controllers/BasketController.cs`: bắt buộc đăng nhập.
- [x] **1.10 CI**
  - Modify: `.github/workflows/dotnet-dev.yml`.
  - Chạy build và test cho PR vào `master` và `dev`; chỉ đăng nhập Docker Hub và đẩy image khi push, không đẩy khi PR.

## Thay đổi ảnh hưởng client
- API sửa tour cần token. QR OTP đổi từ URL sang `data:image`. Người dùng đăng nhập lại một lần. CORS chỉ nhận domain đã khai báo.

## Verification
- `dotnet test dtp-backend.sln`
- Xong khi: mỗi API ghi có test cho khách vãng lai, sai vai trò, khác công ty; công cụ quét không thấy khóa trong code hiện tại; migration thử rỗng.

## Rủi ro
| Dấu hiệu | Phản ứng |
|---|---|
| Migration thử vẫn có thao tác seed | Dừng, đối chiếu lại snapshot; không áp dụng |
| Mobile không hiển thị được QR `data:image` | Thêm định dạng ảnh PNG trực tiếp có xác thực, không quay lại URL công khai |
| Client gọi API tour không kèm token | Phối hợp phát hành client trước khi triển khai |

## Kết quả (2026-12-23)
- 178/178 test đạt trên MySQL, Redis, RabbitMQ trong container.
- Bổ sung ngoài plan: chỉ gửi link xác nhận tới địa chỉ đã khai báo (`ConfirmUrlPolicy`); migration `FixSystemSettingValue`.
- Còn lại cho người dùng: đổi mọi khóa từng nằm trong lịch sử git.
- Chưa kiểm chứng: workflow trên GitHub, build image Docker, Cloudinary, Firebase và PayOS thật.
