using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MIniProject.Models;
using MIniProject.Services;

namespace MIniProject.Data;

public static class DbSeeder
{
    public const string ClubName = "Kota Permai Golf & Country Club";

    public static async Task SeedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ApplicationDbContext>();
        var userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
        var ids = sp.GetRequiredService<PrefixedIdGenerator>();
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbSeeder");
        var seedOptions = sp.GetRequiredService<IOptions<SeedOptions>>().Value;

        await EnsureDatabaseSchemaAsync(db, logger);

        foreach (var role in AppRoles.All)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new IdentityRole(role));
            }
        }

        await EnsureSystemSettingsAsync(db, ids);

        var nameSetting = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == "ClubhouseName");
        if (nameSetting is not null && nameSetting.Value != ClubName)
        {
            nameSetting.Value = ClubName;
        }

        await SeedMembershipPlansAsync(db, ids);
        await SeedKotaPermaiFacilitiesAsync(db, ids);
        await SeedEquipmentCatalogAsync(db, ids);
        await EnsureFacilityInventoryAsync(db, ids);
        await BackfillEquipmentCatalogAsync(db, ids);

        await db.SaveChangesAsync();

        await SeedConfiguredAdministratorAsync(userManager, db, ids, seedOptions, logger);

        // Demo accounts only when Seed:DemoAccounts is true (Development appsettings enables this).
        if (seedOptions.DemoAccounts)
        {
            await SeedDemoAccountsAsync(userManager, db, ids, seedOptions, logger);
        }
        else
        {
            logger.LogInformation("Skipping demo account seed (Seed:DemoAccounts is false).");
        }

        var facilityCount = await db.Facilities.CountAsync();
        var memberCount = await userManager.GetUsersInRoleAsync(AppRoles.Member);
        var staffCount = await userManager.GetUsersInRoleAsync(AppRoles.Staff);
        var adminCount = await userManager.GetUsersInRoleAsync(AppRoles.Administrator);
        logger.LogInformation(
            "Seed complete: facilities={Facilities}, plans={Plans}, members={Members}, staff={Staff}, admins={Admins}",
            facilityCount,
            await db.MembershipPlans.CountAsync(),
            memberCount.Count,
            staffCount.Count,
            adminCount.Count);
    }

    /// <summary>
    /// Empty SQL Server: create schema from the current model (prefixed string PKs), then stamp
    /// EF migration history so later startups do not re-run additive migrations against an
    /// already-current schema. Existing DBs: MigrateAsync + idempotent Ensure* scripts.
    /// Legacy int-PK databases are recreated (see <see cref="EnsurePrefixedIdSchemaAsync"/>).
    /// Non-SQL Server (throwaway SQLite verify): EnsureCreated only.
    /// </summary>
    private static async Task EnsureDatabaseSchemaAsync(ApplicationDbContext db, ILogger logger)
    {
        await EnsurePrefixedIdSchemaAsync(db, logger);

        if (!db.Database.IsSqlServer())
        {
            await db.Database.EnsureCreatedAsync();
            return;
        }

        var created = await db.Database.EnsureCreatedAsync();
        if (created)
        {
            logger.LogInformation(
                "Created SQL Server schema from the current model (empty database). " +
                "Stamping EF migrations as applied so MigrateAsync stays a no-op.");
            await StampAllMigrationsAsAppliedAsync(db, logger);
        }
        else
        {
            // Apply EF migrations (drops Announcements / VisitorPasses / BookingGuests on older DBs).
            // If history is missing after a prior EnsureCreated, additive migrations may fail —
            // fall through to idempotent Ensure* scripts below.
            try
            {
                await db.Database.MigrateAsync();
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "MigrateAsync failed (common when schema was created with EnsureCreated without migration history). " +
                    "Continuing with idempotent schema ensures. " +
                    "Manual alternative: dotnet ef migrations script --idempotent -o migrate.sql");
                await StampAllMigrationsAsAppliedAsync(db, logger);
            }
        }

        await DropRemovedFeatureTablesAsync(db);
        await EnsureSubscriptionSchemaAsync(db);
        await EnsureMemberCheckInTableAsync(db);
        await EnsureClearanceSchemaAsync(db);
        await EnsureEquipmentRentalTableAsync(db);
        await EnsureEquipmentRentalPickupSchemaAsync(db);
        await EnsureStaffActorAuditSchemaAsync(db);
        await EnsureEquipmentCatalogTableAsync(db);
        await EnsureFacilitySlotCapacitySchemaAsync(db);
    }

    private static async Task StampAllMigrationsAsAppliedAsync(ApplicationDbContext db, ILogger logger)
    {
        await db.Database.ExecuteSqlRawAsync(
            """
            IF OBJECT_ID(N'[__EFMigrationsHistory]', N'U') IS NULL
            BEGIN
                CREATE TABLE [__EFMigrationsHistory] (
                    [MigrationId] nvarchar(150) NOT NULL,
                    [ProductVersion] nvarchar(32) NOT NULL,
                    CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
                );
            END
            """);

        var productVersion = typeof(DbContext).Assembly.GetName().Version?.ToString(3) ?? "10.0.0";
        var migrations = db.Database.GetMigrations().ToList();
        foreach (var migrationId in migrations)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                IF NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = {migrationId})
                    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
                    VALUES ({migrationId}, {productVersion});
                """);
        }

        logger.LogInformation("Stamped {Count} EF migration(s) as applied.", migrations.Count);
    }

    private static async Task SeedConfiguredAdministratorAsync(
        UserManager<ApplicationUser> userManager,
        ApplicationDbContext db,
        PrefixedIdGenerator ids,
        SeedOptions seedOptions,
        ILogger logger)
    {
        var admin = seedOptions.Administrator;
        if (!admin.IsConfigured)
        {
            var existingAdmins = await userManager.GetUsersInRoleAsync(AppRoles.Administrator);
            if (existingAdmins.Count == 0)
            {
                logger.LogWarning(
                    "No Administrator configured and none exist in the database. " +
                    "Set Seed__Administrator__Email and Seed__Administrator__Password on the host, " +
                    "or enable Seed:DemoAccounts for local Development.");
            }

            return;
        }

        await EnsureUserAsync(
            userManager,
            db,
            ids,
            email: admin.Email.Trim(),
            fullName: string.IsNullOrWhiteSpace(admin.FullName) ? "System Administrator" : admin.FullName.Trim(),
            password: admin.Password,
            role: AppRoles.Administrator,
            planName: null);

        logger.LogInformation("Ensured configured Administrator account {Email}.", admin.Email.Trim());
    }

    private static async Task SeedDemoAccountsAsync(
        UserManager<ApplicationUser> userManager,
        ApplicationDbContext db,
        PrefixedIdGenerator ids,
        SeedOptions seedOptions,
        ILogger logger)
    {
        var adminPassword = FirstNonEmpty(seedOptions.DemoPasswords.Administrator, seedOptions.Administrator.Password);
        var staffPassword = seedOptions.DemoPasswords.Staff;
        var memberPassword = seedOptions.DemoPasswords.Member;

        if (string.IsNullOrWhiteSpace(adminPassword) ||
            string.IsNullOrWhiteSpace(staffPassword) ||
            string.IsNullOrWhiteSpace(memberPassword))
        {
            logger.LogWarning(
                "Seed:DemoAccounts is enabled but DemoPasswords (Administrator/Staff/Member) are incomplete. " +
                "Set Seed__DemoPasswords__* (Development appsettings ships local demo values). Skipping demo users.");
            return;
        }

        // Demo accounts (prefixed AspNetUsers Ids: A#### / S#### / M####).
        await EnsureUserAsync(userManager, db, ids,
            email: "admin@kotapermai.local",
            fullName: "System Administrator",
            password: adminPassword,
            role: AppRoles.Administrator,
            planName: null);

        await EnsureUserAsync(userManager, db, ids,
            email: "staff@kotapermai.local",
            fullName: "Clubhouse Staff",
            password: staffPassword,
            role: AppRoles.Staff,
            planName: null);

        await EnsureUserAsync(userManager, db, ids,
            email: "member@kotapermai.local",
            fullName: "Aisha Rahman",
            password: memberPassword,
            role: AppRoles.Member,
            planName: "Family");

        // Extra sample members across plans so booking/member lists are non-empty after DB recreate.
        await EnsureUserAsync(userManager, db, ids,
            email: "member2@kotapermai.local",
            fullName: "Daniel Tan",
            password: memberPassword,
            role: AppRoles.Member,
            planName: "Individual");

        await EnsureUserAsync(userManager, db, ids,
            email: "member3@kotapermai.local",
            fullName: "Mei Ling Wong",
            password: memberPassword,
            role: AppRoles.Member,
            planName: "Premium");

        // Keep legacy demo emails working for existing docs/tests.
        await EnsureUserAsync(userManager, db, ids,
            email: "admin@clubhouse.local",
            fullName: "System Administrator (Legacy)",
            password: adminPassword,
            role: AppRoles.Administrator,
            planName: null);

        await EnsureUserAsync(userManager, db, ids,
            email: "staff@clubhouse.local",
            fullName: "Clubhouse Staff (Legacy)",
            password: staffPassword,
            role: AppRoles.Staff,
            planName: null);

        await EnsureUserAsync(userManager, db, ids,
            email: "member@clubhouse.local",
            fullName: "Aisha Rahman (Legacy)",
            password: memberPassword,
            role: AppRoles.Member,
            planName: "Family");

        logger.LogInformation("Demo accounts seeded (Development / Seed:DemoAccounts). Change passwords before any public host.");
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    /// <summary>
    /// Legacy LocalDB databases with integer domain PKs cannot be altered safely in place
    /// (every FK, Identity-adjacent user reference, and cascade path must be rebuilt).
    /// Detect int Facilities.Id and recreate so seed data gets PREFIX#### codes.
    /// <para>
    /// Risk: this destroys existing rows. Export before upgrading a legacy int-PK database.
    /// Current string-PK databases are left untouched.
    /// </para>
    /// </summary>
    private static async Task EnsurePrefixedIdSchemaAsync(ApplicationDbContext db, ILogger logger)
    {
        if (!await db.Database.CanConnectAsync())
        {
            return;
        }

        var needsReset = false;
        try
        {
            if (db.Database.IsSqlServer())
            {
                await using var cmd = db.Database.GetDbConnection().CreateCommand();
                if (cmd.Connection!.State != System.Data.ConnectionState.Open)
                {
                    await cmd.Connection.OpenAsync();
                }

                cmd.CommandText = """
                    SELECT DATA_TYPE
                    FROM INFORMATION_SCHEMA.COLUMNS
                    WHERE TABLE_NAME = N'Facilities' AND COLUMN_NAME = N'Id';
                    """;
                var type = (await cmd.ExecuteScalarAsync()) as string;
                if (string.Equals(type, "int", StringComparison.OrdinalIgnoreCase))
                {
                    needsReset = true;
                }
            }
            else
            {
                // Non-SQL Server verify DBs are created from the current string-PK model.
                needsReset = false;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not inspect Facilities.Id type; continuing with EnsureCreated.");
        }

        if (!needsReset)
        {
            return;
        }

        logger.LogWarning(
            "Legacy integer primary keys detected. Recreating database for prefixed string IDs (F0001, B0001, …). " +
            "Existing rows are not mapped — back up first if you need the old data.");
        await db.Database.EnsureDeletedAsync();
    }

    /// <summary>
    /// Seeds / upserts SystemSettings so existing databases pick up the member cancel
    /// refund tiers (75/50/25/0) without a separate EF migration. Removes legacy
    /// RefundFullHours / RefundHalfHours keys after migrating hour thresholds.
    /// </summary>
    private static async Task EnsureSystemSettingsAsync(ApplicationDbContext db, PrefixedIdGenerator ids)
    {
        var existing = await db.SystemSettings.ToListAsync();
        var byKey = existing.ToDictionary(s => s.Key, StringComparer.OrdinalIgnoreCase);

        // Migrate legacy hour keys into the new high/mid thresholds once.
        if (!byKey.ContainsKey(RefundPolicy.HighHoursKey) &&
            byKey.TryGetValue("RefundFullHours", out var legacyFull))
        {
            byKey[RefundPolicy.HighHoursKey] = new SystemSetting
            {
                Id = ids.Next(EntityCodePrefixes.SystemSetting),
                Key = RefundPolicy.HighHoursKey,
                Value = legacyFull.Value
            };
            db.SystemSettings.Add(byKey[RefundPolicy.HighHoursKey]);
        }

        if (!byKey.ContainsKey(RefundPolicy.MidHoursKey) &&
            byKey.TryGetValue("RefundHalfHours", out var legacyHalf))
        {
            byKey[RefundPolicy.MidHoursKey] = new SystemSetting
            {
                Id = ids.Next(EntityCodePrefixes.SystemSetting),
                Key = RefundPolicy.MidHoursKey,
                Value = legacyHalf.Value
            };
            db.SystemSettings.Add(byKey[RefundPolicy.MidHoursKey]);
        }

        foreach (var (key, defaultValue, _, _) in RefundPolicy.SettingDefinitions)
        {
            if (byKey.ContainsKey(key))
            {
                continue;
            }

            var setting = new SystemSetting
            {
                Id = ids.Next(EntityCodePrefixes.SystemSetting),
                Key = key,
                Value = defaultValue
            };
            db.SystemSettings.Add(setting);
            byKey[key] = setting;
        }

        foreach (var clubKey in new[] { ("ClubhouseName", ClubName), ("Currency", "MYR") })
        {
            if (byKey.ContainsKey(clubKey.Item1))
            {
                continue;
            }

            var setting = new SystemSetting
            {
                Id = ids.Next(EntityCodePrefixes.SystemSetting),
                Key = clubKey.Item1,
                Value = clubKey.Item2
            };
            db.SystemSettings.Add(setting);
            byKey[clubKey.Item1] = setting;
        }

        // Drop obsolete keys so Admin settings UI only shows the new tiers.
        foreach (var obsolete in existing.Where(s =>
                     s.Key is "RefundFullHours" or "RefundHalfHours"))
        {
            db.SystemSettings.Remove(obsolete);
        }
    }

    private static async Task SeedMembershipPlansAsync(ApplicationDbContext db, PrefixedIdGenerator ids)
    {
        // Fees aligned with Kota Permai published membership figures
        // (approx. RM7,000 yearly renewal / RM35,000 individual joining).
        var plans = new[]
        {
            new MembershipPlan
            {
                Name = "Individual",
                Description = "One-year renewable individual membership with sports & recreation booking privileges (based on Kota Permai yearly membership).",
                AnnualFee = 7000m,
                AdvanceBookingDays = 14,
                MaxGuestsPerBooking = 2,
                DiscountPercent = 0,
                IsActive = true
            },
            new MembershipPlan
            {
                Name = "Family",
                Description = "Household membership covering linked family accounts, higher guest limits and facility discounts.",
                AnnualFee = 12500m,
                AdvanceBookingDays = 21,
                MaxGuestsPerBooking = 6,
                DiscountPercent = 10,
                IsActive = true
            },
            new MembershipPlan
            {
                Name = "Premium",
                Description = "Full golf & country club membership with priority booking and best facility discounts (aligned with Kota Permai individual joining fee).",
                AnnualFee = 35000m,
                AdvanceBookingDays = 30,
                MaxGuestsPerBooking = 10,
                DiscountPercent = 20,
                IsActive = true
            }
        };

        var existing = await db.MembershipPlans.ToListAsync();
        if (!existing.Any())
        {
            foreach (var plan in plans)
            {
                plan.Id = ids.Next(EntityCodePrefixes.MembershipPlan);
            }

            db.MembershipPlans.AddRange(plans);
            await db.SaveChangesAsync();
            return;
        }

        foreach (var plan in plans)
        {
            var match = existing.FirstOrDefault(p => p.Name == plan.Name);
            if (match is null)
            {
                plan.Id = ids.Next(EntityCodePrefixes.MembershipPlan);
                db.MembershipPlans.Add(plan);
                continue;
            }

            match.Description = plan.Description;
            match.AnnualFee = plan.AnnualFee;
            match.AdvanceBookingDays = plan.AdvanceBookingDays;
            match.MaxGuestsPerBooking = plan.MaxGuestsPerBooking;
            match.DiscountPercent = plan.DiscountPercent;
            match.IsActive = true;
        }

        await db.SaveChangesAsync();
    }

    private static async Task SeedKotaPermaiFacilitiesAsync(ApplicationDbContext db, PrefixedIdGenerator ids)
    {
        var desired = CreateKotaPermaiFacilities();
        AssignFacilityGraphIds(desired, ids);
        var existing = await db.Facilities.Include(f => f.InventoryItems).ToListAsync();

        // Replace placeholder Greenwood facilities with Kota Permai catalogue.
        var legacyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Function Hall", "Badminton Court A", "Meeting Room", "Swimming Pool", "Barbecue Area"
        };

        var hasLegacyOnly = existing.Count > 0 && existing.All(f => legacyNames.Contains(f.Name));
        if (hasLegacyOnly)
        {
            db.InventoryItems.RemoveRange(existing.SelectMany(f => f.InventoryItems));
            db.Facilities.RemoveRange(existing);
            await db.SaveChangesAsync();
            existing.Clear();
        }

        if (!existing.Any())
        {
            db.Facilities.AddRange(desired);
            await db.SaveChangesAsync();
            return;
        }

        foreach (var facility in desired)
        {
            var match = existing.FirstOrDefault(f => f.Name == facility.Name);
            if (match is null)
            {
                db.Facilities.Add(facility);
                continue;
            }

            match.Category = facility.Category;
            match.Description = facility.Description;
            match.ImageUrl = facility.ImageUrl;
            match.Capacity = facility.Capacity;
            match.UnitLabel = facility.UnitLabel;
            match.RequiresUnitSelection = facility.RequiresUnitSelection;
            match.HourlyRate = facility.HourlyRate;
            match.OpenTime = facility.OpenTime;
            match.CloseTime = facility.CloseTime;
            match.SlotDurationMinutes = facility.SlotDurationMinutes;
            match.BookingMode = facility.BookingMode;
            match.Status = FacilityStatus.Available;
            match.IsActive = true;
            match.PaymentHoldMinutes = facility.PaymentHoldMinutes;
        }

        await db.SaveChangesAsync();
    }

    private static void AssignFacilityGraphIds(IEnumerable<Facility> facilities, PrefixedIdGenerator ids)
    {
        foreach (var facility in facilities)
        {
            if (string.IsNullOrWhiteSpace(facility.Id))
            {
                facility.Id = ids.Next(EntityCodePrefixes.Facility);
            }

            foreach (var item in facility.InventoryItems)
            {
                if (string.IsNullOrWhiteSpace(item.Id))
                {
                    item.Id = ids.Next(EntityCodePrefixes.InventoryItem);
                }

                item.FacilityId = facility.Id;
            }
        }
    }

    private static List<Facility> CreateKotaPermaiFacilities() =>
    [
        new Facility
        {
            Name = "Permai Ballroom",
            Category = "Banquet",
            Description = "Pillar-less flagship ballroom overlooking the golf course and pool, suitable for weddings, seminars and banquets for up to 350 guests.",
            ImageUrl = "/images/facility-ballroom.jpg",
            Capacity = 1,
            RequiresUnitSelection = false,
            HourlyRate = 1200m,
            OpenTime = new TimeSpan(9, 0, 0),
            CloseTime = new TimeSpan(23, 0, 0),
            SlotDurationMinutes = 120,
            BookingMode = BookingMode.ApprovalRequired,
            InventoryItems =
            [
                new InventoryItem { Name = "Round Tables", Quantity = 40, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Banquet Chairs", Quantity = 350, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Cocktail Tables", Quantity = 20, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Table Cloths", Quantity = 40, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Chair Covers", Quantity = 350, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "LCD Projector & Screen", Quantity = 2, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "PA System & Wireless Mics", Quantity = 1, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Lectern / Podium", Quantity = 2, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Stage Risers", Quantity = 6, Condition = InventoryCondition.Good }
            ]
        },
        new Facility
        {
            Name = "Danau Function Room",
            Category = "Meeting",
            Description = "Flexible function rooms (Danau 1–4) for meetings, classroom sessions and smaller receptions with golf-course views.",
            ImageUrl = "/images/facility-function-room.jpg",
            Capacity = 1,
            RequiresUnitSelection = false,
            HourlyRate = 380m,
            OpenTime = new TimeSpan(8, 0, 0),
            CloseTime = new TimeSpan(22, 0, 0),
            SlotDurationMinutes = 60,
            BookingMode = BookingMode.ApprovalRequired,
            InventoryItems =
            [
                new InventoryItem { Name = "Conference Tables", Quantity = 12, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Banquet Chairs", Quantity = 100, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Whiteboard", Quantity = 2, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Flip Chart Stand", Quantity = 2, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Projector", Quantity = 1, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "LCD Projector & Screen", Quantity = 1, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "PA System & Wireless Mics", Quantity = 1, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "HDMI Cable Kit", Quantity = 2, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Extension Cord / Power Strip", Quantity = 4, Condition = InventoryCondition.Good }
            ]
        },
        new Facility
        {
            Name = "VIP Room",
            Category = "Meeting",
            Description = "Private VIP rooms for small meetings or golf day hosts (rooms for 2–4 persons available).",
            ImageUrl = "/images/facility-vip-room.jpg",
            Capacity = 1,
            RequiresUnitSelection = false,
            HourlyRate = 180m,
            OpenTime = new TimeSpan(8, 0, 0),
            CloseTime = new TimeSpan(22, 0, 0),
            SlotDurationMinutes = 60,
            BookingMode = BookingMode.InstantConfirmation,
            InventoryItems =
            [
                new InventoryItem { Name = "Conference Tables", Quantity = 1, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Whiteboard", Quantity = 1, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "HDMI Cable Kit", Quantity = 1, Condition = InventoryCondition.Good }
            ]
        },
        new Facility
        {
            Name = "Indoor Badminton Court",
            Category = "Sports",
            Description = "Ten indoor badminton courts with non-marking flooring. Racket rental available at the sports counter.",
            ImageUrl = "/images/facility-badminton.jpg",
            Capacity = 10,
            UnitLabel = "Court",
            RequiresUnitSelection = true,
            HourlyRate = 28m,
            OpenTime = new TimeSpan(7, 0, 0),
            CloseTime = new TimeSpan(22, 0, 0),
            SlotDurationMinutes = 60,
            BookingMode = BookingMode.InstantConfirmation,
            InventoryItems =
            [
                new InventoryItem { Name = "Badminton Rackets", Quantity = 16, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Shuttlecocks (tube)", Quantity = 30, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Non-marking Court Shoes", Quantity = 10, Condition = InventoryCondition.Good }
            ]
        },
        new Facility
        {
            Name = "Tennis Court",
            Category = "Sports",
            Description = "Fully-lit outdoor tennis court among three courts available for daily member use.",
            ImageUrl = "/images/facility-tennis.jpg",
            Capacity = 3,
            UnitLabel = "Court",
            RequiresUnitSelection = true,
            HourlyRate = 45m,
            OpenTime = new TimeSpan(7, 0, 0),
            CloseTime = new TimeSpan(22, 0, 0),
            SlotDurationMinutes = 60,
            BookingMode = BookingMode.InstantConfirmation,
            InventoryItems =
            [
                new InventoryItem { Name = "Tennis Rackets", Quantity = 8, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Tennis Balls (can)", Quantity = 20, Condition = InventoryCondition.Good }
            ]
        },
        new Facility
        {
            Name = "Squash Court",
            Category = "Sports",
            Description = "Indoor squash courts with glass back wall. Three courts available at the sports complex.",
            ImageUrl = "/images/facility-squash.jpg",
            Capacity = 3,
            UnitLabel = "Court",
            RequiresUnitSelection = true,
            HourlyRate = 22m,
            OpenTime = new TimeSpan(7, 0, 0),
            CloseTime = new TimeSpan(22, 0, 0),
            SlotDurationMinutes = 45,
            BookingMode = BookingMode.InstantConfirmation,
            InventoryItems =
            [
                new InventoryItem { Name = "Squash Rackets", Quantity = 8, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Squash Balls", Quantity = 24, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Protective Eyewear", Quantity = 6, Condition = InventoryCondition.Good }
            ]
        },
        new Facility
        {
            Name = "Pickleball Court",
            Category = "Sports",
            Description = "Outdoor pickleball courts for members and guests — book a court (1–3) online.",
            ImageUrl = "/images/facility-pickleball.jpg",
            Capacity = 3,
            UnitLabel = "Court",
            RequiresUnitSelection = true,
            HourlyRate = 25m,
            OpenTime = new TimeSpan(7, 0, 0),
            CloseTime = new TimeSpan(21, 0, 0),
            SlotDurationMinutes = 60,
            BookingMode = BookingMode.InstantConfirmation,
            InventoryItems =
            [
                new InventoryItem { Name = "Pickleball Paddles", Quantity = 12, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Pickleball Balls", Quantity = 30, Condition = InventoryCondition.Good }
            ]
        },
        new Facility
        {
            Name = "Table Tennis",
            Category = "Sports",
            Description = "Table tennis tables available for casual play and practice sessions.",
            ImageUrl = "/images/facility-table-tennis.jpg",
            Capacity = 4,
            UnitLabel = "Table",
            RequiresUnitSelection = true,
            HourlyRate = 12m,
            OpenTime = new TimeSpan(8, 0, 0),
            CloseTime = new TimeSpan(21, 0, 0),
            SlotDurationMinutes = 60,
            BookingMode = BookingMode.InstantConfirmation,
            InventoryItems =
            [
                new InventoryItem { Name = "Table Tennis Bats", Quantity = 12, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Table Tennis Balls", Quantity = 40, Condition = InventoryCondition.Good }
            ]
        },
        new Facility
        {
            Name = "Olympic Lap Pool",
            Category = "Sports",
            Description = "Olympic-sized lap pool for member swimming sessions. Fun pool and children pool are nearby for families.",
            ImageUrl = "/images/facility-swimming-pool.jpg",
            Capacity = 25,
            RequiresUnitSelection = false,
            HourlyRate = 0m,
            OpenTime = new TimeSpan(6, 30, 0),
            CloseTime = new TimeSpan(21, 0, 0),
            SlotDurationMinutes = 60,
            BookingMode = BookingMode.InstantConfirmation,
            InventoryItems =
            [
                new InventoryItem { Name = "Kickboards", Quantity = 20, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Pool Noodles", Quantity = 15, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Swim Fins", Quantity = 12, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Pull Buoys", Quantity = 16, Condition = InventoryCondition.Good }
            ]
        },
        new Facility
        {
            Name = "Gymnasium",
            Category = "Sports",
            Description = "Two-tier fully equipped gym with cardio and strength equipment. Sauna and steam bath available in the wellness area.",
            ImageUrl = "/images/facility-gym.jpg",
            Capacity = 25,
            RequiresUnitSelection = false,
            HourlyRate = 0m,
            OpenTime = new TimeSpan(6, 0, 0),
            CloseTime = new TimeSpan(22, 0, 0),
            SlotDurationMinutes = 60,
            BookingMode = BookingMode.InstantConfirmation,
            InventoryItems =
            [
                new InventoryItem { Name = "Yoga Mats", Quantity = 20, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Dumbbells (pair)", Quantity = 15, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Resistance Bands", Quantity = 20, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Foam Rollers", Quantity = 10, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Jump Ropes", Quantity = 12, Condition = InventoryCondition.Good }
            ]
        },
        new Facility
        {
            Name = "Driving Range Bay",
            Category = "Golf",
            Description = "Two-tier all-weather driving range with premium mats and Srixon range balls. Book one of 20 bays per time slot.",
            ImageUrl = "/images/facility-driving-range.jpg",
            Capacity = 20,
            UnitLabel = "Bay",
            RequiresUnitSelection = true,
            HourlyRate = 48m,
            OpenTime = new TimeSpan(7, 0, 0),
            CloseTime = new TimeSpan(21, 0, 0),
            SlotDurationMinutes = 60,
            BookingMode = BookingMode.InstantConfirmation,
            InventoryItems =
            [
                new InventoryItem { Name = "Range Ball Baskets", Quantity = 60, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Golf Clubs (set)", Quantity = 8, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Golf Push Trolley", Quantity = 6, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Golf Umbrella", Quantity = 10, Condition = InventoryCondition.Good }
            ]
        },
        new Facility
        {
            Name = "Multi-Purpose Room",
            Category = "Leisure",
            Description = "Activity room for yoga, zumba, line dance and other member programmes organised at Kota Permai.",
            ImageUrl = "/images/facility-multipurpose.jpg",
            Capacity = 1,
            RequiresUnitSelection = false,
            HourlyRate = 150m,
            OpenTime = new TimeSpan(8, 0, 0),
            CloseTime = new TimeSpan(21, 0, 0),
            SlotDurationMinutes = 60,
            BookingMode = BookingMode.InstantConfirmation,
            InventoryItems =
            [
                new InventoryItem { Name = "Yoga Mats", Quantity = 25, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Bluetooth Speaker", Quantity = 2, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Resistance Bands", Quantity = 15, Condition = InventoryCondition.Good },
                new InventoryItem { Name = "Foam Rollers", Quantity = 8, Condition = InventoryCondition.Good }
            ]
        }
    ];

    private static async Task EnsureUserAsync(
        UserManager<ApplicationUser> userManager,
        ApplicationDbContext db,
        PrefixedIdGenerator ids,
        string email,
        string fullName,
        string password,
        string role,
        string? planName)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            user = new ApplicationUser
            {
                Id = await ids.NextForRoleAsync(role),
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                FullName = fullName,
                PdpaConsent = true,
                PdpaConsentAt = DateTime.UtcNow,
                MembershipStatus = planName is null ? MembershipStatus.Expired : MembershipStatus.Active,
                PhoneNumber = "0123456789"
            };

            var result = await userManager.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(string.Join("; ", result.Errors.Select(e => e.Description)));
            }
        }

        if (!await userManager.IsInRoleAsync(user, role))
        {
            await userManager.AddToRoleAsync(user, role);
        }

        // Staff/Admin work accounts must not hold personal membership plans.
        if (role is AppRoles.Administrator or AppRoles.Staff || planName is null)
        {
            var workSubs = await db.Subscriptions
                .Where(s => s.UserId == user.Id &&
                            (s.Status == MembershipStatus.Active || s.Status == MembershipStatus.Suspended) &&
                            s.CancelledAt == null)
                .ToListAsync();
            if (workSubs.Count > 0)
            {
                foreach (var sub in workSubs)
                {
                    sub.AutoRenew = false;
                    sub.CancelledAt = DateTime.UtcNow;
                    sub.Status = MembershipStatus.Expired;
                    sub.EndDate = DateTime.UtcNow.Date;
                }
            }

            if (user.MembershipStatus != MembershipStatus.Expired)
            {
                user.MembershipStatus = MembershipStatus.Expired;
                await userManager.UpdateAsync(user);
            }

            if (workSubs.Count > 0)
            {
                await db.SaveChangesAsync();
            }

            return;
        }

        var plan = await db.MembershipPlans.FirstAsync(p => p.Name == planName);
        var hasActive = await db.Subscriptions.AnyAsync(s =>
            s.UserId == user.Id &&
            s.Status == MembershipStatus.Active &&
            s.EndDate >= DateTime.UtcNow);

        if (!hasActive)
        {
            db.Subscriptions.Add(new Subscription
            {
                Id = ids.Next(EntityCodePrefixes.Subscription),
                UserId = user.Id,
                MembershipPlanId = plan.Id,
                StartDate = DateTime.UtcNow.Date,
                EndDate = DateTime.UtcNow.Date.AddYears(1),
                Status = MembershipStatus.Active,
                AutoRenew = true
            });
            user.MembershipStatus = MembershipStatus.Active;
            await userManager.UpdateAsync(user);
            await db.SaveChangesAsync();
        }
    }

    /// <summary>
    /// EnsureCreated does not add new columns to an existing SQL Server database.
    /// Keep Subscription.AutoRenew / CancelledAt available for upgraded installs.
    /// </summary>
    private static async Task EnsureSubscriptionSchemaAsync(ApplicationDbContext db)
    {
        if (!db.Database.IsSqlServer())
        {
            return;
        }

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('Subscriptions', 'AutoRenew') IS NULL
                ALTER TABLE [Subscriptions] ADD [AutoRenew] bit NOT NULL CONSTRAINT DF_Subscriptions_AutoRenew DEFAULT(0);
            """);

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('Subscriptions', 'CancelledAt') IS NULL
                ALTER TABLE [Subscriptions] ADD [CancelledAt] datetime2 NULL;
            """);
    }

    private static async Task EnsureMemberCheckInTableAsync(ApplicationDbContext db)
    {
        if (!db.Database.IsSqlServer())
        {
            return;
        }

        await db.Database.ExecuteSqlRawAsync(
            """
            IF OBJECT_ID(N'[MemberCheckIns]', N'U') IS NULL
            BEGIN
                CREATE TABLE [MemberCheckIns] (
                    [Id] nvarchar(16) NOT NULL,
                    [MemberId] nvarchar(450) NOT NULL,
                    [BookingId] nvarchar(16) NULL,
                    [FacilityId] nvarchar(16) NULL,
                    [CheckedInAt] datetime2 NOT NULL,
                    [CheckedOutAt] datetime2 NULL,
                    [Status] int NOT NULL CONSTRAINT DF_MemberCheckIns_Status DEFAULT(0),
                    [CheckedInByUserId] nvarchar(max) NULL,
                    [CheckedInByName] nvarchar(100) NULL,
                    [CheckedOutByUserId] nvarchar(max) NULL,
                    [CheckedOutByName] nvarchar(100) NULL,
                    CONSTRAINT [PK_MemberCheckIns] PRIMARY KEY ([Id]),
                    CONSTRAINT [FK_MemberCheckIns_AspNetUsers_MemberId]
                        FOREIGN KEY ([MemberId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
                );
                CREATE INDEX [IX_MemberCheckIns_MemberId_CheckedOutAt]
                    ON [MemberCheckIns] ([MemberId], [CheckedOutAt]);
            END
            """);
    }

    /// <summary>
    /// Adds booking/facility/status columns for clearance desk on existing installs.
    /// </summary>
    private static async Task EnsureClearanceSchemaAsync(ApplicationDbContext db)
    {
        if (!db.Database.IsSqlServer())
        {
            return;
        }

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('MemberCheckIns', 'BookingId') IS NULL
                ALTER TABLE [MemberCheckIns] ADD [BookingId] nvarchar(16) NULL;
            """);

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('MemberCheckIns', 'FacilityId') IS NULL
                ALTER TABLE [MemberCheckIns] ADD [FacilityId] nvarchar(16) NULL;
            """);

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('MemberCheckIns', 'Status') IS NULL
                ALTER TABLE [MemberCheckIns] ADD [Status] int NOT NULL CONSTRAINT DF_MemberCheckIns_Status_Col DEFAULT(0);
            """);
    }

    private static async Task EnsureEquipmentRentalTableAsync(ApplicationDbContext db)
    {
        if (!db.Database.IsSqlServer())
        {
            return;
        }

        await db.Database.ExecuteSqlRawAsync(
            """
            IF OBJECT_ID(N'[EquipmentRentals]', N'U') IS NULL
            BEGIN
                CREATE TABLE [EquipmentRentals] (
                    [Id] nvarchar(16) NOT NULL,
                    [MemberId] nvarchar(450) NOT NULL,
                    [InventoryItemId] nvarchar(16) NOT NULL,
                    [BookingId] nvarchar(16) NULL,
                    [Quantity] int NOT NULL,
                    [StartUtc] datetime2 NOT NULL,
                    [DueUtc] datetime2 NOT NULL,
                    [PickedUpAt] datetime2 NULL,
                    [PickedUpByUserId] nvarchar(450) NULL,
                    [PickedUpByName] nvarchar(100) NULL,
                    [ReturnedAt] datetime2 NULL,
                    [Status] int NOT NULL,
                    [Fee] decimal(18,2) NOT NULL,
                    [Notes] nvarchar(500) NULL,
                    [CreatedAt] datetime2 NOT NULL,
                    CONSTRAINT [PK_EquipmentRentals] PRIMARY KEY ([Id]),
                    CONSTRAINT [FK_EquipmentRentals_AspNetUsers_MemberId]
                        FOREIGN KEY ([MemberId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE,
                    CONSTRAINT [FK_EquipmentRentals_InventoryItems_InventoryItemId]
                        FOREIGN KEY ([InventoryItemId]) REFERENCES [InventoryItems] ([Id]) ON DELETE NO ACTION
                );
                CREATE INDEX [IX_EquipmentRentals_MemberId_Status]
                    ON [EquipmentRentals] ([MemberId], [Status]);
            END
            """);
    }

    /// <summary>
    /// Adds PickedUpAt for staff checkout confirmation on existing installs.
    /// </summary>
    private static async Task EnsureEquipmentRentalPickupSchemaAsync(ApplicationDbContext db)
    {
        if (!db.Database.IsSqlServer())
        {
            return;
        }

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('EquipmentRentals', 'PickedUpAt') IS NULL
                ALTER TABLE [EquipmentRentals] ADD [PickedUpAt] datetime2 NULL;
            """);
    }

    /// <summary>
    /// Persists staff/admin actor id + name on check-in and equipment pickup for management reports.
    /// </summary>
    private static async Task EnsureStaffActorAuditSchemaAsync(ApplicationDbContext db)
    {
        if (!db.Database.IsSqlServer())
        {
            return;
        }

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('EquipmentRentals', 'PickedUpByUserId') IS NULL
                ALTER TABLE [EquipmentRentals] ADD [PickedUpByUserId] nvarchar(450) NULL;
            """);

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('EquipmentRentals', 'PickedUpByName') IS NULL
                ALTER TABLE [EquipmentRentals] ADD [PickedUpByName] nvarchar(100) NULL;
            """);

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('MemberCheckIns', 'CheckedInByName') IS NULL
                ALTER TABLE [MemberCheckIns] ADD [CheckedInByName] nvarchar(100) NULL;
            """);

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('MemberCheckIns', 'CheckedOutByName') IS NULL
                ALTER TABLE [MemberCheckIns] ADD [CheckedOutByName] nvarchar(100) NULL;
            """);

        // Backfill display names from AspNetUsers where actor id exists but name was never stored.
        await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE c
            SET c.[CheckedInByName] = u.[FullName]
            FROM [MemberCheckIns] c
            INNER JOIN [AspNetUsers] u ON u.[Id] = c.[CheckedInByUserId]
            WHERE c.[CheckedInByUserId] IS NOT NULL
              AND (c.[CheckedInByName] IS NULL OR LTRIM(RTRIM(c.[CheckedInByName])) = N'');
            """);

        await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE c
            SET c.[CheckedOutByName] = u.[FullName]
            FROM [MemberCheckIns] c
            INNER JOIN [AspNetUsers] u ON u.[Id] = c.[CheckedOutByUserId]
            WHERE c.[CheckedOutByUserId] IS NOT NULL
              AND (c.[CheckedOutByName] IS NULL OR LTRIM(RTRIM(c.[CheckedOutByName])) = N'');
            """);
    }

    /// <summary>
    /// Drops Announcements, VisitorPasses, BookingGuests (and dependent CheckInRecords)
    /// on existing EnsureCreated SQL Server databases. Identity tables are untouched.
    /// </summary>
    private static async Task DropRemovedFeatureTablesAsync(ApplicationDbContext db)
    {
        if (!db.Database.IsSqlServer())
        {
            return;
        }

        // Drop dependent guest check-in rows first (FK to VisitorPasses), then the three feature tables.
        await db.Database.ExecuteSqlRawAsync(
            """
            IF OBJECT_ID(N'[CheckInRecords]', N'U') IS NOT NULL
                DROP TABLE [CheckInRecords];

            IF OBJECT_ID(N'[VisitorPasses]', N'U') IS NOT NULL
                DROP TABLE [VisitorPasses];

            IF OBJECT_ID(N'[BookingGuests]', N'U') IS NOT NULL
                DROP TABLE [BookingGuests];

            IF OBJECT_ID(N'[Announcements]', N'U') IS NOT NULL
                DROP TABLE [Announcements];
            """);
    }

    /// <summary>
    /// Creates the equipment catalog table on existing SQL Server installs
    /// (EnsureCreated does not add new tables to an already-created database).
    /// </summary>
    private static async Task EnsureEquipmentCatalogTableAsync(ApplicationDbContext db)
    {
        if (!db.Database.IsSqlServer())
        {
            return;
        }

        await db.Database.ExecuteSqlRawAsync(
            """
            IF OBJECT_ID(N'[EquipmentCatalogEntries]', N'U') IS NULL
            BEGIN
                CREATE TABLE [EquipmentCatalogEntries] (
                    [Id] nvarchar(16) NOT NULL,
                    [Name] nvarchar(120) NOT NULL,
                    [Description] nvarchar(500) NULL,
                    [IsActive] bit NOT NULL CONSTRAINT DF_EquipmentCatalogEntries_IsActive DEFAULT(1),
                    CONSTRAINT [PK_EquipmentCatalogEntries] PRIMARY KEY ([Id])
                );
                CREATE UNIQUE INDEX [IX_EquipmentCatalogEntries_Name]
                    ON [EquipmentCatalogEntries] ([Name]);
            END
            """);
    }

    /// <summary>
    /// Adds slot-capacity columns and the active-unit unique index on existing SQL Server DBs
    /// (EnsureCreated / older schemas will not pick these up otherwise). Idempotent.
    /// </summary>
    private static async Task EnsureFacilitySlotCapacitySchemaAsync(ApplicationDbContext db)
    {
        if (!db.Database.IsSqlServer())
        {
            return;
        }

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('Facilities', 'UnitLabel') IS NULL
                ALTER TABLE [Facilities] ADD [UnitLabel] nvarchar(40) NULL;
            """);

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('Facilities', 'RequiresUnitSelection') IS NULL
                ALTER TABLE [Facilities] ADD [RequiresUnitSelection] bit NOT NULL
                    CONSTRAINT DF_Facilities_RequiresUnitSelection DEFAULT(0);
            """);

        await db.Database.ExecuteSqlRawAsync(
            """
            IF COL_LENGTH('Bookings', 'UnitNumber') IS NULL
                ALTER TABLE [Bookings] ADD [UnitNumber] int NULL;
            """);

        await db.Database.ExecuteSqlRawAsync(
            """
            IF NOT EXISTS (
                SELECT 1 FROM sys.indexes
                WHERE name = N'IX_Bookings_Facility_Start_Unit_Active'
                  AND object_id = OBJECT_ID(N'[Bookings]'))
            BEGIN
                CREATE UNIQUE INDEX [IX_Bookings_Facility_Start_Unit_Active]
                    ON [Bookings] ([FacilityId], [StartUtc], [UnitNumber])
                    WHERE [Status] <> 3 AND [UnitNumber] IS NOT NULL;
            END
            """);
    }

    /// <summary>
    /// Seeds the club-wide equipment catalog with typical Kota Permai facility
    /// rentables (sports, golf, pool, gym, banquet, meeting). Idempotent by name.
    /// </summary>
    private static async Task SeedEquipmentCatalogAsync(ApplicationDbContext db, PrefixedIdGenerator ids)
    {
        var desired = CreateEquipmentCatalogEntries();
        var existing = await db.EquipmentCatalogEntries.ToListAsync();
        var byName = existing.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var entry in desired)
        {
            if (byName.TryGetValue(entry.Name, out var match))
            {
                if (string.IsNullOrWhiteSpace(match.Description) && !string.IsNullOrWhiteSpace(entry.Description))
                {
                    match.Description = entry.Description;
                }

                if (!match.IsActive)
                {
                    match.IsActive = true;
                }

                continue;
            }

            entry.Id = ids.Next(EntityCodePrefixes.Equipment);
            db.EquipmentCatalogEntries.Add(entry);
            byName[entry.Name] = entry;
        }

        if (db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync();
        }
    }

    private static List<EquipmentCatalogEntry> CreateEquipmentCatalogEntries() =>
    [
        // Badminton
        new() { Name = "Badminton Rackets", Description = "Adult badminton racket rental from the sports counter." },
        new() { Name = "Shuttlecocks (tube)", Description = "Tube of feather or nylon shuttlecocks for court play." },
        new() { Name = "Non-marking Court Shoes", Description = "Indoor non-marking shoes for badminton and squash courts." },
        // Tennis
        new() { Name = "Tennis Rackets", Description = "Adult tennis racket rental for outdoor court bookings." },
        new() { Name = "Tennis Balls (can)", Description = "Can of pressure tennis balls for match or practice play." },
        // Squash
        new() { Name = "Squash Rackets", Description = "Squash racket rental for indoor court sessions." },
        new() { Name = "Squash Balls", Description = "Single or double yellow-dot squash balls." },
        new() { Name = "Protective Eyewear", Description = "Court-approved protective eyewear for squash." },
        // Pickleball
        new() { Name = "Pickleball Paddles", Description = "Composite pickleball paddles for outdoor court play." },
        new() { Name = "Pickleball Balls", Description = "Outdoor pickleball balls for member court bookings." },
        // Table tennis
        new() { Name = "Table Tennis Bats", Description = "Table tennis bats for casual and practice sessions." },
        new() { Name = "Table Tennis Balls", Description = "40mm table tennis balls (pack)." },
        // Pool / swimming
        new() { Name = "Kickboards", Description = "Foam kickboards for lap-pool training." },
        new() { Name = "Pool Noodles", Description = "Foam pool noodles for aqua fitness and learn-to-swim." },
        new() { Name = "Swim Fins", Description = "Short training swim fins (pair)." },
        new() { Name = "Pull Buoys", Description = "Pull buoys for stroke technique training." },
        // Gym / multi-purpose
        new() { Name = "Yoga Mats", Description = "Non-slip yoga / exercise mats for gym and activity classes." },
        new() { Name = "Dumbbells (pair)", Description = "Free-weight dumbbell pair for gym floor use." },
        new() { Name = "Resistance Bands", Description = "Loop or tube resistance bands for strength and rehab." },
        new() { Name = "Foam Rollers", Description = "Foam rollers for warm-up and recovery." },
        new() { Name = "Jump Ropes", Description = "Speed jump ropes for cardio warm-ups." },
        new() { Name = "Bluetooth Speaker", Description = "Portable Bluetooth speaker for multi-purpose room classes." },
        // Golf / driving range
        new() { Name = "Range Ball Baskets", Description = "Basket of range balls for driving-range bay hire." },
        new() { Name = "Golf Clubs (set)", Description = "Half or full rental set of golf clubs." },
        new() { Name = "Golf Push Trolley", Description = "Manual push trolley for practice or course use." },
        new() { Name = "Golf Umbrella", Description = "Large golf umbrella for wet-weather practice." },
        // Banquet / ballroom
        new() { Name = "Round Tables", Description = "Banquet round tables for ballroom and reception layouts." },
        new() { Name = "Banquet Chairs", Description = "Stackable banquet chairs for functions and meetings." },
        new() { Name = "Cocktail Tables", Description = "High cocktail / cabaret tables for receptions." },
        new() { Name = "Table Cloths", Description = "Fitted or drape table cloths for banquet tables." },
        new() { Name = "Chair Covers", Description = "Banquet chair covers for formal events." },
        new() { Name = "LCD Projector & Screen", Description = "LCD projector with portable projection screen." },
        new() { Name = "PA System & Wireless Mics", Description = "Portable PA system with wireless handheld microphones." },
        new() { Name = "Lectern / Podium", Description = "Freestanding lectern or podium for speeches." },
        new() { Name = "Stage Risers", Description = "Modular stage riser platforms for ballroom stages." },
        // Meeting / function
        new() { Name = "Conference Tables", Description = "Modular conference tables for meeting layouts." },
        new() { Name = "Whiteboard", Description = "Mobile whiteboard with markers for workshops." },
        new() { Name = "Flip Chart Stand", Description = "Flip-chart easel with paper pad." },
        new() { Name = "Projector", Description = "Meeting-room projector for presentations." },
        new() { Name = "HDMI Cable Kit", Description = "HDMI / adapter cable kit for laptop presentations." },
        new() { Name = "Extension Cord / Power Strip", Description = "Power strip and extension lead for AV setups." }
    ];

    /// <summary>
    /// Ensures each seeded facility has its expected rentable inventory rows
    /// (adds missing names only; does not overwrite existing quantities).
    /// </summary>
    private static async Task EnsureFacilityInventoryAsync(ApplicationDbContext db, PrefixedIdGenerator ids)
    {
        var desiredByFacility = CreateKotaPermaiFacilities()
            .ToDictionary(f => f.Name, f => f.InventoryItems.ToList(), StringComparer.OrdinalIgnoreCase);

        var facilities = await db.Facilities.Include(f => f.InventoryItems).ToListAsync();
        foreach (var facility in facilities)
        {
            if (!desiredByFacility.TryGetValue(facility.Name, out var desiredItems) || desiredItems.Count == 0)
            {
                continue;
            }

            var existingNames = new HashSet<string>(
                facility.InventoryItems.Select(i => i.Name),
                StringComparer.OrdinalIgnoreCase);

            foreach (var item in desiredItems)
            {
                if (existingNames.Contains(item.Name))
                {
                    continue;
                }

                db.InventoryItems.Add(new InventoryItem
                {
                    Id = ids.Next(EntityCodePrefixes.InventoryItem),
                    FacilityId = facility.Id,
                    Name = item.Name,
                    Quantity = item.Quantity,
                    Condition = item.Condition
                });
                existingNames.Add(item.Name);
            }
        }

        if (db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync();
        }
    }

    /// <summary>
    /// Backfills distinct inventory item names into the equipment catalog so
    /// facility inventory can pick from catalog entries.
    /// </summary>
    private static async Task BackfillEquipmentCatalogAsync(ApplicationDbContext db, PrefixedIdGenerator ids)
    {
        var existingNames = await db.EquipmentCatalogEntries
            .Select(e => e.Name)
            .ToListAsync();
        var existingSet = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);

        var inventoryNames = await db.InventoryItems
            .Select(i => i.Name)
            .Where(n => n != null && n != "")
            .Distinct()
            .ToListAsync();

        foreach (var name in inventoryNames)
        {
            var trimmed = name.Trim();
            if (trimmed.Length == 0 || existingSet.Contains(trimmed))
            {
                continue;
            }

            db.EquipmentCatalogEntries.Add(new EquipmentCatalogEntry
            {
                Id = ids.Next(EntityCodePrefixes.Equipment),
                Name = trimmed,
                IsActive = true
            });
            existingSet.Add(trimmed);
        }

        if (db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync();
        }
    }
}


