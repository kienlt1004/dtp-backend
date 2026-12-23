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
- .NET 8 SDK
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

**Hangfire dashboard.** `/hangfire` needs the access token of an admin in the `Authorization` header. Browsers do not send
that header by themselves, so use an extension or a proxy that adds it.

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

## API changes for clients
The security update changed the following. Routes and response formats stayed the same.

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

