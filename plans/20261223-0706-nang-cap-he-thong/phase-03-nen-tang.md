---
phase: 3
title: "Nền tảng"
status: completed
priority: P2
effort: ""
dependencies: [2]
---

# Phase 3: Nền tảng

Nhánh: `feat/platform-upgrade`

## Goal
Chạy trên .NET còn được hỗ trợ, sự kiện không mất, lỗi và log đủ rõ để vận hành.

## Cần có trước
.NET 10 SDK (máy hiện có 8.0.413 và 9.0.304).

## Tasks & Steps

- [x] **3.1 .NET 10**
  - Modify: `global.json`, 4 file `.csproj`, `Api/Dockerfile`, `.github/workflows/dotnet-dev.yml`.
  - `MySql.EntityFrameworkCore` đã có bản 10 ổn định. OData 10 vẫn là preview: giữ 9.x. [UNVERIFIED] OData 9.x chạy tốt trên .NET 10; kiểm tra bằng test OData trước khi đổi phần còn lại.
- [x] **3.2 Thư viện**
  - Vá `MySqlConnector` (GHSA-473q-m89c-ghf8) hoặc bỏ nếu không dùng.
  - Giữ MediatR 12 và MassTransit 8 vì bản mới đổi giấy phép; xác nhận lại điều khoản và thời hạn hỗ trợ khi làm.
  - payOS 2.x là thay đổi lớn: giữ 1.0.9 trong phase này.
- [x] **3.3 Outbox**
  - Modify: `Infrastructure/Contexts/DtpDbContext.cs`, `Infrastructure/Repositories/MessageBroker/EventBus.cs`, `Application/DependencyInjection.cs`.
  - Hiện sự kiện được gửi trước khi lưu DB. Lưu cùng transaction, gửi sau commit.
  - [UNVERIFIED] Outbox của MassTransit 8 tương thích EF Core 10. Thử trước; nếu không được, dùng bảng outbox nhỏ cùng job Hangfire.
  - Giữ nguyên tên và namespace message trong `Application/Messaging/`.
- [x] **3.4 Lỗi và validation**
  - Một pipeline behavior FluentValidation cho MediatR; bỏ phần gọi validator lặp trong handler.
  - `Api/Middlewares/ErrorHandlingMiddleware.cs`: map đúng 400/401/403/404/409/500, có mã truy vết.
  - `UpdateComany.cs`: kiểm tra trùng tên và email phải loại trừ chính công ty đó.
- [x] **3.5 Vận hành**
  - Health check cho MySQL, Redis, RabbitMQ; log có cấu trúc, không ghi token hay dữ liệu cá nhân.
  - Lưu UTC, quy tắc nghiệp vụ theo giờ Việt Nam qua `TimeProvider`. Xác định múi giờ dữ liệu cũ trước khi chuyển đổi.
  - `TransactionMiddleware.cs`: rollback cả khi API trả mã lỗi mà không ném exception.
- [x] **3.6 Tài liệu:** `README.md`, file cấu hình mẫu không chứa khóa thật.

## Thay đổi ảnh hưởng client
Một số lỗi đang trả 404 hoặc 403 sẽ đổi mã. Gửi bảng mã mới cho đội client trước.

## Verification
- `dotnet build dtp-backend.sln` và `dotnet test dtp-backend.sln`
- Tắt RabbitMQ lúc thanh toán: đơn vẫn lưu, message tới khi RabbitMQ chạy lại.
- Quét gói: không còn cảnh báo bảo mật đã biết.

## Rủi ro
| Dấu hiệu | Phản ứng |
|---|---|
| Test OData lỗi trên .NET 10 | Dừng nâng cấp, xem lại phiên bản OData trước khi tiếp tục |
| Dữ liệu cũ lẫn nhiều múi giờ | Tách việc đổi UTC thành PR riêng, cần kế hoạch dữ liệu |
