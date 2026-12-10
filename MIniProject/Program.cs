using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MIniProject.Data;
using MIniProject.Models;
using MIniProject.Services;
using QuestPDF.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// QuestPDF Community licence (receipts / reports). Must be set before GeneratePdf.
QuestPDF.Settings.License = LicenseType.Community;

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    if (builder.Environment.IsProduction())
    {
        throw new InvalidOperationException(
            "Connection string 'DefaultConnection' is required in Production. " +
            "Set ConnectionStrings__DefaultConnection (or the host connection-string UI) to your SQL Server database.");
    }

    connectionString =
        "Server=(localdb)\\mssqllocaldb;Database=KotaPermaiClubhouse;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True";
}

var databaseProvider = builder.Configuration["Database:Provider"]
    ?? Environment.GetEnvironmentVariable("DATABASE_PROVIDER");
var useSqlite = string.Equals(databaseProvider, "Sqlite", StringComparison.OrdinalIgnoreCase)
    || connectionString.Contains("Data Source=", StringComparison.OrdinalIgnoreCase)
    || connectionString.Contains("Filename=", StringComparison.OrdinalIgnoreCase);

builder.Services.AddDbContext<ApplicationDbContext>(options =>
{
    if (useSqlite)
    {
        options.UseSqlite(connectionString);
    }
    else
    {
        options.UseSqlServer(connectionString);
    }
});

builder.Services
    .AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.Password.RequiredLength = 8;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = false;
        options.User.RequireUniqueEmail = true;
        options.SignIn.RequireConfirmedAccount = false;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

var emailSection = builder.Configuration.GetSection(EmailOptions.SectionName);
builder.Services.Configure<EmailOptions>(emailSection);
builder.Services.PostConfigure<EmailOptions>(options =>
{
    // Accept Email:FromEmail as an alias when FromAddress was left at the shipped .local default.
    if (!string.IsNullOrWhiteSpace(options.FromEmail) &&
        (string.IsNullOrWhiteSpace(options.FromAddress) ||
         string.Equals(options.FromAddress, EmailOptions.DefaultLocalFromAddress, StringComparison.OrdinalIgnoreCase)))
    {
        options.FromAddress = options.FromEmail.Trim();
    }
});
builder.Services.Configure<SeedOptions>(builder.Configuration.GetSection(SeedOptions.SectionName));
var resetLinkHours = emailSection.GetValue("ResetLinkExpiryHours", 1);
builder.Services.Configure<DataProtectionTokenProviderOptions>(options =>
{
    options.TokenLifespan = TimeSpan.FromHours(Math.Max(1, resetLinkHours));
});

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/AccessDenied";
});

// Shared hosting (MonsterASP / IIS reverse proxy): honour X-Forwarded-Proto for HTTPS redirects.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Proxies on shared hosts are not known in advance.
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddSingleton<IAppEmailSender, ConfigurableEmailSender>();
builder.Services.AddScoped<PasswordResetService>();
builder.Services.AddScoped<BookingNotificationService>();
builder.Services.AddScoped<BookingService>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<FacilityOperationsService>();
builder.Services.AddScoped<ReportService>();
builder.Services.AddScoped<ReportPdfService>();
builder.Services.AddScoped<ReceiptPdfService>();
builder.Services.AddScoped<PrefixedIdGenerator>();
builder.Services.AddScoped<GlobalSearchService>();
builder.Services.AddControllersWithViews();

var app = builder.Build();

app.UseForwardedHeaders();

LogEmailOptions(app);

await DbSeeder.SeedAsync(app.Services);

// Development keeps the detailed exception page for unhandled 500s.
// Friendly status pages (404 etc.) still apply in Development via status-code re-execute.
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

// Re-execute blank 404/403/401/etc. into the in-layout Error view.
app.UseStatusCodePagesWithReExecute("/Home/Error", "?statusCode={0}");

// Disable status-code re-execute for /api and static-file paths (keep raw status).
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? string.Empty;
    if (path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) || Path.HasExtension(path))
    {
        var feature = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>();
        if (feature is not null)
        {
            feature.Enabled = false;
        }
    }

    await next();
});

app.UseHttpsRedirection();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

app.Run();

static void LogEmailOptions(WebApplication app)
{
    var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("EmailStartup");
    var options = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<EmailOptions>>().Value;
    var resolvedFrom = options.ResolveFromAddress();
    var host = string.IsNullOrWhiteSpace(options.Smtp.Host) ? "(empty)" : options.Smtp.Host;
    var userSet = !string.IsNullOrWhiteSpace(options.Smtp.UserName);

    logger.LogInformation(
        "Email options bound: Enabled={Enabled}, FromAddress={FromAddress}, ResolvedFrom={ResolvedFrom}, SmtpHost={Host}, SmtpPort={Port}, SmtpUserSet={UserSet}, AllowFileFallback={Fallback}",
        options.Enabled,
        options.FromAddress,
        resolvedFrom,
        host,
        options.Smtp.Port,
        userSet,
        options.AllowFileFallback);

    // Detailed SMTP setup warnings are Development-oriented; Production logs a short note only.
    if (app.Environment.IsDevelopment())
    {
        if (options.IsSmtpConfigured &&
            string.Equals(resolvedFrom, EmailOptions.DefaultLocalFromAddress, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning(
                "Email:FromAddress is still the default .local placeholder while SMTP Host is configured. " +
                "Set user secret Email:FromAddress (or Email:FromEmail) to your SMTP mailbox — for Gmail, use the same value as Email:Smtp:UserName.");
        }
        else if (!options.IsSmtpConfigured)
        {
            logger.LogWarning(
                "Email:Smtp:Host is empty. Password reset and booking confirmation will not reach real inboxes " +
                "(Development may write App_Data/emails when AllowFileFallback is true).");
        }
    }
    else if (!options.IsSmtpConfigured)
    {
        logger.LogInformation(
            "SMTP Host is not configured. Configure Email__Smtp__* environment variables for password-reset and booking emails.");
    }
}
