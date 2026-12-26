# ASP.NET API Project

## Overview
This project is a RESTful API built with ASP.NET Core, following Clean Architecture principles. It provides authentication, role-based access control, and user profile management, leveraging Redis for refresh token storage.

## Features
- **Authentication & Authorization**: Implements JWT-based authentication with refresh token support.
- **Role-Based Access Control**: Manages user permissions based on roles.
- **User Management**: Allows user registration, profile updates, and password management.
- **Redis Integration**: Stores refresh tokens in Redis for enhanced performance.
- **MediatR Integration**: Implements CQRS pattern for better separation of concerns.

## Technologies Used
- **ASP.NET Core**
- **Entity Framework Core**
- **Redis**
- **MediatR**
- **Docker**
- **MySQL**
- **Swagger**

## Project Structure
```
├── API (Presentation Layer)
├── Application (Business Logic Layer)
├── Infrastructure (Data & External Services Layer)
├── Domain (Entities & Core Business Logic)
```

## Getting Started

### Prerequisites
- .NET 10 SDK
- Docker

### Installation
1. **Clone the repository:**
   ```sh
   git clone https://github.com/william-le1004/dtp-backend.git
   cd dtp-backend
   ```
2. **Configure it:** copy `.env.example` to `.env` in the same folder and fill in the values, see
   [Configuration](#configuration). .NET user secrets of the `Api` project work as well.
3. **Start MySQL, Redis and RabbitMQ:** `docker compose up -d`
4. **Create the tables**, with the connection string in the environment as described under **Migrations** below:
   ```sh
   dotnet ef database update --project Infrastructure --startup-project Infrastructure
   ```
5. **Start the API:** `dotnet run --project Api`. It needs MySQL and Redis to start. The console shows its address, and
   Swagger is at `/swagger`.

### Configuration
`Api/appsettings.json` lists every setting but holds no real values. Supply them with, from lowest to highest priority:

1. .NET user secrets (local development), for example `Environment:Redis:Endpoint`
2. A `.env` file in the repository root: copy `.env.example`. It is ignored by git.
3. Environment variables, using `__` instead of `:`, for example `Environment__Redis__Endpoint`
4. Command line arguments

If a required setting is missing, the API stops at startup and names the missing keys.

All names below start with `Environment__`.

| Key | Meaning | Default |
|-----|---------|---------|
| `ConnectionStrings__DefaultConnection` | MySQL | **required** |
| `Redis__Endpoint` | Host and port | **required** |
| `Redis__User`, `Redis__Password` | | empty |
| `JwtSettings__Key` | Signs access tokens, at least 32 bytes | **required** |
| `JwtSettings__Issuer`, `JwtSettings__Audience` | | **required** |
| `JwtSettings__AccessTokenExpirationMinutes`, `JwtSettings__RefreshTokenExpirationDays` | | 120, 7 |
| `RabbitMQ__Host` | | **required** |
| `RabbitMQ__Port`, `RabbitMQ__VirtualHost` | | 5672 (5671 with SSL), `/` |
| `RabbitMQ__Username`, `RabbitMQ__Password`, `RabbitMQ__UseSsl` | | `guest`, `guest`, `false` |
| `Outbox__EncryptionKey` | See **Messages** below | **required** |
| `Outbox__RetrySeconds`, `Outbox__RetentionDays` | | 5, 7 |
| `PayOS__ClientId`, `PayOS__ApiKey`, `PayOS__ChecksumKey` | | **required** |
| `CloudinarySettings__CloudName`, `CloudinarySettings__ApiKey`, `CloudinarySettings__ApiSecret` | | **required** |
| `Firebase__CredentialFile` | See **Notifications** below | `firebase-adminsdk.json` |
| `SeedAdmin__Password`, `SeedOperator__Password` | See **Seeded accounts** below | empty: locked |
| `Cors__AllowedOrigins`, `ConfirmUrl__AllowedOrigins` | See **CORS** and **Links in emails** below | empty |
| `TrustedProxies` | See **Reverse proxy** below | empty |
| `RateLimiting__<Name>__PermitLimit`, `RateLimiting__<Name>__WindowSeconds` | See **Rate limits** below | see there |
| `Media__MaxFiles`, `Media__MaxImageBytes`, `Media__MaxVideoBytes` | See **Uploads** below | see there |
| `Deposit__MinAmount`, `Deposit__MaxAmount` | Limits of one deposit into the wallet, in dong | 10000, 50000000 |
| `Deposit__MaxPending`, `Deposit__ExpirationMinutes` | Open deposits per user, and how long each can be paid | 5, 60 |
| `Deposit__ReturnUrl`, `Deposit__CancelUrl` | Where PayOS sends users when the client names no addresses | empty: the client has to |

Settings of .NET, such as `Logging__LogLevel__Default` and `ASPNETCORE_HTTP_PORTS`, do not have that prefix.

**Seeded accounts.** The first migration creates the accounts `dtpAdmin` and `operator` with a password that is public.
When the API starts and one of them still has that password:

- If `Environment__SeedAdmin__Password` (or `Environment__SeedOperator__Password`) is set, it becomes the new password.
- Otherwise the account is **locked** and a warning is logged. To unlock it, set the variable and restart.

**This also locks out an existing deployment that still uses the default password, so set the variable before upgrading.**
Once an account has its own password, the variable is ignored and can be removed.

**CORS.** `Environment__Cors__AllowedOrigins` lists the websites that may call the API, separated by commas, for example
`https://app.example.com,https://admin.example.com`. When it is empty no other website can, except in the Development
environment, where any website can.

**Links in emails.** Clients send a `confirmUrl` that the link in an email leads to. `Environment__ConfirmUrl__AllowedOrigins`
lists the allowed addresses, separated by commas, for example `https://app.example.com,dtpapp://confirm`. Scheme, host and
port have to match exactly, the path is free. When it is empty, the CORS list is used. **A deployment must set one of the
two: with both empty, registration, password reset, email change, user creation and the review of companies answer `400`.**
Only the Development environment then accepts any website.

**Reverse proxy.** Behind a proxy or load balancer, set `Environment__TrustedProxies` to its IP addresses or CIDR ranges,
separated by commas. **Without it all users share the address of the proxy, and so share one rate limit.**
`X-Forwarded-For` and `X-Forwarded-Proto` are ignored when they come from any other address.

**Rate limits.** These endpoints are limited per client IP address (per /64 network for IPv6). Change a limit with, for
example, `Environment__RateLimiting__Login__PermitLimit` and `Environment__RateLimiting__Login__WindowSeconds`.

| Name | Endpoints | Default |
|------|-----------|---------|
| `Login` | login | 20 per minute |
| `Register` | register | 10 per 10 minutes |
| `Password` | forget-password and reset-password together | 10 per 10 minutes |
| `Refresh` | refresh | 60 per minute |
| `CompanyRegistration` | `POST /api/company` | 5 per hour |
| `CompanyResubmission` | `POST /api/company/resubmit` | 10 per hour |
| `TourSearch` | `GET /api/tour/search` and `GET /api/tour/filters` together | 300 per minute |

The counters are in memory, so with several API instances each one counts separately. Independently of this, an account is
locked for 5 minutes after 5 wrong passwords.

**Uploads.** `Environment__Media__MaxFiles` (10), `Environment__Media__MaxImageBytes` (10 MB) and
`Environment__Media__MaxVideoBytes` (25 MB). The web server also limits a whole request to about 28 MB.

**Notifications.** The API sends push notifications when it finds the key file of a Firebase service account.
`Environment__Firebase__CredentialFile` is its path, by default `firebase-adminsdk.json` next to the application. Without
the file the API works normally and logs a warning for each skipped notification.

**Messages.** `Environment__Outbox__EncryptionKey` is required: 32 bytes in Base64, for example from
`openssl rand -base64 32`. All API instances need the same key. **Messages that wait to be sent cannot be read with another
key**, so change it only when no row of `OutboxMessages` has an empty `SentAt`. `Environment__Outbox__RetrySeconds` (5) and
`Environment__Outbox__RetentionDays` (7) are optional. See [Messages](#messages). The same key protects the
[keys for links in emails](#keys-for-links-in-emails).

**Hangfire dashboard.** `/hangfire` needs the access token of an admin in the `Authorization` header. Browsers do not send
that header by themselves, so use an extension or a proxy that adds it.

**Refund settings.** Admins change them with `PUT /api/system`. A migration creates them, and a change applies at once.

| Setting | Meaning | Default |
|---------|---------|---------|
| `FreeCancellationPeriod` | Days after booking in which a cancellation is free | 1 |
| `NonRefundablePeriod` | Days before the start of the tour in which nothing is refunded. This comes first. | 3 |
| `CancelFee` | What the customer loses in every other case, in percent (0 to 100) | 30 |

**Migrations.** `dotnet ef` commands do not start the API or read `.env` or user secrets. Commands that need a database
use the environment variable `Environment__ConnectionStrings__DefaultConnection` or the `--connection` option:
```sh
dotnet ef migrations add <Name> --project Infrastructure --startup-project Infrastructure
```

### Tests
Docker must be running. The tests start their own MySQL, Redis and RabbitMQ containers and need no configuration.
```sh
dotnet test dtp-backend.sln
```

**Benchmark.** It is skipped unless `DTP_BENCHMARK` names a file for the results. It fills the test database with 30,000
bookings and measures the most important `GET` requests, which takes a few minutes.
```sh
DTP_BENCHMARK=/tmp/result.md dotnet test dtp-backend.sln --filter FullyQualifiedName~PerformanceBenchmark
```
`DTP_BENCHMARK_EXPLAIN=1` adds the plan of every query, `DTP_BENCHMARK_INDEXES=1` compares possible indexes.

### Docker
`compose.yaml` starts MySQL, Redis and RabbitMQ, not the API. Build the image from the repository root:
```sh
docker build -f Api/Dockerfile -t dtp-api .
docker run -p 8080:8080 --env-file .env \
  -v /path/to/firebase-adminsdk.json:/run/secrets/firebase.json:ro \
  -e Environment__Firebase__CredentialFile=/run/secrets/firebase.json dtp-api
```
- The image holds no secrets. The Firebase file is optional, and the user in the container (id 1654) must be able to read it.
- The API does not run as root and listens on port 8080 over HTTP. The health check of the image uses that port, so change
  both together.
- The workflow for `dev` no longer puts the Firebase key into the image. Every deployment has to supply it as above. Images
  that were built before contain the key.

### Deployment checklist
1. Set every required key, and `Environment__SeedAdmin__Password` before the first start.
2. Set `Environment__Cors__AllowedOrigins` or `Environment__ConfirmUrl__AllowedOrigins`, and behind a proxy
   `Environment__TrustedProxies`.
3. Supply the Firebase file, if notifications are wanted.
4. Apply the migrations. The API does not do that itself.
5. Point the liveness probe at `/health/live` and the readiness probe at `/health/ready`.
6. Do not set `ASPNETCORE_ENVIRONMENT` to `Development`: it opens Swagger and shows internal errors.
7. Tell the client teams about [API changes for clients](#api-changes-for-clients).
8. Make sure that the email service handles [`CompanyRejected`](#messages). **Until then rejected companies are not told.**

## Operation

### Health
Both endpoints work without a login and answer with states only, for example
`{"status":"Degraded","checks":{"mysql":"Healthy","redis":"Healthy","rabbitmq":"Degraded"}}`. The reason is in the log.

| Endpoint | Checks | Status |
|----------|--------|--------|
| `/health/live` | Only that the process answers | `200` |
| `/health/ready` | MySQL, Redis and RabbitMQ, at most 3 seconds each | `503` without MySQL or Redis, otherwise `200` |

Without RabbitMQ the state is `Degraded` with `200`, because the messages wait in the outbox. Watch the state as well.

### Logs
- The console gets one JSON object per line, in the Development environment plain text. Change it with
  `Logging__Console__FormatterName` (`json`, `simple` or `systemd`).
- Each request has one line with method, route template, status and duration. Query strings are never logged. Requests to
  `/health` are only logged at the level `Debug`.
- Everything that is logged during a request has its `TraceId` in `Scopes`. It is the `traceId` of error answers.
- **Never log names, user names, emails, phone numbers or tokens.** Log the id of the user, and use placeholders instead of
  `$"..."`. Messages of MySQL can repeat values, so for a refused change only the error number is logged.

### Times
- **Technical times**, such as `CreatedAt`, are stored in UTC. **Tour dates and the expiry of vouchers** are stored as a clock
  in Vietnam shows them.
- Rules about days, months and deadlines use the time of Vietnam. The time zone of the server does not matter.
- The API sends every time as Vietnamese time without an offset, for example `2026-12-24T09:30:00`. That is the format
  clients always got. A time in a request means Vietnamese time too, unless it has an offset or `Z`: then it is converted.
  Messages in RabbitMQ also have Vietnamese times without an offset.
- In code: get the time from `TimeProvider`, never from `DateTime.Now`, and pass it to the entities. `VietnamTime` converts.
  Queries that clients can filter need `VietnamTime.FromUtc`. Sessions and the outbox use the clock of the system.
- The code expects no times from before this change. They were in the local time of the server and would have to be
  converted once.

### Cache
- `GET /api/tour` and `GET /api/tour/{id}` are cached in Redis for visitors who are not logged in. A request with an
  `Authorization` header never reads or fills the cache. Free seats are not in these answers.
- `GET /api/tour/search` is not cached: every booking, and the time, can change its answer. `GET /api/tour/filters` is not
  cached either.
- Every change of something they show empties the cache after its commit, see `CacheEvictionInterceptor`. The list of
  companies for admins works the same way.
- **The interceptor does not see `ExecuteUpdate`, `ExecuteDelete` and changes made directly in the database.** Then an old
  answer can be shown for up to one minute, and an old company list for 10 minutes. The same is true for a change that is
  made while Redis is down.
- When Redis does not answer within half a second, answers come from the database and the cache pauses for 5 seconds.
- An answer above 1 MB and a query string above 1,024 characters are not cached, and at most 64 MB are stored per minute.
- In code: use `PublicTourCachePolicy` only for answers that depend on nothing but the URL and the data that the
  interceptor watches, and extend its list when such an answer shows something new.

### Keys for links in emails
.NET signs the links for email confirmation and password reset with keys that it creates itself and replaces every 90
days. They are in the table `DataProtectionKeys`, so links stay valid after a restart and work on every instance. They are
encrypted with a key made from `Environment__Outbox__EncryptionKey`. After changing that setting, the API creates new keys,
and links that were sent before stop working.

The link in a rejection email is different, because the company has no account yet. Its secret is random, and only the hash
is stored, in `Companies`. A new `Environment__Outbox__EncryptionKey` does not matter for it.

## Companies
A company registers without an account. An admin reviews it, and only the approval creates the account of its operator.
`Company.Status` is the only record of that. `licensed` in answers is calculated from it.

| Status | Approve | Reject | Send the data again |
|--------|---------|--------|---------------------|
| `0` pending | approved | rejected | Not possible: there is no valid link |
| `1` approved | `409` | `409` | Not possible |
| `2` rejected | approved | stays rejected, with the new reason and a new link | pending |
| Deleted or unknown | `404` | `404` | Not possible |

- **An approval is final.** The company then has an account and maybe bookings. To end it, delete the company.
- **The link** in the rejection email works once and for 14 days. A newer rejection, an approval and deleting the company
  end it. When it was lost or has expired, reject the company again: that sends a new one.
- After the company sent its data again, the last reason, time and admin stay visible for the next review. An approval
  clears the reason. For companies that were licensed before the migration `CompanyReview`, time and admin are unknown.
- Every review locks the company first, so two admins at the same time create one account and one message.
- Each change of the status is logged with the ids of the admin and the company, never with the reason.

## Bookings and money
- **The platform wallet** is the wallet of the seeded account `dtpAdmin`. Payments go into it, refunds and payouts come out
  of it. Its money belongs to customers and companies, so nobody can withdraw it or pay an order with it, not even the
  owner of that account. The owner can pay with PayOS, but a refund then stays in the platform wallet. Without enough
  money, refunds are refused and payouts wait.
- **Payment.** PayOS reports a transfer to `POST /api/payment/callback`. Each transfer is recorded once. If it does not match
  the price, or the order was cancelled or already paid, the amount goes to the wallet of the customer.
- **Payment from the wallet.** `POST /api/payment` with `method` `0` moves the price from the wallet of the customer to the
  platform wallet, so refunds and settlement are the same as with PayOS. An open PayOS link of the order is cancelled
  afterwards. If a transfer still arrives through it, the amount goes to the wallet.
- **Deposits.** `POST /api/wallet/deposit` saves a deposit, then creates a PayOS link. Only a transfer that PayOS reports
  changes the balance: by the amount that arrived, once for each bank reference, also when it is late, a second one or not
  the amount that was asked for. An unpaid deposit expires after an hour, and its link is cancelled.
- **Order codes.** Every booking and deposit takes its code from the table `OrderCodes`, so no code means two things. A
  reported transfer belongs to whichever of them was saved with its code. Unknown codes are logged and answered with `200`.
- **Taken seats** are the tickets of every booking that is not cancelled, paid or not. `TakenSeats` is the only definition,
  and everything that sells, shows or limits seats uses it. The number is counted, never stored. Before deciding something
  with it, lock the tickets of the schedule.
- **Unpaid orders** are cancelled after one hour and free their seats and voucher.
- **Open tours.** Customers can only find and order tours that are not closed, of a company that is licensed and not deleted.
  `OpenTours` is the only definition. When that changes after an order, no payment can be started any more and the order
  expires. A transfer that still arrives counts, and paid bookings are refunded and settled as usual.
- **Refunds.** A customer gets what the refund settings say. When the company or an admin closes a tour, deletes a schedule
  or deletes a company, customers get everything back. Paid bookings of a tour that already started are not cancelled then.
- **Settlement.** Every night at 2:00 in Vietnam, each paid booking whose tour ended at least 4 days ago is settled: the oldest active
  operator of the company gets what the customer paid minus the commission, and the booking becomes `Completed`. A booking
  that cannot be settled, for example because the company has no operator, is logged and tried again the next night.
- **Commission** is a percentage: `10` means 10%.
- **Records of a refund.** The payment keeps when the paid order was cancelled (`CancelledAt`), what was given back
  (`RefundedAmount`) and the transaction of it (`RefundTransactionCode`).
- **Changing balances in code**: only through `WalletLedger`. The order in which rows are locked is described in
  `IUnitOfWork`.

### Reports about money
`GET /api/report/...` adds up what was recorded when the money moved, see `MoneyReport`. Nothing is calculated again with
the rates or refund settings of today. Each figure has a record and a date that decide whether it belongs to the period:

| Field | What it counts | Record | Date |
|-------|----------------|--------|------|
| `received` | What customers paid for bookings, with PayOS or from the wallet, also when it was refunded later | `Payment.NetCost` | Payment: `CreatedAt` of its transaction |
| `discounts` | Vouchers of these bookings. Not part of `received` | `TourBooking.DiscountAmount` | Payment. For a free order, `CreatedAt` of the payment |
| `refunded` | What customers got back for cancelled bookings | `Payment.RefundedAmount` | `Payment.CancelledAt` |
| `cancellationFees` | What the platform kept of cancelled bookings, also the whole price when nothing was refunded | `NetCost` minus `RefundedAmount` | `Payment.CancelledAt` |
| `commission` | What the platform kept of settled bookings | `Settlement.CommissionAmount` | `Settlement.CreatedAt` |
| `paidOut` | What companies got for settled bookings | `Settlement.Amount` | `Settlement.CreatedAt` |
| `unsettled` | The price of bookings that were paid, but neither settled nor cancelled **at the end of the period** | `Payment.NetCost` | All three |

- **`unsettled` still contains the commission**, because the rate is only fixed by the settlement. So it is the most that can
  be owed to companies, and part of it may still be refunded. For a period that is not over, it is the state of now.
- **The figures explain each other:** `unsettled` = `unsettled` at the end of the period before + `received` - `refunded` -
  `cancellationFees` - `commission` - `paidOut`. What the platform earned is `commission` + `cancellationFees`.
- **They match the wallets:** in the platform wallet, `received` is what came in and `refunded` + `paidOut` what went out.
- A closed period does not change when its bookings are cancelled or settled later.
- **Not counted:** deposits, withdrawals, unpaid orders, and transfers that did not pay an order and went to the wallet of the
  customer. Bookings of deleted companies and tours do count.
- The income reports at `/api/tour/.../analys` are something else: they count tickets and prices of paid and completed bookings
  by the day of the **order**. A booking that is cancelled later disappears from them.
- Refunds from before the migration `RefundRecords` have no record, so these bookings would count as `unsettled`.

## Messages
Emails and similar work are done by other services, which get messages through RabbitMQ. This API sends no email itself.

- **`CompanyRejected` is new, and the email service has to support it.** Its fields are `CompanyName`, `Email` (the receiver),
  `Reason` (text of an admin: escape it in HTML), `ConfirmUrl` (the link to the form) and `ExpiresAt` (Vietnamese time).
  **RabbitMQ drops messages that no service has subscribed to**, and here they count as sent. So without that support no email
  is sent and nothing reports it.

- A message is saved in the table `OutboxMessages` in the same transaction as the change it reports. It is sent right after
  the commit, and never after a rollback. While RabbitMQ is down, requests work normally and the messages wait.
- A failed message is tried again after 5 seconds, then after 10, 20 and so on up to 5 minutes. It is never given up. Look
  for rows with many `Attempts`, and for "was not sent" in the log.
- Several API instances can run at the same time. Each message is sent by one of them.
- **Consumers can get a message twice**, when the API stops between sending it and saving that. Both have the same
  `MessageId`. The order of messages is not guaranteed.
- Payloads are encrypted, because they contain personal data, passwords and links. They are removed after sending, the rest
  of the row after 7 days.
- In code: call `IEventBus.PublishAsync` inside the transaction, not in `AfterCommit`.

## API changes for clients
Routes and response formats stayed the same.

### Lists and reports
- **`$top`** can be at most 10,000, more gives `400`. Lists without `$top` are still complete.
- **`GET /api/user/all`** and **`GET /api/wallet/transaction`** are filtered and sorted by the database. Text filters there
  no longer distinguish upper and lower case, as in the other lists. Without `$orderby` the order is not defined.
- **`GET /api/wallet/transaction`** returns an empty list for a user without a wallet, and the details give `404`. Both used
  to fail.
- **Income reports**: `topTours` of the admin counts only paid and completed bookings, as the one of operators does.
  `totalCost` in `newestBookings` is the price of the booking. It used to be 0, or negative with a voucher.

- **`GET /api/tour/admin/analys`** and **`GET /api/tour/operator/analys`** have the optional parameters `from` and `to`, see
  below. Without them, the answer is the same as before.

  | Part | Without days | With `from` or `to` |
  |------|--------------|---------------------|
  | `dailySales` | Orders of the current month | Orders of the period |
  | `topTours` | Orders of all time | Orders of the period |
  | `newestBookings` | The newest 5 | The newest 5: they do not follow the period |

### Reports about money
| Endpoint (all new) | For | Shows |
|--------------------|-----|-------|
| `GET /api/report/admin` | Admins | The whole platform, or one company with `companyId` |
| `GET /api/report/operator` | Operators and managers | Always their own company. `companyId` is ignored |
| `GET /api/report/admin/export`, `GET /api/report/operator/export` | The same | The bookings behind it as a CSV file |

- **`from`** and **`to`** are days in Vietnam such as `2026-12-31`, both included. Without both it is the current month.
  With only one, the other is the last or the first day of the same month.
- `data` has `from`, `to`, `companyId` (`null` for the whole platform), `received`, `discounts`, `refunded`,
  `cancellationFees`, `commission`, `paidOut` and `unsettled`, all in dong. [Bookings and money](#bookings-and-money) says
  what each of them counts.
- `400` for days that cannot be read, `from` after `to`, more than 366 days, or a year outside 2000 to 2999. `401` and `403`
  as usual. `404` for an unknown company, or a user without one.
- **The file** has one line per booking that was paid, cancelled or settled in the period, or was still unsettled at its end.
  - Columns: code, tour, company, first and last day of the tour, time of the order, payment, cancellation and settlement,
    status, then `received`, `discounts`, `refunded`, `cancellationFees`, `commission`, `paidOut` and `unsettled`. The
    header and the status are in Vietnamese.
  - **Each amount is 0 unless it belongs to the period**, so every column adds up to the summary. Times and the status are the
    real ones, also when they are outside the period.
  - It has no data of customers. It is UTF-8 with a byte order mark, with commas, points in numbers and Vietnamese times.
  - A text that a spreadsheet could take for a formula starts with an apostrophe.
  - The endpoint needs the `Authorization` header, so load it with a script and save the answer. `Content-Disposition` has a
    name for the file. When the connection breaks off, the file is not complete.
  - Excel splits the columns by itself only when the list separator of Windows is a comma. With Vietnamese settings use
    Data > From Text/CSV.

### Tour search
**`GET /api/tour/search`** (new) needs no login and finds only tours that can be booked now: the tour, its company and the
departure are not deleted, the company is licensed, and the departure has not started and has enough free seats. Seats count
as they do for an order. `GET /api/tour` still lists all tours, except those
of deleted companies. All parameters are optional and are
combined with "and":

| Parameter | Meaning |
|-----------|---------|
| `keyword` | At most 100 characters and 10 words. Every word has to be part of the title or of the name of the category, the company or a destination. Case and accents do not matter: `da nang` finds `Đà Nẵng` |
| `minPrice`, `maxPrice` | For the price of a departure, see below |
| `fromDate`, `toDate` | First and last day of departure in Vietnam, both included, as `2026-12-31` |
| `people` | 1 to 1000. One kind of ticket needs enough seats for all of them |
| `destinationIds`, `categoryIds` | Any of them, at most 50 each. Repeat the name: `categoryIds=...&categoryIds=...` |
| `minRating` | 0 to 5. A tour without ratings counts as 0 |
| `sort` | `newest` (default), `priceAscending`, `priceDescending`, `rating`, `soonestDeparture` |
| `page`, `pageSize` | From 1. `pageSize` is 20 by default and at most 100 |

- `data` has `items`, `page`, `pageSize`, `totalCount` and `totalPages`. An item has `id`, `title`, `thumbnailUrl`,
  `companyName`, `category` and `destinations` (each with `id` and `name`), `avgStar`, `totalRating`, `price` and
  `nextOpenDate`. `category` and `thumbnailUrl` can be `null`. A page after the last one is empty.
- **One departure has to satisfy** the dates, the people and the prices together.
- **The price of a departure** is that of its cheapest ticket that can be bought for this number of people. It is for one
  ticket, so for a group ticket it is the price of the group. Vouchers are not considered.
- **`price`** is the lowest price of all matching departures, and **`nextOpenDate`** the first of them. They can belong to
  different departures.
- **People**: a group ticket is for 3, 5, 7 or 10 people, every other one for 1. Four people need two tickets for three.
  The minimum quantity of the ticket applies. Different kinds are not added up, and child tickets count like any other.
- `400` for a value that is out of range or cannot be read, `429` for too many requests.

**`GET /api/tour/filters`** (new) needs no login. `data` has the `destinations` and `categories` for the search, each with `id`
and `name` and sorted by name. It has only those that are not deleted and belong to a tour that is not deleted, of a licensed
company. Dates and free seats are not checked, so **a filter from this list can still give an empty search**.

### Capacity of departures
A capacity counts tickets of one type on one departure, not people. It is from 1 to 10,000.

- **`POST /api/tour`**: each entry of `tickets` has the optional field `capacity`, and the request has one for all tickets
  without their own. With neither it is 100, as before.
- **`POST /api/tour/addschedule/{id}`** has the optional fields `ticketCapacities`, a list of
  `{"ticketTypeId": "...", "capacity": 40}`, and `capacity` for all ticket types that are not in it. With neither it is 100.
  Days that already have a departure are skipped as before, and keep their capacity.
- **`PUT /api/tour/schedule/{id}/capacity`** (new) changes one departure. It is for admins, and operators and managers of the
  company. **`{id}` is the id of the schedule** (`tourScheduleId`), not of the tour.
  - Request: `{"ticketCapacities": [{"ticketTypeId": "...", "capacity": 40}]}`. Ticket types that are not named stay the same.
    When one is refused, none is changed.
  - `data` has `tourScheduleId` and `tickets` with all types of the departure: `ticketTypeId`, `ticketKind`, `capacity`,
    `takenTicket` and `availableTicket`.
  - `400`: no ticket type, one that is named twice, or a capacity out of range. `403`: the tour of another company. `404`: an
    unknown or deleted schedule, or a ticket type that it does not have.
  - `409`: the departure has started, or more tickets are taken. The message then says how many, for example
    `5 tickets of type Adult are already taken`.
  - It also works for a closed tour, because that can be opened again.
- **`GET /api/tour/scheduleticket/{id}`** has the new field `capacity`. `availableTicket` now also subtracts orders that are
  not being paid yet, as `POST /api/order` always did, so it can be lower than before. It is never negative.
- Every change of a capacity is logged with the user, the old and the new value.

### Basket
A basket reserves nothing: seats and prices can change until the order. `netCost` and `availableTicket` are always the current
values, and an order always uses the current price.

- **`PUT /api/basket`** used to do nothing. Now it sets quantities of items that are already in the own basket:
  `{"items": [{"tourScheduleId": "...", "ticketTypeId": "...", "quantity": 3, "knownNetCost": 120000}]}`
  - `quantity` is the new number, from 0 to 10,000, and has to be sent. `0` removes the item, also when it is already gone.
    Items that are not named stay the same. When one is refused, none is changed.
  - `200` with the whole basket, exactly as `GET /api/basket` returns it. It used to be `201` with the request.
  - More than the free seats is accepted and reported in the answer, as with `POST`. Only the order refuses it, with `409`.
  - `400`: no items, one that is named twice, or a quantity that is missing or out of range. `404`: a quantity above 0 for an
    item that is not in the basket. Add it with `POST`.
- **`GET /api/basket`** has these new fields for each ticket. What a frontend can show:

  | Case | Field |
  |------|-------|
  | Not possible to order at all: started, closed or nothing left | `isTourScheduleAvailable` is `false` |
  | Sold out | `isAvailable` is `false` |
  | Fewer seats than wanted | `hasAvailableTicket` is `false`, `availableTicket` says how many are left |
  | Price changed | `isPriceChanged` (new) is `true`, `knownNetCost` (new) is the old price, `netCost` the current one |
  | Too few for an order | `quantity` is below `minimumPurchaseQuantity` (new) |

  - `ticketTypeId` (new) is needed for `PUT`.
  - **A price change is reported until the customer has seen it.** That is when `PUT` names the item with the current price as
    `knownNetCost`, or when `POST` adds the item again. A new quantity alone does not count. If the price changed once more
    in between, it is still reported. `knownNetCost` is `null`, and nothing is reported, for items from before this change.
  - Items of deleted departures are left out without a notice, as before. The next change of the basket removes them.
  - A user without a basket, such as a seeded account, gets an empty list. It used to be `204`.
- **`POST /api/basket`** adds to the quantity as before, now up to 10,000 for one item. It refuses what cannot be ordered, and then
  adds nothing: `400` for an unknown or deleted departure, a closed tour, or a ticket type that the departure does not have,
  `409` for a departure that has started. A missing item gives `400`, an empty list still `204`.
- **`DELETE /api/basket`** and **`DELETE /api/basket/{id}`** also work for a user without a basket.

### Status codes
| Status | Meaning |
|--------|---------|
| `400` | The request is wrong, or a rule without a more exact status refuses it |
| `401` | Not logged in. No other error uses it, except a withdrawal whose user no longer exists |
| `403` | Logged in, but not allowed |
| `404` | Something named in the request does not exist |
| `409` | The request is fine, but the current state does not allow it |
| `500` | Unexpected error. The body has a general message and a `traceId` that is also in the log |

Errors that have `title` and `status` in the body now also have a `traceId`. In these, `type` is the kind of error, for
example `ConflictException` where it used to be `AggregateException`.

These answers changed:

| Case | Old | New |
|------|-----|-----|
| Unexpected error | `404`, or `400` for users, companies, login and uploads | `500` |
| `POST /api/order`: too few free seats, or the tour has started | `403` | `409` |
| `PUT /api/order/{id}`: the order is finished or cancelled, the tour has started, or the refund cannot be paid at the moment | `403` | `409` |
| `PUT /api/order/{id}`: unknown order | `400` | `404` |
| `POST /api/payment`: already started or paid, or the order was cancelled | `403` | `409` |
| `PUT /api/payment/{id}`: the order is paid | `403` | `409` |
| `POST /api/wallet/withdraw`: not enough money | `403` | `409` |
| `POST /api/wallet/withdraw`: amount too small or not whole | `403` | `400` |
| `POST /api/wallet/withdraw`: no wallet | `400` | `404` |
| `POST /api/wallet/external-transaction/{id}/accept` and `/reject`: already decided | `403` | `409` |
| `GET`, `PUT` and `DELETE` of a company, `PUT /api/company/grant`: unknown company | `400` | `404` |
| `POST /api/user`: unknown company | `400` | `404` |
| `DELETE /api/user/{id}` and password change: unknown user | `400` | `404` |
| Basket: invalid number of tickets | `403` | `400` |
| `POST /api/voucher`: expiry date in the past | `404` | `400` |
| `PUT /api/system`: unknown id | `400` | `404` |
| `PUT /api/payment/{id}`, `PUT /api/voucher/{id}`: unknown id | `204` | `404` |
| `POST /api/wallet/external-transaction/{id}/accept` and `/reject`: unknown id | `204` | `404` |
| `POST /api/basket`: a quantity below 1 | `204` | `400` |
| An id in the request that only the database finds to be wrong | `404` or `400` | `400` |
| A duplicate that only the database notices, for example from two requests at once | `404` or `400` | `409` |

A wrong password and an invalid refresh token still give `400`.

### Times
- Times have the same format as before and are always Vietnamese time, see [Times](#times).
- Times with `Z` or another offset in a request are converted to Vietnamese time. Before, the date was taken as it was sent,
  so midnight in Vietnam sent as `...T17:00:00Z` meant the day before.
- The income reports now include the last day of the month.

### Companies
- **`PUT /api/company`** accepts the unchanged name and email of the company, and now saves `address`.
- `commissionRate` can be `0`. Admins have to send it.
- **`PUT /api/company/grant`** with `accept: false` used to change nothing. Now it rejects the company, see
  [Companies](#companies), and queues an email with the reason and a link.
  - `reason` (new) is required for a rejection, with at most 500 characters. **A client that rejects without it gets `400`**,
    and nothing changes. For an approval it is ignored.
  - `confirmUrl` then has to be the page with the form for the corrected data, not the one that confirms an email address. The
    link has `confirmationToken` added, as in the other emails.
  - `data` is `true` for an approval and `false` for a rejection, as before.
  - `409`: the company is already approved. A second approval used to give `400`.
- **`POST /api/company/resubmit`** (new) needs no login. A rejected company sends `confirmationToken` from the link and all of
  `name`, `email`, `phone`, `address` and `taxCode`, with the same rules as `POST /api/company`. It is then pending again.
  - `400` with the message `This link is invalid or has expired` for every link that does not work, whatever the reason.
    `400` with `Validation failed` and a list in `error` for wrong data. The link then still works.
  - Other fields, such as `commissionRate`, are ignored. `429` for too many requests.
- **`GET /api/company`** has the optional parameter `status`: `0` or `pending`, `1` or `approved`, `2` or `rejected`. It can be
  combined with OData. Without it, the list has all companies as before.
- The list and **`GET /api/company/{id}`** have the new fields `status`, `rejectionReason`, `reviewedAt` and `reviewedBy` (the id
  of the admin). In `GET /api/company/{id}` they are `null` for everyone except admins and members of the company.
- **`GET /api/company/{id}`** shows less to everyone except admins and members of the company: `email`, `phone`, `taxCode` and
  `commissionRate` are `null`, and a company that is not approved gives `404` like an unknown one.
- **`GET /api/tour`**: `commissionRate` is `null` for the same people. A filter by it finds nothing for them.

### Destinations and tours
- **`PUT`** and **`DELETE /api/destination/{id}`** are only for admins, because all companies share the destinations. Operators
  and managers get `403`. They can still read and add destinations.
- **`POST /api/destination`** takes only `name`, `latitude` and `longitude`. The server always chooses the `id`, so use the one in
  the answer.
- **`GET /api/destination`**: `$expand` and `$filter` no longer reach `tourDestinations`.
- **`POST /api/tour`** accepts `null` for `img`, also for the `img` of a destination. It means the same as an empty list: no images.
- **`POST /api/tour`** needs at least one entry in `tickets`. Without one, or with an entry that is `null`, it gives `400`.
  It also gives `400`, and stores nothing, when a value of an entry is out of range:
  - `defaultNetCost`: 0 to 1,000,000,000 dong. 0 is a free ticket.
  - `minimumPurchaseQuantity`: 0 to the capacity of this ticket type, which is its own `capacity`, else that of the request,
    else 100. 0 means no minimum.
  - `ticketKind`: 0 to 5.
- **`GET /api/tour`** and **`GET /api/tour/{id}`**: `onlyFromCost` is `0` for an old tour without ticket types. Such a tour used
  to make both fail, the list for everyone.
- **`PUT /api/tour/tourinfor/{id}`** without `img` keeps the images of the tour. An empty list removes them.

### Wallet: deposit and payment
Both need a code of the authenticator in the `X-OTP` header, with the same answers as `POST /api/wallet/withdraw`: `400`
for a missing, wrong or used code and for a user without OTP, `429` after 5 wrong codes.

- **`POST /api/wallet/deposit`** used to do nothing and answer `201`. Now it takes
  `{"amount": 50000, "responseUrl": {"returnUrl": "...", "cancelUrl": "..."}}` and answers `200` with the PayOS link, in the
  same form as `POST /api/payment`. `responseUrl` can only be left out when the server has default addresses.
  - `400`: the amount is not whole or outside the limits, or PayOS does not create the link. Try again with a new code.
  - `404`: the user has no wallet. `409`: too many open deposits.
- **`GET /api/wallet/deposit/{orderCode}`** (new) shows one own deposit, otherwise `404`. PayOS adds `orderCode` to the return
  URL. The money can arrive a moment after the user is back, so ask again while `status` is `0`.
  - Fields: `orderCode`, `amount` (asked for), `receivedAmount` (added to the balance), `status`, `checkoutUrl` (only while
    it can be paid), `createdAt`, `expiresAt`.
  - `status`: `0` pending, `1` completed, `2` expired, `3` failed. Late money turns `2` and `3` into `1`.
- **`GET /api/wallet/deposit`** (new) lists the newest 100 own deposits.
- **`POST /api/payment`** has the optional field `method`: `0` wallet, `1` PayOS. Without it, nothing changes and no OTP is
  needed.
  - With the wallet the result is your `returnUrl` with `code=00` and `status=PAID`, and the order is already paid.
  - `400`: the order is older than one hour. `409`: not enough money, the tour has started, or the order was cancelled or
    paid with PayOS.
  - `403`: the wallet is that of the platform. Nothing changes, and the order can still be paid with PayOS, also through a
    link that is already open.
  - It also works when the order already has a PayOS link. Repeating it for an order that was paid from the wallet
    succeeds without taking money again.

### Bookings and payments
- **`POST /api/order`** answers `400` with a message for: no tickets, a quantity below 1 or below the minimum of the ticket
  type, a ticket type that the schedule does not have, a closed tour or one whose company is not licensed or was deleted, and
  a voucher that is unknown, expired or used up. Such a voucher used to be ignored. An unknown schedule gives `404`, too few
  free seats give `409`.
- **`POST /api/payment`**
  - With PayOS it works once per order. A second call gives `409`, so keep the link until the order is paid or cancelled.
  - `409` when the tour is closed or its company is not licensed or was deleted, also with the wallet.
  - `400` when PayOS does not create the link; the client may call it again. Also `400` when the order is older than one hour.
  - For an order that costs nothing, the result is your `returnUrl` with `code=00` and `status=PAID`. Open it like a PayOS
    link.
- **`PUT /api/payment/{id}`** gives `409` for a paid order. Cancel the order with `PUT /api/order/{id}` instead.
- **`PUT /api/order/{id}`** gives `409`, and cancels nothing, when the refund cannot be paid at the moment.
- **`POST /api/wallet/withdraw`** needs a whole amount in dong. For the platform wallet it gives `403`, and nothing changes.
- **`POST /api/wallet/external-transaction/{id}/accept`** and **`/reject`** give `409` when the withdrawal was already decided.
- **`PUT /api/system`** gives `400` for a negative value or a fee above 100. In `GET /api/system`, the label of the
  cancellation fee now says that it is a fee.
- **`PUT /api/tour/scheduleticket/{id}`** gives `400` for negative values, a price above 1,000,000,000 dong, an entry that is
  `null`, and for fewer tickets than are already sold.
- **Ratings** no longer change a booking to `Completed`; the settlement does.
- **`GET /api/basket`**: `isTourScheduleAvailable` is `false` for tours that cannot be ordered because they are closed or
  because of their company. Deleted departures are left out. They used to make the whole request fail.

### Security update

- **Sessions**
  - Everyone has to log in once after the upgrade.
  - `POST /api/authentication/refresh` works without an access token or with an expired one. Each refresh token works once:
    store the new one from the response and do not send two refresh requests at the same time.
  - A password change or reset, a role change by an admin and a deactivation end all sessions of the user. After changing
    the password, log in again.
  - Login gives the same error for a wrong password, a locked account and an inactive account.
  - An unreadable token gets `401`, also on public endpoints.
- **Rate limits**: `429` with a `Retry-After` header.
- **Confirmation links**: the token in the URL is now URL-encoded. Decode it once, as `URLSearchParams` does.
- **`confirmUrl`** must lead to an allowed address (see [Configuration](#configuration)), otherwise the answer is `400`.
- **Changing the email** (`PUT /api/user`): send `confirmUrl` as well, otherwise the answer is `400`. The old address stays
  active until the link sent to the new one is opened. The link leads to the same confirmation endpoint as before.
- **`PUT /api/user`**: users edit only themselves, admins edit anyone. Only admins can change `roleName`; leave it empty to
  keep it.
- **`POST /api/user`**: for operators, `roleName` and `companyId` are ignored. They always create managers of their own
  company.
- **`POST /api/authentication/forget-password`** always reports success, also for an unknown email.
- **Withdrawal OTP**
  - `GET /api/wallet/otp` returns the QR code as a `data:image/png;base64,...` string instead of a link. It works as the
    `src` of an image.
  - Replacing an existing OTP setup needs the current code in the `X-OTP` header.
  - Users who set up OTP before the upgrade have to do it again, because their QR code was public. Until then a withdrawal
    gets `400` with a message that says so.
  - Each code works once. After 5 wrong codes the user has to wait up to 5 minutes (`429`).
- **Tours and companies**: changing a tour or company needs a user of that company, or an admin. Only admins can set
  `commissionRate`, for others the value is ignored. `GET /api/company/{id}` returns an empty `staffs` list to outsiders.
- **Ratings and feedback**
  - Both need a login. A rating needs an own finished booking of that tour and 1 to 5 stars, a feedback needs a paid
    booking of that schedule.
  - `userEmail` in the public rating list is always empty.
  - The feedback list is only for admins, operators and managers.
- **Uploads**: only JPEG, PNG, GIF, WebP, HEIC, AVIF, MP4, MOV and WebM. The file name in the returned URL is generated.
- **Basket** and `GET /api/voucher/own` need a login.
- **Errors**: unexpected errors have a general message instead of technical details. Swagger is only available in the
  Development environment.

## API Endpoints

### Authentication
| Method | Endpoint | Description |
|--------|---------|-------------|
| `POST` | `/api/authentication/register` | User registration |
| `POST` | `/api/authentication/login` | User login |
| `POST` | `/api/authentication/refresh` | Refresh access token |
| `POST` | `/api/authentication/logout` | User logout |

### User Management
| Method | Endpoint | Description |
|--------|---------|-------------|
| `GET`  | `/api/users/profile` | Get user profile |
| `PUT`  | `/api/users/profile` | Update user profile |

### Companies
| Method | Endpoint | Description |
|--------|---------|-------------|
| `POST` | `/api/company` | Register a company |
| `GET`  | `/api/company` | All companies, or those with one status, for admins |
| `PUT`  | `/api/company/grant` | Approve or reject a company |
| `POST` | `/api/company/resubmit` | Correct the data of a rejected company |

### Tours
| Method | Endpoint | Description |
|--------|---------|-------------|
| `GET`  | `/api/tour` | All tours, with OData |
| `GET`  | `/api/tour/search` | Tours that can be booked, with filters and pages |
| `GET`  | `/api/tour/filters` | Destinations and categories for the search |
| `GET`  | `/api/tour/{id}` | One tour |
| `GET`  | `/api/tour/scheduleticket/{id}` | Prices, capacities and free seats of a tour from tomorrow on |
| `PUT`  | `/api/tour/schedule/{id}/capacity` | Change the capacity of one departure |

### Basket
| Method | Endpoint | Description |
|--------|---------|-------------|
| `GET`  | `/api/basket` | The own basket with current prices and seats |
| `POST` | `/api/basket` | Add tickets |
| `PUT`  | `/api/basket` | Set quantities, or remove items with 0 |
| `DELETE` | `/api/basket` | Empty the basket |
| `DELETE` | `/api/basket/{id}` | Remove all tickets of one departure |

### Reports
| Method | Endpoint | Description |
|--------|---------|-------------|
| `GET`  | `/api/tour/admin/analys`, `/api/tour/operator/analys` | Sales by day, top tours, newest bookings |
| `GET`  | `/api/report/admin`, `/api/report/operator` | The money of a period |
| `GET`  | `/api/report/admin/export`, `/api/report/operator/export` | The bookings behind it as CSV |

### Wallet and payment
| Method | Endpoint | Description |
|--------|---------|-------------|
| `POST` | `/api/payment` | Pay an order with PayOS or from the wallet |
| `POST` | `/api/wallet/deposit` | Start a deposit into the wallet |
| `GET`  | `/api/wallet/deposit` | Own deposits |
| `GET`  | `/api/wallet/deposit/{orderCode}` | One own deposit |

## Contributing
1. **Fork the repository**.
2. **Create a feature branch**:
   ```sh
   git checkout -b feature-branch
   ```
3. **Commit your changes**:
   ```sh
   git commit -m "Add new feature"
   ```
4. **Push to the branch**:
   ```sh
   git push origin feature-branch
   ```
5. **Open a Pull Request**.

## License
This project is licensed under the **MIT License**.

## Contact
For questions or support, contact:
- [dokkazy](https://github.com/dokkazy)
- [kh0adev](https://github.com/kh0adev)
- [wnosphan](https://github.com/wnosphan)
- [ya3k](https://github.com/ya3k)
- [william-le1004](https://github.com/william-le1004)

