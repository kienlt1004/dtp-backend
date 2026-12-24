# Phase 4: performance measurements

Measured on 2026-12-24 with `tests/Api.IntegrationTests/PerformanceBenchmark.cs` (see "Benchmark" in the README).

## Method
- The API runs in the test host, with MySQL 8.0 (data in memory), Redis 7 and RabbitMQ in local containers. Laptop with 12
  threads and 12 GB of RAM, of which little was free. Requests are sent one after another; this is not a load test.
- Two requests to warm up, then 3 to 40 requests or 2.5 seconds per endpoint. Times are in milliseconds and include
  reading the answer. With 3 requests, p95 is simply the slowest one.
- "Queries" are the reader commands of one request, counted by an interceptor.
- The baseline was measured before any production code was changed.
- **Noise:** a run while the machine was busy was up to three times slower than the next one with the same code. Differences below a
  factor of two mean nothing. The number of queries does not vary.

## Data
30 companies, 3,000 users, 600 tours, 6,000 schedules, 1,200 ticket types, 12,000 schedule tickets, 1,800 destinations of
tours, 3,600 activities, 30,000 bookings over 365 days (70% paid or completed), 45,000 tickets, 21,000 payments, 6,000
ratings (over 300 for the measured tour), 12,000 images, 30,000 transactions, 200 vouchers. The customer who reads has 400
more orders and 3,000 transactions.

## Before and after
| Endpoint | Queries before | after | p50 before | after | p95 before | after | KB |
|---|---|---|---|---|---|---|---|
| Tour list, all | 1 | 1 | 6241.3 | 291.1 | 6599.9 | 335.9 | 889 |
| Tour list, 20 newest | 1 | 1 | 201.1 | 25.4 | 215.2 | 33.5 | 30 |
| Tour detail | 10 | 10 | 28.1 | 22.5 | 36.3 | 34.7 | 2 |
| Tour list, all, cached | 1 | 0 | 6241.3 | 12.1 | 6599.9 | 26.2 | 889 |
| Tour list, 20 newest, cached | 1 | 0 | 201.1 | 1.7 | 215.2 | 3.5 | 30 |
| Tour detail, cached | 10 | 0 | 28.1 | 1.6 | 36.3 | 2.9 | 2 |
| Destinations of a tour | 2 | 2 | 95.2 | 7.6 | 127.3 | 9.2 | 1 |
| Ticket schedule of a tour | 2 | 2 | 6.9 | 7.5 | 9.8 | 10.5 | 2 |
| Ratings of a tour | 310 | 2 | 1676.1 | 15.2 | 1676.7 | 18.2 | 75 |
| Admin report | 8 | 3 | 3424.2 | 155.4 | 3776.5 | 219.7 | 3 |
| Operator report | 8 | 3 | 88.6 | 27.2 | 118.0 | 33.1 | 2 |
| Transactions, all | 2 | 1 | 30.3 | 15.8 | 54.5 | 32.6 | 456 |
| Transactions, 20 newest | 2 | 1 | 28.0 | 10.0 | 49.4 | 15.2 | 3 |
| Transaction detail | 2 | 1 | 35.4 | 4.8 | 58.1 | 6.4 | 0 |
| Users, as admin | 6011 | 1 | 18885.0 | 17.3 | 19514.3 | 30.3 | 467 |
| Users, as admin, first 20 | 6011 | 1 | 14629.0 | 4.6 | 15318.5 | 6.2 | 3 |
| Users, as operator | 41 | 1 | 238.7 | 4.9 | 331.1 | 5.6 | 1 |
| Companies, not cached | 1 | 1 | 200.2 | 7.7 | 249.1 | 12.6 | 8 |
| Companies, cached | 0 | 0 | 5.4 | 2.3 | 7.0 | 3.3 | 8 |
| Own orders | 4 | 4 | 421.9 | 53.4 | 461.5 | 65.8 | 150 |
| Orders of a tour | - | 2 | - | 9.5 | - | 11.5 | 33 |
| Voucher by code | 1 | 1 | 13.2 | 2.9 | 14.6 | 4.6 | 0 |

- The baseline of "cached" tour rows is the same request without a cache, because there was none.
- "Orders of a tour" has no baseline: the first version of the benchmark asked for a tour of another company and got an
  empty answer. Its query was not changed.
- "Ticket schedule of a tour" and "Tour detail" have the same queries as before; the second one gains from the index on images.

### The other run after the change, on a busy machine
| Endpoint | Queries | p50 ms | p95 ms | Requests | KB |
|---|---|---|---|---|---|
| Tour list, all | 1 | 389.6 | 708.2 | 6 | 889 |
| Tour list, 20 newest | 1 | 39.0 | 136.5 | 40 | 30 |
| Tour detail | 10 | 74.2 | 127.7 | 35 | 2 |
| Tour list, all, cached | 0 | 18.9 | 28.9 | 40 | 889 |
| Tour list, 20 newest, cached | 0 | 3.4 | 9.2 | 40 | 30 |
| Tour detail, cached | 0 | 4.2 | 8.4 | 40 | 2 |
| Destinations of a tour | 2 | 21.0 | 27.2 | 40 | 1 |
| Ticket schedule of a tour | 2 | 16.1 | 23.9 | 40 | 2 |
| Ratings of a tour | 2 | 22.0 | 28.6 | 40 | 75 |
| Admin report | 3 | 195.4 | 222.0 | 13 | 3 |
| Operator report | 3 | 42.3 | 156.3 | 40 | 2 |
| Transactions, all | 1 | 34.5 | 62.4 | 40 | 456 |
| Transactions, 20 newest | 1 | 20.0 | 22.8 | 40 | 3 |
| Transaction detail | 1 | 10.7 | 15.2 | 40 | 0 |
| Users, as admin | 1 | 25.0 | 41.1 | 40 | 467 |
| Users, as admin, first 20 | 1 | 7.9 | 9.7 | 40 | 3 |
| Users, as operator | 1 | 9.1 | 12.9 | 40 | 1 |
| Companies, not cached | 1 | 12.7 | 18.0 | 40 | 8 |
| Companies, cached | 0 | 4.7 | 7.6 | 40 | 8 |
| Own orders | 4 | 90.5 | 134.1 | 27 | 150 |
| Orders of a tour | 2 | 20.6 | 26.7 | 40 | 33 |
| Voucher by code | 1 | 8.8 | 12.1 | 40 | 0 |

## Indexes
Measured after the queries were changed, each candidate without and with the index:

| Index | | Endpoint | Queries | p50 ms | p95 ms | Requests | KB |
|---|---|---|---|---|---|---|---|
| ImageUrls(RefId) | without | Tour list, all | 1 | 6668.3 | 7051.1 | 3 | 889 |
| ImageUrls(RefId) | without | Tour list, 20 newest | 1 | 201.7 | 239.5 | 13 | 30 |
| ImageUrls(RefId) | without | Tour detail | 10 | 30.5 | 58.4 | 40 | 2 |
| ImageUrls(RefId) | without | Ratings of a tour | 2 | 37.8 | 44.5 | 40 | 75 |
| ImageUrls(RefId) | without | Own orders | 4 | 524.1 | 614.9 | 5 | 150 |
| ImageUrls(RefId) | with | Tour list, all | 1 | 280.4 | 403.7 | 9 | 889 |
| ImageUrls(RefId) | with | Tour list, 20 newest | 1 | 27.3 | 31.3 | 40 | 30 |
| ImageUrls(RefId) | with | Tour detail | 10 | 17.6 | 20.9 | 40 | 2 |
| ImageUrls(RefId) | with | Ratings of a tour | 2 | 14.2 | 19.0 | 40 | 75 |
| ImageUrls(RefId) | with | Own orders | 4 | 79.5 | 124.1 | 30 | 150 |
| TourBookings(TourScheduleId, Status) | without | Ticket schedule of a tour | 2 | 11.1 | 16.6 | 40 | 2 |
| TourBookings(TourScheduleId, Status) | without | Admin report | 3 | 173.9 | 202.9 | 15 | 3 |
| TourBookings(TourScheduleId, Status) | without | Operator report | 3 | 32.1 | 40.3 | 40 | 2 |
| TourBookings(TourScheduleId, Status) | with | Ticket schedule of a tour | 2 | 6.7 | 8.4 | 40 | 2 |
| TourBookings(TourScheduleId, Status) | with | Admin report | 3 | 161.2 | 186.8 | 16 | 3 |
| TourBookings(TourScheduleId, Status) | with | Operator report | 3 | 28.2 | 44.3 | 40 | 2 |
| TourBookings(UserId, CreatedAt) | without | Own orders | 4 | 72.0 | 105.2 | 34 | 150 |
| TourBookings(UserId, CreatedAt) | with | Own orders | 4 | 63.7 | 88.0 | 38 | 150 |
| TourBookings(CreatedAt) | without | Admin report | 3 | 149.4 | 159.4 | 17 | 3 |
| TourBookings(CreatedAt) | without | Operator report | 3 | 25.8 | 27.9 | 40 | 2 |
| TourBookings(CreatedAt) | with | Admin report | 3 | 132.1 | 164.5 | 19 | 3 |
| TourBookings(CreatedAt) | with | Operator report | 3 | 30.5 | 34.9 | 40 | 2 |
| Transactions(WalletId, CreatedAt) | without | Transactions, 20 newest | 1 | 13.5 | 22.4 | 40 | 3 |
| Transactions(WalletId, CreatedAt) | with | Transactions, 20 newest | 1 | 13.1 | 32.5 | 40 | 3 |
| Voucher(Code) | without | Voucher by code | 1 | 14.0 | 27.1 | 40 | 0 |
| Voucher(Code) | with | Voucher by code | 1 | 13.6 | 17.6 | 40 | 0 |
| TourBookings(VoucherCode, Status) | without | Voucher by code | 1 | 14.2 | 15.9 | 40 | 0 |
| TourBookings(VoucherCode, Status) | with | Voucher by code | 1 | 3.5 | 5.5 | 40 | 0 |

| Candidate | Decision | Why |
|---|---|---|
| ImageUrls(RefId) | **added** | Every image lookup scanned the table, once per tour in the list. 24 times faster for the whole list, 7 times for 20 tours, 6 times for own orders |
| TourBookings(VoucherCode, Status) | **added** | Every use of a voucher counts its bookings: 10 ms of table scan, now 14 to 3.5 ms in total. The column became `varchar(50)`; codes have 10 characters |
| TourBookings(TourScheduleId, Status) | dropped | At most a few ms. The existing foreign key index finds about 5 rows per schedule, the status is checked on those |
| TourBookings(UserId, CreatedAt) | dropped | 72 to 64 ms, within the noise. The foreign key index finds the orders of the user |
| TourBookings(CreatedAt) | dropped | 149 to 132 ms for the admin report, slower for operators. The report spends its time on the top tours, which need all bookings |
| Transactions(WalletId, CreatedAt) | dropped | No difference. Clients sort by the converted Vietnamese time (`ADDTIME(...)`), which cannot use the index |
| Voucher(Code) | dropped | No difference with 200 vouchers |
| Ratings(TourId) | not needed | Exists already as a foreign key index |

## Output cache
The gain is measurable: 291 to 12 ms for the whole tour list, 25 to 2 ms for 20 tours, 23 to 2 ms for a tour. So it is on for
`GET /api/tour` and `GET /api/tour/{id}`, for visitors who are not logged in only.

## What is still slow
- The admin report reads every paid booking for the top tours (about 130 of 155 ms). It grows with the number of bookings. A period
  for the top tours, or a table with totals, would solve it, but changes what the report shows.
- `GET /api/tour` without `$top` sends 889 KB for 600 tours. Above 1 MB it is no longer cached.

## Tour search (phase 5.2)
`GET /api/tour/search`, measured on 2026-12-24 with the same data, of which 3,000 departures of 600 tours can be booked. The
laptop was busy, so times vary by a factor of two and more between runs.

| Endpoint | Queries | p50 ms | p95 ms | Requests | KB |
|---|---|---|---|---|---|
| Search, no filter | 4 | 108.3 | 161.8 | 21 | 9 |
| Search, no filter, page 25 | 4 | 102.0 | 127.7 | 24 | 9 |
| Search, keyword | 4 | 270.3 | 502.2 | 9 | 9 |
| Search, dates, people, price, rating | 4 | 169.8 | 282.5 | 13 | 9 |
| Search, best rated | 4 | 130.6 | 226.6 | 18 | 9 |
| Search, cheapest | 4 | 402.7 | 500.6 | 6 | 9 |
| Search, soonest, page of 100 | 4 | 707.0 | 788.2 | 5 | 46 |

- **Four queries**, whatever is found: the number of matches, the ids of the page, the price and next date of these tours,
  and everything else about them.
- **The free seats cost the most**, about 30 microseconds for each ticket kind of a departure. The first version worked them out for all
  departures twice, and took about 420 ms without a filter. Now a tour is a match as soon as one departure fits, so only sorting by price
  or departure needs all of them.
- **More departures**: with 90 daily departures for each tour in addition (57,000 in total), the search without a filter took 157 ms,
  sorted by price 1,186 ms and sorted by departure with 100 tours 1,275 ms. If that gets too slow, the free seats have to be
  stored with the schedule.
- **Keywords** need no FULLTEXT index. The words are compared with the names of 600 tours, which is a small part of the time,
  and FULLTEXT would not find parts of words.
- **`đ`**: the columns have the collation `utf8mb4_0900_ai_ci`, for which `đ` equals `d`, `ơ` equals `o` and `ẵ` equals `a`. This is
  not so for `utf8mb4_general_ci` (`đ`) and `utf8mb4_vi_0900_ai_ci` (`ă`).
- **Sorting by the number of bookings** was left out: it would read all bookings, like the top tours of the admin report.

| Index | | Endpoint | p50 ms | p95 ms |
|---|---|---|---|---|
| Tickets(TourBookingId, TicketTypeId, Quantity) | without | Search, no filter | 107.9 | 129.1 |
| Tickets(TourBookingId, TicketTypeId, Quantity) | with | Search, no filter | 137.0 | 214.9 |
| Tickets(TourBookingId, TicketTypeId, Quantity) | without | Search, cheapest | 260.1 | 476.3 |
| Tickets(TourBookingId, TicketTypeId, Quantity) | with | Search, cheapest | 327.1 | 356.0 |
| TourSchedules(TourId, OpenDate) | without | Search, no filter | 107.2 | 138.3 |
| TourSchedules(TourId, OpenDate) | with | Search, no filter | 93.0 | 112.2 |
| TourSchedules(TourId, OpenDate) | without | Search, cheapest | 314.7 | 587.4 |
| TourSchedules(TourId, OpenDate) | with | Search, cheapest | 251.7 | 466.7 |

Both were dropped: the differences are within the noise.
