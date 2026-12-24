---
phase: 4
title: "Hiệu năng"
status: completed
priority: P2
effort: ""
dependencies: [3]
---

# Phase 4: Hiệu năng

Nhánh: `feat/performance`

## Goal
Giảm tải DB ở các API đọc chính, chứng minh bằng số đo.

## Tasks & Steps

- [x] **4.1 Đo trước:** tạo dữ liệu mẫu lớn, ghi thời gian p50/p95 và số truy vấn của danh sách tour, chi tiết tour, báo cáo, lịch sử giao dịch, danh sách user. Lưu vào `reports/` của plan này.
- [x] **4.2 Báo cáo**
  - Modify: `Application/Features/Tour/Queries/GetAdminIncomeAnalysisQueryHandler.cs`, `GetOperatorIncomeAnalysisQueryHandler.cs`.
  - Nhóm và tính trong DB; bỏ truy vấn từng tour trong vòng lặp.
  - Khoảng thời gian dùng `< đầu tháng sau`, vì hiện thiếu gần hết ngày cuối tháng. Top tour của admin chỉ tính đơn đã trả hoặc hoàn tất.
- [x] **4.3 Phân trang**
  - Đặt `MaxTop` trong `Api/DependencyInjection.cs`.
  - `GetTransactionHistory.cs`, `GetTransactionDetails.cs`: truy vấn thẳng, không tải cả ví.
  - `UserRepository.GetAllAsync`: lọc vai trò trong DB, bỏ `.Result` trong vòng lặp.
  - `GetListRatingByTourQueryHandler.cs`: gom truy vấn ảnh.
  - Tham số phân trang là tùy chọn, có giới hạn mặc định đủ lớn để client cũ không vỡ.
- [x] **4.4 Index:** thêm theo `EXPLAIN` của truy vấn chậm đo được. Ứng viên: `TourBookings(TourScheduleId, Status)`, `TourBookings(UserId, CreatedAt)`, `ImageUrls(RefId)`, `Voucher(Code)`.
- [x] **4.5 Cache**
  - Modify: `Infrastructure/Services/RedisCacheService.cs`, `Api/OutputCachingPolicy/CustomPolicy.cs`, `Api/Program.cs`.
  - Cache tour công khai, xóa theo tag khi tour đổi (`EvictByTagAsync` hiện rỗng). Không cache phản hồi phụ thuộc người dùng.
  - Số vé còn lại không lấy từ cache khi đặt.
- [x] **4.6 Job hủy:** lưu mã job vào đơn, bỏ việc quét toàn bộ job trong `HangfireStorageService.cs`.

## Verification
- `dotnet test dtp-backend.sln`
- Bảng trước/sau cùng dữ liệu và cùng máy; số truy vấn không tăng theo số bản ghi.
- Sửa tour xong, lần đọc kế tiếp thấy dữ liệu mới.

## Rủi ro
| Dấu hiệu | Phản ứng |
|---|---|
| Index hoặc cache không cải thiện số đo | Bỏ thay đổi đó |
| Client phụ thuộc danh sách đầy đủ | Giữ hành vi cũ cho API đó, thêm phân trang tùy chọn |
