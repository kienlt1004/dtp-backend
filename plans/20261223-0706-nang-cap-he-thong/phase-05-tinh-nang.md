---
phase: 5
title: "Tính năng"
status: in_progress
priority: P3
effort: ""
dependencies: [4]
---

# Phase 5: Tính năng

Mỗi mục một nhánh `feat/<tên-ngắn>` và một PR. Thứ tự dưới đây là đề xuất, chờ người dùng chốt.

## Goal
Hoàn thiện các tính năng dang dở và mở rộng tìm kiếm, thông báo, báo cáo.

## Tasks & Steps

- [x] **5.1 Nạp ví và thanh toán bằng ví** (`feat/wallet-payment`)
  - `Application/Features/Wallet/Commands/WalletDeposit.cs` đang rỗng: tạo link PayOS, cộng ví từ webhook.
  - Webhook hiện chỉ biết đơn đặt tour: phân loại nạp ví và đặt tour bằng bản ghi đã lưu, mã đơn không trùng nhau.
  - Dùng `Wallet.PayInApp` sẵn có; yêu cầu OTP; tái sử dụng khóa ví, tất toán và hoàn tiền của Phase 2.
  - Xong khi: webhook nạp gửi lặp chỉ cộng một lần; hủy đơn trả bằng ví được hoàn đúng.
- [x] **5.2 Tìm và lọc tour** (`feat/tour-search`)
  - Từ khóa, giá, ngày khởi hành còn chỗ, điểm đến, danh mục, đánh giá, sắp xếp, phân trang. Giữ API OData cũ.
  - Xong khi: kết quả loại tour đã đóng hoặc hết chỗ; có số đo trên dữ liệu Phase 4.
- [ ] **5.3 Thông báo** (`feat/notifications`): **bỏ ngày 2026-12-24, vì không làm app mobile**
  - Nhiều thiết bị mỗi người, thay `User.FcmToken`; chuyển token cũ sang bảng mới; gỡ token hết hiệu lực và khi đăng xuất.
  - Lịch sử, đánh dấu đã đọc, nhắc trước chuyến đi.
  - Xong khi: chỉ đúng người nhận; job chạy lại không nhắc hai lần.
- [x] **5.4 Báo cáo theo kỳ** (`feat/reports`)
  - Khoảng ngày tùy chọn, doanh thu, hoa hồng, hoàn tiền, xuất CSV. Không truyền ngày thì giữ kết quả tháng hiện tại.
  - Xong khi: tổng khớp bảng `Settlement` và giao dịch ví.
- [x] **5.5 Sức chứa theo lịch** (`feat/schedule-capacity`)
  - Thay số 100 viết cứng trong `CreateToursCommandHandler.cs`, `AddScheduleCommandHandler.cs`; mặc định 100 khi client cũ không gửi.
- [x] **5.6 Từ chối hồ sơ công ty** (`feat/company-review`)
  - `GrantLicense.cs`: lưu trạng thái và lý do, thông báo cho công ty, cho phép nộp lại.
- [ ] **5.7 Cập nhật giỏ hàng** (`feat/basket-update`)
  - `PUT` trong `Api/Controllers/BasketController.cs` chưa làm gì: cập nhật số lượng, xóa khi bằng 0, báo mục hết chỗ hoặc đổi giá.
- [ ] **5.8 Chuyển tiền giữa ví** (`feat/wallet-transfer`)
  - Chỉ bắt đầu khi người dùng xác nhận đã xem xét pháp lý.
  - OTP, hạn mức, khóa hai ví theo thứ tự, khóa chống gửi lặp. Giữ route `tranfer` hiện có để không vỡ client.

## Verification
- `dotnet test dtp-backend.sln` cho từng nhánh, gồm test quyền theo mẫu Phase 1.
- Mục liên quan tiền: chạy lại toàn bộ test Phase 2.

## Rủi ro
| Dấu hiệu | Phản ứng |
|---|---|
| Yêu cầu một mục chưa rõ khi bắt đầu | Chốt yêu cầu với người dùng trước, làm mục khác |
| Tính năng ví làm lệch tổng số dư | Dừng phát hành, quay lại kiểm tra bất biến Phase 2 |
