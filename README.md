# Kota Permai Golf & Country Club — Facilities Booking System

ASP.NET Core MVC (C# / .NET 10) booking platform inspired by **Kota Permai Golf & Country Club** (Kota Kemuning, Shah Alam).

## Facilities seeded from the club

| Facility | Category |
|----------|----------|
| Permai Ballroom | Banquet |
| Danau Function Room | Meeting |
| VIP Room | Meeting |
| Indoor Badminton Court | Sports |
| Tennis Court | Sports |
| Squash Court | Sports |
| Pickleball Court | Sports |
| Table Tennis | Sports |
| Olympic Lap Pool | Sports |
| Gymnasium | Sports |
| Driving Range Bay | Golf |
| Multi-Purpose Room | Leisure |

Photos are stored under `MIniProject/wwwroot/images/`.

### Sample pricing (MYR)

| Membership | Annual fee |
|------------|------------|
| Individual | 7,000 |
| Family | 12,500 |
| Premium | 35,000 |

Facility hourly rates range from member-included (pool/gym) to sports courts (~RM12–45/hr), driving range (RM48/hr), function rooms (RM180–380/hr) and Permai Ballroom (RM1,200/hr).

## Modules

1. Booking Management  
2. Facility & Inventory Registry  
3. Membership & Subscription  
4. Visitor Access & Check-in  
5. Payment & Billing (card details / e-wallet QR)  
6. Reporting & Analytics  

## Demo accounts

Seeded on Development startups when `Seed:DemoAccounts` is `true` (see `appsettings.Development.json`). Passwords come from `Seed:DemoPasswords` (or env vars) — not from Production config. After a DB recreate (e.g. prefixed-ID migration), demo users are restored automatically in Development.

| Role | Email | Password | Typical Id |
|------|-------|----------|------------|
| Administrator | `admin@kotapermai.local` | `Admin@12345` | `A0001` |
| Staff | `staff@kotapermai.local` | `Staff@12345` | `S0001` |
| Member (Family) | `member@kotapermai.local` | `Member@12345` | `M0001` |
| Member (Individual) | `member2@kotapermai.local` | `Member@12345` | `M0002` |
| Member (Premium) | `member3@kotapermai.local` | `Member@12345` | `M0003` |

Legacy `@clubhouse.local` admin/staff/member accounts still work with the same passwords in Development.

Facilities (`F0001`…), membership plans (`P0001`…), and equipment catalog are also reseeded when empty.

**Production** seeds only the Administrator from `Seed__Administrator__Email` / `Seed__Administrator__Password` (host environment). See [docs/monsterasp-deployment-guide.md](docs/monsterasp-deployment-guide.md).

## Prefixed primary keys

Domain entities use human-readable string primary keys: **first letter + zero-padded number** (e.g. `M0001`, `F0001`, `B0001`). Codes are assigned on insert via `PrefixedIdGenerator` / `SaveChanges`.

| Prefix | Entity |
|--------|--------|
| A | Administrator (AspNetUsers) |
| M | Member (AspNetUsers) |
| S | Staff (AspNetUsers) |
| F | Facility |
| B | Booking |
| E | EquipmentCatalogEntry |
| I | InventoryItem |
| R | EquipmentRental |
| G | Guest |
| P | MembershipPlan |
| U | Subscription |
| N | Invoice |
| T | PaymentTransaction |
| Q | RefundRequest |
| H | MemberCheckIn |
| W | WaitingListEntry |
| D | FacilityBlockOut |
| L | AuditLog |
| Y | SystemSetting |

**Migration note (data risk):** Domain PKs on current `master` are already `nvarchar` prefixed codes. LocalDB/SQL Server databases that still use **integer** PKs are detected at startup and **recreated** (all rows dropped, then demo seed reapplied). That preserves the schema but **does not map old integer rows into prefixed IDs** — export anything you care about before upgrading those legacy DBs. AspNetUsers keep Identity’s string key: new accounts get `M####` / `S####` / `A####` at create time; login is unchanged. Business invoice numbers (`INV-…`, `MEM-…`, `EQ-…`) remain separate from invoice primary keys (`N####`).

## Run

```bash
cd MIniProject
dotnet run --launch-profile http
```

Data is stored in SQL Server LocalDB (`KotaPermaiClubhouse`) per `appsettings.json`.

## Email (password reset & booking confirmation)

Real inbox delivery requires SMTP. With an empty `Email:Smtp:Host`, Development writes message files under `MIniProject/App_Data/emails/` only when `Email:AllowFileFallback` is `true` (default in `appsettings.Development.json`). Outside Development, missing SMTP returns a clear error to the user — there is no silent “success”.

**Do not commit real SMTP credentials.** Use user secrets or environment variables (ASP.NET Core double-underscore form).

### Required settings for real SMTP

| Setting | Env var | Purpose |
|---------|---------|---------|
| `Email:Enabled` | `Email__Enabled` | Must be `true` |
| `Email:FromAddress` | `Email__FromAddress` | From address (must be allowed by your SMTP provider) |
| `Email:FromName` | `Email__FromName` | Display name |
| `Email:Smtp:Host` | `Email__Smtp__Host` | SMTP host (required for real delivery) |
| `Email:Smtp:Port` | `Email__Smtp__Port` | Usually `587` (STARTTLS) or `465` |
| `Email:Smtp:EnableSsl` | `Email__Smtp__EnableSsl` | Usually `true` |
| `Email:Smtp:UserName` | `Email__Smtp__UserName` | SMTP auth username |
| `Email:Smtp:Password` | `Email__Smtp__Password` | SMTP auth password / app password |
| `Email:OtpExpiryMinutes` | `Email__OtpExpiryMinutes` | Forgot-password OTP lifetime (default 15) |
| `Email:ResetLinkExpiryHours` | `Email__ResetLinkExpiryHours` | Reset-link token lifetime (default 1) |
| `Email:AllowFileFallback` | `Email__AllowFileFallback` | Dev-only local file write when Host is empty |

### Configure with user secrets (recommended locally)

```bash
cd MIniProject
dotnet user-secrets set "Email:Smtp:Host" "smtp.your-provider.example"
dotnet user-secrets set "Email:Smtp:Port" "587"
dotnet user-secrets set "Email:Smtp:EnableSsl" "true"
dotnet user-secrets set "Email:Smtp:UserName" "your-smtp-username"
dotnet user-secrets set "Email:Smtp:Password" "your-smtp-password-or-app-password"
dotnet user-secrets set "Email:FromAddress" "noreply@your-domain.example"
dotnet user-secrets set "Email:FromName" "Kota Permai Clubhouse"
```

Or set the `Email__Smtp__*` environment variables above before `dotnet run`.

Forgot password validates that the email belongs to a **registered member**; unknown addresses show an error (no silent success). It sends a 6-digit OTP and a reset link when delivery succeeds.

### When booking confirmation email sends

Confirmation mail is sent only when a booking reaches **Confirmed** (same SMTP path as password reset):

| Path | When email sends |
|------|------------------|
| Instant confirm + amount RM 0 | Immediately on create |
| Instant confirm + paid amount | After successful card/e-wallet payment |
| Approval-required + amount RM 0 | After staff approve |
| Approval-required + paid amount | After staff approve **and** member pays |

Holds (`AwaitingPayment` / `Pending`) do **not** send a “confirmed” email. SMTP failures after confirm/pay are shown as a warning on the page (payment/booking still succeeds) and are logged with host/from/to detail.

### Gmail user secrets

For Gmail, `Email:FromAddress` must be the authenticated Gmail address (or a verified Send As alias)—not `noreply@kotapermai.local`. Example:

```bash
dotnet user-secrets set "Email:Smtp:Host" "smtp.gmail.com"
dotnet user-secrets set "Email:Smtp:Port" "587"
dotnet user-secrets set "Email:Smtp:EnableSsl" "true"
dotnet user-secrets set "Email:Smtp:UserName" "you@gmail.com"
dotnet user-secrets set "Email:Smtp:Password" "your-app-password"
dotnet user-secrets set "Email:FromAddress" "you@gmail.com"
```

`Email:FromEmail` is accepted as an alias for `FromAddress`. If `FromAddress` is still the shipped `.local` default and `Smtp:UserName` looks like an email, the app uses the username as From (and logs a warning). Startup logs whether Email options bound from configuration/user-secrets (host set, from address, credentials present—never the password).

## Hosting (MonsterASP.NET)

Production publish / env-var setup for free public hosting: [docs/monsterasp-deployment-guide.md](docs/monsterasp-deployment-guide.md). Publish profile template: `MIniProject/Properties/PublishProfiles/MonsterASP.pubxml.template`.

## Reference

Club information based on [kotapermai.com.my](https://www.kotapermai.com.my/).
