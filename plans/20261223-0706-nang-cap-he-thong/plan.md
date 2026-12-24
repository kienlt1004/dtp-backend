---
title: "Nâng cấp toàn bộ dtp-backend"
description: "Sửa bảo mật và tính đúng của tiền/đặt chỗ trước, rồi nâng nền tảng, hiệu năng và mở rộng tính năng."
status: in_progress
priority: P1
effort: ""
branch: master
tags: [backend, api, auth, database, critical, tech-debt, feature]
blockedBy: []
blocks: []
created: 2026-12-23
---

# Nâng cấp toàn bộ dtp-backend

> File được ghi tay theo yêu cầu của người dùng vì máy chưa cài CLI `ak`. Khi có `ak`, chạy `ak plan reindex`.

## Hợp đồng

- **Kết quả:** đúng quyền, đúng tiền, có test bảo vệ, rồi mới mở rộng tính năng.
- **Ràng buộc:** giữ URL, dữ liệu trả về, tên và namespace message RabbitMQ, trừ các thay đổi client ghi rõ trong từng phase.
- **Không làm:** microservices, đổi MySQL, sửa frontend.
- **Nghiệm thu:** mục "Xong khi" của từng phase đều có bằng chứng từ test hoặc số đo.

## Phases

| Phase | Tên | Phụ thuộc | Trạng thái |
|---|---|---|---|
| 1 | [Bảo mật](./phase-01-bao-mat.md) | - | Completed |
| 2 | [Tiền và đặt chỗ](./phase-02-tien-va-dat-cho.md) | 1 | Completed |
| 3 | [Nền tảng](./phase-03-nen-tang.md) | 2 | Completed |
| 4 | [Hiệu năng](./phase-04-hieu-nang.md) | 3 | Completed |
| 5 | [Tính năng](./phase-05-tinh-nang.md) | 4 | In progress |

## Quy tắc thực hiện

- Mỗi phase một nhánh từ `master`; phase lớn chia nhiều PR. Hỏi người dùng trước mỗi lần push hoặc mở PR.
- Giao phần code cho sub agent với brief đầy đủ; người điều phối tự xem lại diff và kết quả test.
- Viết test tái hiện lỗi trước, rồi sửa.
- **Không tạo migration nào trước khi xong bước 1.2.** Seed đang dùng `Guid.NewGuid()`, nên migration mới sẽ xóa và tạo lại ví mẫu; `Transactions` bị xóa cascade theo ví.
- Không ghi giá trị khóa bí mật vào plan, log, commit hay báo cáo.

## So sánh hướng đi

| Hướng | Giả định chính | Hỏng trước khi |
|---|---|---|
| **Nâng cấp tại chỗ (đã đề xuất)** | Kiến trúc hiện tại vẫn dùng được | Nhiều đội cần triển khai độc lập |
| Thêm tính năng trước | Phần tiền và quyền đã đúng | Ngay bây giờ, giả định này sai |
| Viết lại thành microservices | Có đủ người và tải lớn | Cần chứng minh bản mới đúng mà không có test |

## Câu hỏi cần chốt

1. ~~Trước Phase 1: đã có môi trường chạy thật chưa?~~ Chưa có DB thật (2026-12-23).
2. Trong Phase 2: xác nhận trả tiền công ty tour 4 ngày sau khi tour kết thúc, mức phí hủy đơn, và hoa hồng mặc định.
3. Trước Phase 5: thứ tự ưu tiên tính năng, và khía cạnh pháp lý của chuyển tiền giữa ví.

## Mức độ kiểm chứng

- Dựa trên đọc code và một lần build (0 lỗi, 158 cảnh báo). Chưa chạy ứng dụng, chưa tái hiện từng lỗi.
- Tự phản biện, chưa chạy red-team nhiều agent.
