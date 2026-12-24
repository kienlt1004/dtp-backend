---
phase: 2
title: "Tiền và đặt chỗ"
status: completed
priority: P1
effort: ""
dependencies: [1]
---

# Phase 2: Tiền và đặt chỗ

Nhánh: `fix/booking-money-integrity`

## Goal
Mỗi đơn được thu, hoàn và tất toán đúng một lần; không bán vượt số vé.

## Lỗi hiện tại
- `PayOrder` hẹn hoàn tất đơn sau 5 phút. Mỗi lần hoàn tất, `OrderCompletedHandler` trả lại tổng *mọi* đơn đã hoàn tất của lịch.
- `MarkToursAsCompleted` có điều kiện `CloseDate + 4 ngày >= now`, tức ngược, và không tất toán.
- `CloseTourCommand` chỉ hoàn tiền khi đơn đã `Cancelled`, nhưng truy vấn chỉ lấy `Paid`/`AwaitingPayment`: không bao giờ hoàn.
- `DeleteTourSchedule` gọi `Cancel()` hai lần cho đơn đã trả, lần hai luôn ném lỗi.
- Job hủy chỉ xử lý `AwaitingPayment`; đơn `Submitted` giữ chỗ mãi.

## Tasks & Steps

- [x] **2.1 Đối soát:** bỏ, chưa có DB thật (người dùng xác nhận 2026-12-23).
- [x] **2.2 Tất toán**
  - Create: `Domain/Entities/Settlement.cs`, cấu hình EF và migration; `BookingId` duy nhất, lưu số tiền, hoa hồng, mã giao dịch.
  - Modify: `Infrastructure/Services/OrderJobService.cs`, `Application/Features/Order/DomainEvents/OrderCompletedHandler.cs`, `Application/Features/Order/Commands/PayOrder.cs`.
  - Hoàn tất đơn và trả tiền trong một transaction, từng đơn một. Bỏ lịch 5 phút. Job hằng đêm lấy đơn `Paid` có `CloseDate + 4 ngày <= now`.
  - Đánh giá (`CreateRatingHandler.cs`) không được tự chuyển đơn sang `Completed`.
- [x] **2.3 Dữ liệu cũ:** bỏ, cùng lý do. Hỏi lại nếu hệ thống được triển khai trước khi xong phase này.
- [x] **2.4 Hoàn tiền**
  - Create: một service hoàn tiền trong `Application/Features/Payment/`.
  - Dùng chung cho `CancelOrder.cs`, `CloseTourCommand.cs`, `DeleteTourScheduleCommandHandler.cs`, `CompanyRepository.cs`.
  - Khách hủy: theo chính sách phí. Công ty hủy: hoàn 100%. Chỉ hoàn khi payment `Completed`.
  - `SystemSetting` không có seed: thêm giá trị mặc định để hủy đơn không lỗi null. Người dùng chốt giá trị.
- [x] **2.5 Giữ chỗ**
  - Modify: `Infrastructure/Repositories/TourScheduleRepository.cs`, `Application/Features/Order/Commands/PlaceOrder.cs`, `Domain/Entities/TourBooking.cs`, `Application/Features/Tour/Commands/UpdateTicketScheduleCommandHandler.cs`.
  - `SELECT ... FOR UPDATE` trên dòng `TourScheduleTicket`, thứ tự cố định, trong transaction sẵn có của `Api/Middlewares/TransactionMiddleware.cs`. Đếm vé đã đặt **sau** khi có khóa và bằng đọc khóa, vì MySQL REPEATABLE READ có thể trả snapshot cũ.
  - Chặn số lượng <= 0 và đơn rỗng; áp dụng `MinimumPurchaseQuantity`; không giảm sức chứa dưới số đã bán.
  - Job hủy xử lý cả `Submitted`; dọn đơn `Submitted` cũ quá 1 giờ.
  - Unique index cho `RefCode`, kiểm tra trùng trước khi thêm.
- [x] **2.6 Ví**
  - Khóa dòng ví theo thứ tự Id ở mọi thao tác đổi số dư. Job Hangfire phải tự mở transaction.
  - `await` việc lưu và gửi sự kiện trong `AcceptExternalTransaction.cs`, `RejectExternalTransaction.cs`.
  - `RefundRequest` ghi số dư sau giao dịch chưa cộng tiền: bổ sung `RefundWithdrawRequest` vào `Domain/Entities/Transaction.cs`.
- [x] **2.7 PayOS**
  - Modify: `Api/Controllers/PaymentController.cs`, `PayOrder.cs`, `PaymentProcessor.cs`, `CancelPayment.cs`.
  - Khóa payment khi xử lý webhook; đối chiếu số tiền; lưu mã tham chiếu duy nhất.
  - Tiền đến sau khi đơn đã hủy: ghi nhận và hoàn vào ví khách.
  - Hủy link PayOS khi đơn bị hủy. Không hủy được payment đã `Completed` qua `CancelPayment`.
- [x] **2.8 Voucher:** `VoucherRepository.cs` tính lượt cho mọi đơn chưa hủy, khóa dòng voucher khi áp dụng; mã sai hoặc hết hạn trả lỗi rõ.
- [x] **2.9 Lịch tour nhiều ngày:** `AddScheduleCommandHandler.cs` đang đặt `CloseDate = OpenDate`; tính như `CreateToursCommandHandler.cs`. Rà dữ liệu cũ trước khi bật tất toán.
- [x] **2.10 Job xóa hằng tháng:** tắt trong `Api/Program.cs`. `HangfireJobService.cs` lọc `!IsDeleted`, tức nhắm dữ liệu còn dùng; chỉ vô hại vì `ChangeTracker.Clear()` chạy trước khi lưu. Không sửa riêng một trong hai lỗi.
- [x] **2.11 Một transaction cho mỗi request:** `IDtpDbContext` và `DtpDbContext` là hai instance riêng, nên transaction của request không bao phủ handler dùng interface. Làm **trước** 2.2, 2.5, 2.6 vì khóa dòng dựa vào nó.
- [x] **2.12 Hoa hồng mặc định:** `0.1` nghĩa là 0,1% vì tất toán chia cho 100. Người dùng chốt giá trị.

## Verification
- `dotnet test dtp-backend.sln`
- 50 yêu cầu đồng thời tranh 10 vé: đúng 10 thành công.
- Chạy lại job hoặc webhook: số dư không đổi.
- Tổng số dư ví khớp với tiền vào trừ tiền ra sau mỗi kịch bản.
- Đóng tour và xóa lịch có đơn đã trả: khách nhận đủ tiền.

## Rủi ro
| Dấu hiệu | Phản ứng |
|---|---|
| Đối soát không xác định được đơn đã trả | Giữ job tắt, chuyển người dùng quyết định từng nhóm |
| Ví admin không đủ tiền tất toán | Bỏ qua đơn đó, cảnh báo, thử lại lần sau; không để âm |
| Deadlock khi tải cao | Kiểm tra thứ tự khóa, thử lại có giới hạn |

## Kết quả (2026-12-24)
- Thứ tự khóa ghi trong `Application/Contracts/Persistence/IUnitOfWork.cs`. Migration `MoneyAndBookingIntegrity`; `Down` chưa chạy thử.
- Mặc định đang dùng, người dùng chưa xác nhận: hủy trong 1 ngày sau khi đặt hoàn 100%, sau đó phí 30%, còn dưới 3 ngày tới ngày đi không hoàn (ưu tiên hơn ngày miễn phí); hoa hồng 10%; tất toán sau 4 ngày; công ty tour chịu giảm giá voucher; phí hủy thuộc nền tảng; tiền chuyển sai hoặc trễ cộng vào ví khách.
- Còn lại: email và sự kiện sau commit có thể mất nếu RabbitMQ lỗi (Phase 3.3); lỗi bất ngờ vẫn trả 404 (Phase 3.4); chưa thử với PayOS thật.
