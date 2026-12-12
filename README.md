# 📚 BookStore

[![Build & Deploy](https://github.com/Khaled91067/BookStore/actions/workflows/dotnet.yml/badge.svg)](https://github.com/Khaled91067/BookStore/actions/workflows/dotnet.yml)
![.NET Version](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)
![Entity Framework Core](https://img.shields.io/badge/EF%20Core-512BD4)
![Database](https://img.shields.io/badge/Database-SQL%20Server-CC292B?logo=microsoftsqlserver)
![License](https://img.shields.io/badge/License-MIT-blue)

**BookStore** is an e-commerce web application built with **ASP.NET Core MVC (.NET 10)** and **Entity Framework Core**. It provides an online bookstore where customers can browse books, manage a shopping cart, place orders, and pay online using Paymob. The application also includes an administrative portal for catalog and user management.

---

## 🌐 Live Demo & Testing

🚀 **Live Demo:** https://bookstore.khaled303.dev/

Use the live demo to browse the catalog, add books to the cart, and complete the checkout process.

> **Demo Account:** `customer@bookstore.com` / `#BookStore123`

The application uses the **Paymob Sandbox** environment.

To test the payment flow:

1. Add one or more books to the shopping cart.
2. Proceed to **Checkout**.
3. Select **Online Payment**.
4. Complete the payment using the official Paymob Sandbox test card credentials.

👉 **Official Paymob Sandbox Test Cards:**  
https://developers.paymob.com/paymob-docs/need-help/faq/test-credentials

> **Note:** This demo uses the Paymob Sandbox environment. Do not use real payment cards.

---

## 🌟 Key Features

- 🛍️ Customer storefront with search, filtering, pagination, and product details.
- 🛒 Session-based shopping cart with stock validation.
- 🔒 Checkout idempotency protection against duplicate orders.
- 💳 Paymob payment integration using the Intention API and Webhooks.
- 💵 Cash on Delivery checkout option.
- 🔐 ASP.NET Core Identity with role-based authorization.
- ⚙️ Administrative portal for managing books, categories, authors, roles, and users.
- ⚡ In-memory caching for catalog and storefront data.
- 🛡️ Rate limiting, structured logging, exception handling, and PII masking.

---

## 🛠️ Technology Stack

| Layer | Technology | Purpose |
| --- | --- | --- |
| Framework | ASP.NET Core MVC (.NET 10) | MVC web application |
| Data Access | Entity Framework Core | ORM & LINQ |
| Database | SQL Server / LocalDB | Data persistence |
| Identity | ASP.NET Core Identity | Authentication & Authorization |
| Caching | In-Memory Cache (IMemoryCache) | Storefront & catalog caching |
| Logging | Serilog | Structured logging |
| Payments | Paymob API | Online payments |
| Rate Limiting | ASP.NET Core RateLimiter | Request throttling |
| Testing | xUnit & Moq | Unit testing |
| CI/CD | GitHub Actions & MonsterASP.NET (IIS) | Build, test, Web Deploy |

---

## 🏛️ Architecture Summary

BookStore follows a layered architecture separating presentation, business logic, data access, and infrastructure.

```mermaid
graph TD
    Client["HTTP Request"] --> Middleware["Middleware"]
    Middleware --> Presentation["Presentation"]
    Presentation --> Services["Business Logic"]
    Services --> Data["Data Access"]
    Services --> External["Paymob API"]
    Data --> DB[("SQL Server")]
```

See [**docs/ARCHITECTURE_OVERVIEW.md**](docs/ARCHITECTURE_OVERVIEW.md) for more details.

---

## 📂 Project Structure

```text
BookStore/
├── Areas/           # Admin and Identity
├── Controllers/     # MVC controllers
├── Services/        # Business logic
├── Data/            # DbContext, migrations, seeding
├── DTOs/            # Data Transfer Objects
├── Models/          # Domain entities
├── ViewModels/      # View models
├── Middleware/      # Custom middleware
├── Helpers/         # Helper utilities
├── Extensions/      # Dependency injection
└── Program.cs       # Application entry point

BookStore.Tests/
├── Controllers/     # Controller tests
└── Services/        # Unit tests

docs/                # Documentation assets
```

---

## 🚀 Getting Started

### Prerequisites

- .NET 10 SDK
- SQL Server / LocalDB
- Git

### Installation

```bash
git clone https://github.com/Khaled91067/BookStore.git
cd BookStore
```

### Configuration

Update the `DefaultConnection` connection string in `appsettings.Development.json` or User Secrets. For online payments, configure `Paymob:BaseUrl`, `Paymob:PublicKey`, `Paymob:SecretKey`, and `Paymob:Hmac`.

### Database

```bash
dotnet ef database update --project BookStore
```

### Run

```bash
dotnet run --project BookStore
```

The application seeds default roles, an administrator account, and sample catalog data on first startup.

For detailed setup instructions, see [**docs/GETTING_STARTED_AND_CONFIGURATION.md**](docs/GETTING_STARTED_AND_CONFIGURATION.md).

### Tests

```bash
dotnet test
```

Runs the automated test suite (103 unit tests covering controllers, services, idempotency, and HMAC validators).

### Local Paymob Testing

The project supports a Development-only payment callback so the Paymob
checkout flow can be tested locally without exposing the application
through a public tunnel.

Development:

```text
Paymob Checkout
→ Browser Redirect
→ /Payment/PaymentResult
→ Development validation (redirect HMAC + amount, currency, order, user)
→ Payment status update
```

Production:

```text
Paymob
→ /Payment/Webhook
→ HMAC validation
→ Payment processing
→ Database
```

The Development callback is intentionally disabled as a payment-confirmation
mechanism outside the Development environment.

> **Security boundary:** In Development, payment status can be processed from the Paymob browser callback because the real Paymob server-to-server webhook cannot reach localhost. Production payment confirmation must rely on the verified Paymob webhook and HMAC validation. The Development flow is a testing convenience, not production-grade payment verification. Keep `ASPNETCORE_ENVIRONMENT` set to `Production` in any deployed environment, and keep `Paymob:PublicKey` / `Paymob:SecretKey` / `Paymob:Hmac` in user-secrets or environment variables (never in source control). The Development redirect is also HMAC-verified, so `Paymob:Hmac` must be configured locally.

---

## ☁️ Deployment

BookStore is deployed to **MonsterASP.NET** (IIS shared hosting) using **GitHub Actions** and **Web Deploy (`msdeploy`)**. Every push to the `main` branch automatically builds, runs the test suite, and deploys the application while preserving server-side uploads (`wwwroot/Images`), runtime data (`App_Data`, `logs`), and `appsettings.Production.json`.

See [**docs/CI_CD_AND_DEPLOYMENT.md**](docs/CI_CD_AND_DEPLOYMENT.md) for deployment details.

---

## 📖 Documentation

The `docs/` directory contains detailed documentation for:

- [Architecture](docs/ARCHITECTURE_OVERVIEW.md)
- [Getting Started](docs/GETTING_STARTED_AND_CONFIGURATION.md)
- [Business Rules](docs/FUNCTIONAL_FEATURES_AND_BUSINESS_RULES.md)
- [Authentication & Authorization](docs/AUTHENTICATION_AND_AUTHORIZATION.md)
- [Database & Data Access](docs/DATABASE_AND_DATA_ACCESS.md)
- [API & Integrations](docs/API_AND_INTEGRATIONS_SPEC.md)
- [Cross-Cutting Concerns](docs/CROSS_CUTTING_CONCERNS.md)
- [CI/CD & Deployment](docs/CI_CD_AND_DEPLOYMENT.md)
- [Testing](docs/TESTING_AND_QUALITY_ASSURANCE.md)
- [Security](docs/SECURITY_AND_COMPLIANCE.md)

---

## 👤 Author & License

- **Author:** Khaled Ahmed
- **LinkedIn:** https://www.linkedin.com/in/khaled-ahmed-53a3a4295/
- **GitHub:** https://github.com/Khaled91067
- **License:** MIT License
