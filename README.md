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
2. **Set up environment variables for local development:**
   - In the `API` project, right-click.
   - Choose **Tools**.
   - Select **.NET User Secrets**.
3. **Create a `.env` file** in the same folder as `dtp-backend.sln`.
4. **Start the API:**
   ```sh
   dotnet run --project API
   ```
5. **Open Swagger** at `http://localhost:5000/swagger`.

### Configuration
`Api/appsettings.json` lists every setting but holds no real values. Supply them with, from lowest to highest priority:

1. .NET user secrets (local development), for example `Environment:Redis:Endpoint`
2. A `.env` file in the repository root: copy `.env.example`. It is ignored by git.
3. Environment variables, using `__` instead of `:`, for example `Environment__Redis__Endpoint`
4. Command line arguments

If a required setting is missing, the API stops at startup and names the missing keys.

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
two: with both empty, registration, password reset, email change, user creation and company approval answer `400`.** Only
the Development environment then accepts any website.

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

The counters are in memory, so with several API instances each one counts separately. Independently of this, an account is
locked for 5 minutes after 5 wrong passwords.

**Uploads.** `Environment__Media__MaxFiles` (10), `Environment__Media__MaxImageBytes` (10 MB) and
`Environment__Media__MaxVideoBytes` (25 MB). The web server also limits a whole request to about 28 MB.

**Notifications.** The API sends push notifications when `firebase-adminsdk.json` is next to the application. Without the
file it works normally and logs a warning for each skipped notification.

**Messages.** `Environment__Outbox__EncryptionKey` is required: 32 bytes in Base64, for example from
`openssl rand -base64 32`. All API instances need the same key. **Messages that wait to be sent cannot be read with another
key**, so change it only when no row of `OutboxMessages` has an empty `SentAt`. `Environment__Outbox__RetrySeconds` (5) and
`Environment__Outbox__RetentionDays` (7) are optional. See [Messages](#messages).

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

### Docker Setup
To run the API with Redis and MySQL:
```sh
docker-compose up -d
```

## Bookings and money
- **The platform wallet** is the wallet of the seeded account `dtpAdmin`. Payments go into it, refunds and payouts come out
  of it. Do not withdraw from it by hand: without enough money, refunds are refused and payouts wait.
- **Payment.** PayOS reports a transfer to `POST /api/payment/callback`. Each transfer is recorded once. If it does not match
  the price, or the order was cancelled or already paid, the amount goes to the wallet of the customer.
- **Unpaid orders** are cancelled after one hour and free their seats and voucher.
- **Refunds.** A customer gets what the refund settings say. When the company or an admin closes a tour, deletes a schedule
  or deletes a company, customers get everything back. Paid bookings of a tour that already started are not cancelled then.
- **Settlement.** Every night at 2:00, each paid booking whose tour ended at least 4 days ago is settled: the oldest active
  operator of the company gets what the customer paid minus the commission, and the booking becomes `Completed`. A booking
  that cannot be settled, for example because the company has no operator, is logged and tried again the next night.
- **Commission** is a percentage: `10` means 10%.
- **Changing balances in code**: only through `WalletLedger`. The order in which rows are locked is described in
  `IUnitOfWork`.

## Messages
Emails and similar work are done by other services, which get messages through RabbitMQ.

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
| An id in the request that only the database finds to be wrong | `404` or `400` | `400` |
| A duplicate that only the database notices, for example from two requests at once | `404` or `400` | `409` |

A wrong password and an invalid refresh token still give `400`.

### Companies
- **`PUT /api/company`** accepts the unchanged name and email of the company, and now saves `address`.
- `commissionRate` can be `0`. Admins have to send it.

### Bookings and payments
- **`POST /api/order`** answers `400` with a message for: no tickets, a quantity below 1 or below the minimum of the ticket
  type, a ticket type that the schedule does not have, a closed tour, and a voucher that is unknown, expired or used up. Such
  a voucher used to be ignored. An unknown schedule gives `404`, too few free seats give `409`.
- **`POST /api/payment`**
  - Works once per order. A second call gives `409`, so keep the link until the order is paid or cancelled.
  - `400` when PayOS does not create the link; the client may call it again. Also `400` when the order is older than one hour.
  - For an order that costs nothing, the result is your `returnUrl` with `code=00` and `status=PAID`. Open it like a PayOS
    link.
- **`PUT /api/payment/{id}`** gives `409` for a paid order. Cancel the order with `PUT /api/order/{id}` instead.
- **`PUT /api/order/{id}`** gives `409`, and cancels nothing, when the refund cannot be paid at the moment.
- **`POST /api/wallet/withdraw`** needs a whole amount in dong.
- **`POST /api/wallet/external-transaction/{id}/accept`** and **`/reject`** give `409` when the withdrawal was already decided.
- **`PUT /api/system`** gives `400` for a negative value, a fee above 100 or an unknown id.
- **`PUT /api/tour/scheduleticket/{id}`** gives `400` for negative values and for fewer tickets than are already sold.
- **Ratings** no longer change a booking to `Completed`; the settlement does.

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

