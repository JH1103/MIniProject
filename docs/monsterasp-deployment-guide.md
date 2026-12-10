# Deploy Kota Permai Clubhouse to MonsterASP.NET (free)

Beginner-friendly guide to publish this ASP.NET Core MVC app on **MonsterASP.NET** free hosting (ASP.NET Core + SQL Server, Web Deploy / FTP). Features are unchanged; you only configure production secrets and publish.

> Same guide path in the Project store: `docs/monsterasp-deployment-guide.md`.

---

## What you will need

- This repository (branch with production hosting prep).
- A Windows PC with **Visual Studio 2022** (or later) **or** the .NET 10 SDK for CLI/FTP publish.
- A free **MonsterASP.NET** account.
- An email mailbox you can use for SMTP (Gmail app password, SendGrid, etc.) if you want password-reset / booking emails.

**Fallbacks (optional):**

| Host | Use when |
|------|----------|
| **Somee.com** | MonsterASP signup/plan is unavailable; similar free ASP.NET + SQL + FTP. Connection string and env vars differ slightly — follow Somee’s panel labels. |
| **trycloudflare** (`cloudflared tunnel`) | **Demo-only** local expose of your PC. Not a production host: no managed SQL, sleeps when your machine is off, URL changes unless you pay for a named tunnel. |

---

## 1. Sign up and create the site

1. Open [https://www.monsterasp.net](https://www.monsterasp.net) and create a free account.
2. In the control panel, create a new **ASP.NET Core** website (free plan).
3. Note your site URL (often `https://YOUR_SITE.monsterasp.net`) and the **.NET / ASP.NET Core** runtime version. This app targets **.NET 10** — pick a matching runtime if the panel offers one; if only .NET 8/9 is listed, confirm with MonsterASP support before publishing.
4. Create a **SQL Server** database on the free plan. Save:
   - Server name / host  
   - Database name  
   - SQL username  
   - SQL password  

---

## 2. Connection string and environment variables

Do **not** put passwords in `appsettings.Production.json` (that file is intentionally empty of secrets). Set values in the MonsterASP **Configuration / Environment / Connection strings** UI (names vary by panel).

### Connection string

Name: `DefaultConnection`  
(ASP.NET Core also accepts env var `ConnectionStrings__DefaultConnection`.)

Example shape (replace placeholders):

```text
Server=YOUR_SQL_HOST;Database=YOUR_DB_NAME;User Id=YOUR_SQL_USER;Password=YOUR_SQL_PASSWORD;TrustServerCertificate=True;MultipleActiveResultSets=true
```

### Required / recommended environment variables

| Variable | Purpose | Example |
|----------|---------|---------|
| `ASPNETCORE_ENVIRONMENT` | Must be `Production` on the host | `Production` |
| `ConnectionStrings__DefaultConnection` | SQL Server (if not set via connection-strings UI) | see above |
| `Seed__Administrator__Email` | First admin login email | `you@example.com` |
| `Seed__Administrator__Password` | First admin password (strong) | *(your secret)* |
| `Seed__Administrator__FullName` | Optional display name | `Site Admin` |
| `Seed__DemoAccounts` | Keep `false` on public hosts | `false` |
| `Email__Enabled` | Turn email on/off | `true` |
| `Email__FromAddress` | Real From mailbox | same as SMTP user for Gmail |
| `Email__FromName` | Display name | `Kota Permai Clubhouse` |
| `Email__Smtp__Host` | SMTP server | `smtp.gmail.com` |
| `Email__Smtp__Port` | Usually `587` | `587` |
| `Email__Smtp__EnableSsl` | Usually `true` | `true` |
| `Email__Smtp__UserName` | SMTP username | your mailbox |
| `Email__Smtp__Password` | SMTP password / app password | *(your secret)* |
| `Email__AllowFileFallback` | Must stay `false` in Production | `false` |

**Demo accounts** (`admin@kotapermai.local`, etc.) are **not** seeded in Production unless you set `Seed__DemoAccounts=true` and `Seed__DemoPasswords__*`. Prefer a single configured Administrator, then create staff/members in the UI.

---

## 3. Publish from Visual Studio (Web Deploy)

1. Copy the template:

   `MIniProject/Properties/PublishProfiles/MonsterASP.pubxml.template`  
   →  
   `MIniProject/Properties/PublishProfiles/MonsterASP.pubxml`

2. Edit `MonsterASP.pubxml`: replace `YOUR_*` placeholders with Web Deploy values from MonsterASP (server URL, site name, username). **Do not commit** the filled `.pubxml` (it is gitignored).
3. In Visual Studio: right-click **MIniProject** → **Publish** → select the profile → enter the Web Deploy password when prompted.
4. Configuration: **Release**, target runtime **win-x64**, deployment mode **Framework-dependent** (host already has the ASP.NET Core shared runtime).
5. Publish. Browse `https://YOUR_SITE.monsterasp.net`.

The template sets `EnvironmentName` to `Production` so HTTPS redirection, HSTS, and the friendly `/Home/Error` page apply (no developer exception page).

---

## 4. Publish by FTP (CLI)

From the repo root on a machine with the .NET 10 SDK:

```bash
dotnet publish MIniProject/MIniProject.csproj -c Release -r win-x64 --self-contained false -o ./publish-out
```

Upload the **contents** of `publish-out` to the site’s web root via FTP/SFTP (FileZilla, WinSCP, or VS FTP profile). Include:

- `MIniProject.dll` / `.exe` / `.deps.json` / `.runtimeconfig.json`
- `web.config` (generated for IIS in-process hosting)
- `wwwroot/` (images, CSS, JS)
- `appsettings.json` and `appsettings.Production.json` (no secrets)
- QuestPDF / Skia native binaries under the runtimes folders (included automatically by publish)

Then set environment variables in the control panel (section 2) and recycle the app pool if the panel has that action.

---

## 5. Database: auto-migrate / seed vs manual SQL

### What the app does on startup

1. Detects **legacy int primary keys** and recreates that database for prefixed string IDs (`F0001`, `B0001`, …). **Back up first** if you still need old data.
2. On an **empty** SQL Server database: creates the schema from the current model, stamps EF migration history, then runs idempotent ensure scripts.
3. On an **existing** database: runs `MigrateAsync` plus the same ensure scripts.
4. Seeds membership plans, Kota Permai facilities, equipment catalog (no secrets).
5. Creates the **Administrator** from `Seed__Administrator__*` when Email + Password are set.

### If the host blocks auto-migration

Generate an idempotent SQL script on your PC and run it in MonsterASP’s SQL tool (or SSMS):

```bash
dotnet ef migrations script --idempotent -o migrate.sql \
  --project MIniProject/MIniProject.csproj \
  --startup-project MIniProject/MIniProject.csproj
```

Install the EF tool once if needed: `dotnet tool install -g dotnet-ef`.

**Note:** This project’s checked-in migrations are incremental (not a full InitialCreate). On a brand-new empty database, **startup EnsureCreated + stamp** (or the host allowing the first app start) is the supported path. Use the idempotent script mainly for hosts that already have a baseline schema / history, or after the first successful schema create when applying later migrations offline.

---

## 6. First login and change passwords

1. Open the site URL → **Sign in**.
2. Use the Administrator email/password you set in `Seed__Administrator__*`.
3. Immediately change that password (account / profile flow, or create a new admin and disable the old one).
4. Create Staff and Member accounts from Admin UI — do not enable demo seeding on a public site.
5. If you temporarily enabled demo accounts, change **every** demo password or delete those users.

---

## 7. Test checklist

- [ ] Home page loads over HTTPS; HTTP redirects to HTTPS.
- [ ] Unknown URL shows the friendly error page (not a yellow developer exception page).
- [ ] Admin can sign in; staff/member roles work after you create them.
- [ ] Facilities list shows seeded Kota Permai facilities and images (`wwwroot/images`).
- [ ] Create a booking; payment / receipt PDF downloads (QuestPDF Community licence is set in code).
- [ ] Reports PDF export works.
- [ ] Forgot-password email sends when SMTP is configured (or fails with a clear message if not).
- [ ] After an app recycle, data remains (SQL Server persistence).

### QuestPDF on Windows / IIS

- Licence: `QuestPDF.Settings.License = LicenseType.Community` at startup.
- Publish as **win-x64** framework-dependent so native Skia bits for Windows are present.
- Default PDFs use QuestPDF’s built-in fonts — **no custom font install** is required for stock receipts/reports. If you later add custom `.ttf` files, deploy them with the app and register them in code.

---

## 8. Troubleshooting

| Symptom | What to check |
|---------|----------------|
| Site 500 on first request | Connection string; SQL firewall/user rights; stdout logs if MonsterASP exposes them; `ASPNETCORE_ENVIRONMENT=Production`. |
| “Connection string DefaultConnection is required” | Env var / connection-strings UI not applied; recycle app after saving. |
| Cannot log in / no admin | `Seed__Administrator__Email` and `Seed__Administrator__Password` set before first start; password meets length/complexity rules (8+, upper, lower, digit). |
| Images/CSS missing | Confirm `wwwroot` uploaded; IIS static files; hard-refresh browser. |
| PDF download fails | Confirm `win-x64` publish; native QuestPDF/Skia files present; try recycling app pool. |
| Email never arrives | `Email__Smtp__*` and `Email__FromAddress`; Gmail needs an app password; Production never writes `App_Data/emails`. |
| HTTPS loop / wrong scheme | Forwarded headers are enabled in the app; ensure the host sends `X-Forwarded-Proto`. |
| Schema / migration errors | See section 5; empty DB should self-create on first start; legacy int-PK DBs are wiped and recreated. |

---

## 9. Free-plan caveats (verify on MonsterASP)

Confirm these against the **current** free-plan FAQ — limits change:

- Idle sleep / cold start delays.
- Disk space and SQL size caps.
- Bandwidth or request limits.
- Custom domain / SSL options on free vs paid.
- Whether **always-on** or WebJobs are restricted.
- Outbound SMTP: some free hosts block port 587 — use a provider API or ask support.
- .NET runtime version availability (**this app needs .NET 10**).
- Auto-migrate / elevated SQL permissions may be limited — use the manual script path if needed.

---

## 10. Local Release publish check (developers)

```bash
dotnet publish MIniProject/MIniProject.csproj -c Release -r win-x64 --self-contained false -o ./publish-out
```

Confirm `publish-out/wwwroot` and QuestPDF-related native assets exist.

Throwaway SQLite startup smoke test (never commit the DB file):

```bash
export ASPNETCORE_ENVIRONMENT=Production
export ConnectionStrings__DefaultConnection="Data Source=/tmp/kp-smoke.db"
export DATABASE_PROVIDER=Sqlite
export Seed__Administrator__Email="admin@example.com"
export Seed__Administrator__Password="Admin@12345"
export Seed__DemoAccounts=false
# Run briefly, then Ctrl+C — SQL Server is not required on the build VM.
dotnet publish-out/MIniProject.dll
# or: dotnet run -c Release --project MIniProject/MIniProject.csproj --no-build
```

---

## Related repo files

- `MIniProject/appsettings.Production.json` — Production defaults, no secrets  
- `MIniProject/Properties/PublishProfiles/MonsterASP.pubxml.template` — Web Deploy/FTP placeholders  
- `MIniProject/Program.cs` — HTTPS, HSTS, forwarded headers, exception handler  
- `MIniProject/Data/DbSeeder.cs` — schema create/migrate + configured admin seed  
