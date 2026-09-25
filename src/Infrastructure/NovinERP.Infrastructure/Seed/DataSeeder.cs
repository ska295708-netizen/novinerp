using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Application.Inventory;
using NovinERP.Application.Finance;
using NovinERP.Domain.Finance;
using NovinERP.Application.Production;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Engineering;
using NovinERP.Domain.HR;
using NovinERP.Domain.IIoT;
using NovinERP.Domain.Maintenance;
using NovinERP.Domain.MasterData;
using NovinERP.Domain.Organization;
using NovinERP.Domain.Platform;
using NovinERP.Domain.Production;
using NovinERP.Domain.Purchasing;
using NovinERP.Domain.Quality;
using NovinERP.Domain.Resources;
using NovinERP.Domain.Sales;
using NovinERP.Infrastructure.Identity;
using NovinERP.Infrastructure.Persistence;
using Perm = NovinERP.Contracts.Permissions;

namespace NovinERP.Infrastructure.Seed;

/// <summary>
/// داده‌های اولیه: نقش‌ها و مجوزها، کاربران نمونه و یک کارخانه نمونه کامل
/// (تولید پنکه رومیزی) با ماشین‌های شبیه‌سازی‌شده، تاریخچه ۱۴ روزه تولید، کیفیت، توقفات و انرژی.
/// </summary>
public sealed class DataSeeder(AppDbContext db, UserManager<AppUser> users, RoleManager<AppRole> roles,
    InventoryService inventory, NumberingService numbering, WorkOrderService workOrders, ILogger<DataSeeder> logger,
    FinanceSetupService financeSetup, LedgerService ledger, InvoiceService invoices, PaymentService payments, InventoryPostingService inventoryPosting)
{
    private readonly Random _rnd = new(1404);

    public static readonly Dictionary<string, string[]> RolePermissions = new()
    {
        [SystemRoles.Administrator] = [Perm.All],
        [SystemRoles.PlantManager] =
        [
            "Dashboard.*", "MasterData.View", "Engineering.*", "Production.*", "Planning.*", "Inventory.View", "Inventory.ViewCost",
            "Sales.View", "Purchasing.View", "Purchasing.Approve", "Quality.*", "Maintenance.View", "IIoT.View", "IIoT.AckAlarms",
            "RemoteControl.View", "RemoteControl.Approve", "Reports.*", "HR.View", "Integration.View", "Admin.Audit", "Finance.View"
        ],
        [SystemRoles.Planner] =
        [
            "Dashboard.View", "Planning.*", Perm.Production.View, Perm.Production.Create, Perm.Production.Release, "MasterData.View",
            "Engineering.View", "Inventory.View", "Sales.*", "Purchasing.View", "Purchasing.Edit", "Reports.View", "Reports.Export"
        ],
        [SystemRoles.Supervisor] =
        [
            "Dashboard.View", "Production.*", "IIoT.View", "IIoT.AckAlarms", "RemoteControl.View", "RemoteControl.Execute",
            "RemoteControl.Approve", "RemoteControl.EmergencyStop", "Maintenance.View", "Maintenance.Request", "Quality.View", "Quality.Inspect",
            "Inventory.View", "Reports.View", "Reports.Export", "MasterData.View", "HR.View", "Planning.View"
        ],
        [SystemRoles.Operator] =
        [
            "Dashboard.View", Perm.Production.View, Perm.Production.Report, Perm.Production.Terminal, "Maintenance.Request", "IIoT.View",
            "Quality.View", "Quality.Inspect", "RemoteControl.View", "RemoteControl.EmergencyStop", "Inventory.View"
        ],
        [SystemRoles.QualityInspector] =
        [
            "Dashboard.View", "Quality.*", Perm.Production.View, "Inventory.View", "Reports.View", "Reports.Export", "MasterData.View", "Engineering.View"
        ],
        [SystemRoles.MaintenanceTech] =
        [
            "Dashboard.View", "Maintenance.*", "IIoT.*", "RemoteControl.View", "RemoteControl.Execute", "RemoteControl.EmergencyStop",
            "Inventory.View", "MasterData.View", "Reports.View", Perm.Production.View
        ],
        [SystemRoles.Warehouse] =
        [
            "Dashboard.View", "Inventory.*", "MasterData.View", "Purchasing.View", "Sales.View", "Reports.View", "Reports.Export", "Integration.Import", "Integration.Export"
        ],
        [SystemRoles.Accountant] =
        [
            "Dashboard.View", "Finance.*", "Sales.View", "Purchasing.View", "Inventory.View", "Inventory.ViewCost", "MasterData.View",
            "Reports.View", "Reports.Export", "Integration.Import", "Integration.Export"
        ],
        [SystemRoles.Viewer] =
        [
            "Dashboard.View", "MasterData.View", "Engineering.View", Perm.Production.View, "Planning.View", "Inventory.View", "Sales.View",
            "Purchasing.View", "Quality.View", "Maintenance.View", "IIoT.View", "RemoteControl.View", "Reports.View", "HR.View"
        ]
    };

    public async Task SeedAsync(bool demoData, string adminPassword, CancellationToken ct = default)
    {
        await SeedSecurityAsync(adminPassword, demoData);
        await financeSetup.EnsureAsync(ct); // کدینگ حساب‌ها برای پایگاه‌داده‌های جدید و ارتقایافته
        // داده پایه فقط یک‌بار (بدون داده نمایشی هیچ کارخانه‌ای ساخته نمی‌شود، پس Sites به‌تنهایی نشانه کافی نیست)
        if (await db.Sites.AnyAsync(ct) || await db.NumberSequences.AnyAsync(ct)) return;
        await SeedBaseAsync(ct);
        if (demoData)
        {
            logger.LogInformation("Seeding demo factory data...");
            await SeedDemoAsync(ct);
            await SeedFinanceDemoAsync(ct);
        }
    }

    /// <summary>داده‌های نمایشی حسابداری: سرمایه اولیه، اسناد انبار، فاکتور فروش و خرید، دریافت، چک و هزینه‌ها.</summary>
    private async Task SeedFinanceDemoAsync(CancellationToken ct)
    {
        var bank = await ledger.AccountAsync(AccountKeys.Bank, ct);
        var cash = await ledger.AccountAsync(AccountKeys.Cash, ct);
        var capital = await ledger.AccountAsync(AccountKeys.Capital, ct);
        var start = DateTime.UtcNow.AddDays(-20);
        await ledger.CreateAsync(start, "سند افتتاحیه — آورده نقدی سهامداران", JournalSource.Opening, null,
            [new(bank.Id, 30_000_000_000, 0, "موجودی حساب جاری"), new(cash.Id, 500_000_000, 0, "موجودی صندوق"), new(capital.Id, 0, 30_500_000_000, "سرمایه")], true, ct);

        // اسناد انبار تا لحظه (موجودی اول دوره، مصرف و رسید تولید، ضایعات و ...)
        await inventoryPosting.PostAsync(DateTime.UtcNow.AddMinutes(1), ct);

        var whFg = await db.Warehouses.FirstAsync(w => w.Code == "WH-FG", ct);
        var whRaw = await db.Warehouses.FirstAsync(w => w.Code == "WH-RM", ct);
        var orders = await db.SalesOrders.OrderBy(o => o.Number).Take(3).ToListAsync(ct);
        foreach (var so in orders)
        {
            var invoice = await invoices.FromOrderAsync(new InvoiceFromOrderRequest(so.Id, "Sales", true, whFg.Id), ct);
            try
            {
                await invoices.PostAsync(invoice.Id, ct);
            }
            catch (BusinessException ex)
            {
                // موجودی کافی نیست: فاکتور بدون حواله انبار قطعی می‌شود
                logger.LogInformation("Demo invoice {Number} posted without stock issue: {Message}", invoice.Number, ex.Message);
                var draft = await db.Invoices.FirstAsync(i => i.Id == invoice.Id, ct);
                draft.MoveInventory = false;
                draft.WarehouseId = null;
                await db.SaveChangesAsync(ct);
                await invoices.PostAsync(invoice.Id, ct);
            }
        }
        var po = await db.PurchaseOrders.OrderBy(o => o.Number).FirstOrDefaultAsync(ct);
        if (po is not null) await invoices.FromOrderAsync(new InvoiceFromOrderRequest(po.Id, "Purchase", true, whRaw.Id, Post: true), ct);

        var bankTreasury = await db.TreasuryAccounts.FirstAsync(t => t.Kind == TreasuryKind.Bank, ct);
        var sales = await db.Invoices.Where(i => i.Type == InvoiceType.Sales && i.Status == InvoiceStatus.Posted).OrderBy(i => i.Number).ToListAsync(ct);
        if (sales.Count > 0)
            await payments.CreateAsync(new CreatePaymentRequest("Receipt", sales[0].CustomerId, null, Math.Round(sales[0].Total * 0.6m, 0), "BankTransfer",
                bankTreasury.Id, Reference: "واریز شبا 1405-" + _rnd.Next(10000, 99999), Post: true), ct);
        if (sales.Count > 1)
            await payments.CreateAsync(new CreatePaymentRequest("Receipt", sales[1].CustomerId, null, sales[1].Total, "Cheque",
                ChequeNumber: "۶۱۲۴۴۸" + _rnd.Next(100, 999), ChequeDueDate: DateTime.UtcNow.AddDays(20), ChequeBank: "بانک صادرات", Post: true), ct);
        var purchase = await db.Invoices.Where(i => i.Type == InvoiceType.Purchase && i.Status == InvoiceStatus.Posted).FirstOrDefaultAsync(ct);
        if (purchase is not null)
            await payments.CreateAsync(new CreatePaymentRequest("Payment", null, purchase.SupplierId, Math.Round(purchase.Total * 0.4m, 0), "BankTransfer",
                bankTreasury.Id, Post: true), ct);

        var salaries = await db.Accounts.FirstAsync(a => a.Code == "5201", ct);
        var energy = await db.Accounts.FirstAsync(a => a.Code == "5203", ct);
        await ledger.CreateAsync(DateTime.UtcNow.AddDays(-2), "پرداخت حقوق و دستمزد ماه جاری", JournalSource.Manual, null,
            [new(salaries.Id, 1_850_000_000, 0, "حقوق پرسنل تولید و اداری"), new(bank.Id, 0, 1_850_000_000)], true, ct);
        await ledger.CreateAsync(DateTime.UtcNow.AddDays(-1), "قبض برق و گاز کارخانه", JournalSource.Manual, null,
            [new(energy.Id, 365_000_000, 0, "برق صنعتی و گاز"), new(bank.Id, 0, 365_000_000)], false, ct);
    }

    private async Task SeedSecurityAsync(string adminPassword, bool demoUsers)
    {
        foreach (var (roleName, perms) in RolePermissions)
        {
            var role = await roles.FindByNameAsync(roleName);
            if (role is null)
            {
                role = new AppRole(roleName) { IsSystem = true, Description = $"نقش پیش‌فرض: {roleName}" };
                await roles.CreateAsync(role);
                foreach (var p in perms)
                    await roles.AddClaimAsync(role, new System.Security.Claims.Claim(Perm.ClaimType, p));
            }
        }

        async Task EnsureUser(string userName, string fullName, string password, string role)
        {
            if (await users.FindByNameAsync(userName) is not null) return;
            var u = new AppUser { UserName = userName, FullName = fullName, Email = $"{userName}@novinerp.local", EmailConfirmed = true };
            var res = await users.CreateAsync(u, password);
            if (!res.Succeeded) throw new InvalidOperationException(string.Join(", ", res.Errors.Select(e => e.Description)));
            await users.AddToRoleAsync(u, role);
        }

        await EnsureUser("admin", "مدیر سیستم", adminPassword, SystemRoles.Administrator);
        if (!demoUsers) return;
        await EnsureUser("manager", "مهندس رضایی (مدیر کارخانه)", "Manager@123", SystemRoles.PlantManager);
        await EnsureUser("planner", "مهندس کریمی (برنامه‌ریز)", "Planner@123", SystemRoles.Planner);
        await EnsureUser("supervisor", "آقای محمدی (سرپرست)", "Supervisor@123", SystemRoles.Supervisor);
        await EnsureUser("operator", "علی احمدی (اپراتور)", "Operator@123", SystemRoles.Operator);
        await EnsureUser("quality", "خانم حسینی (کنترل کیفیت)", "Quality@123", SystemRoles.QualityInspector);
        await EnsureUser("maint", "آقای نوری (تعمیرات)", "Maint@123", SystemRoles.MaintenanceTech);
        await EnsureUser("store", "آقای صادقی (انبار)", "Store@123", SystemRoles.Warehouse);
        await EnsureUser("account", "خانم کاظمی (حسابداری)", "Account@123", SystemRoles.Accountant);
    }

    private async Task SeedBaseAsync(CancellationToken ct)
    {
        db.Uoms.AddRange(
            new UnitOfMeasure { Code = "PCS", Name = "عدد", Symbol = "عدد", DecimalPlaces = 0 },
            new UnitOfMeasure { Code = "KG", Name = "کیلوگرم", Symbol = "kg" },
            new UnitOfMeasure { Code = "M", Name = "متر", Symbol = "m" },
            new UnitOfMeasure { Code = "L", Name = "لیتر", Symbol = "L" },
            new UnitOfMeasure { Code = "SET", Name = "دست", Symbol = "دست", DecimalPlaces = 0 },
            new UnitOfMeasure { Code = "BOX", Name = "کارتن", Symbol = "کارتن", DecimalPlaces = 0 });

        db.DowntimeReasons.AddRange(
            new DowntimeReason { Code = "DT-MEC", Name = "خرابی مکانیکی", Category = DowntimeCategory.Mechanical, Color = "#c62828", PlcFaultCode = 101 },
            new DowntimeReason { Code = "DT-ELC", Name = "خرابی برقی", Category = DowntimeCategory.Electrical, Color = "#ef6c00", PlcFaultCode = 201 },
            new DowntimeReason { Code = "DT-MAT", Name = "کمبود مواد", Category = DowntimeCategory.MaterialShortage, Color = "#6a1b9a" },
            new DowntimeReason { Code = "DT-SET", Name = "تعویض قالب / راه‌اندازی", Category = DowntimeCategory.Setup, Color = "#1565c0" },
            new DowntimeReason { Code = "DT-QLT", Name = "مشکل کیفی", Category = DowntimeCategory.Quality, Color = "#ad1457" },
            new DowntimeReason { Code = "DT-OPR", Name = "عدم حضور اپراتور", Category = DowntimeCategory.Labor, Color = "#4e342e" },
            new DowntimeReason { Code = "DT-PLN", Name = "تعمیرات برنامه‌ریزی‌شده", Category = DowntimeCategory.Planned, IsPlanned = true, Color = "#2e7d32" },
            new DowntimeReason { Code = "DT-BRK", Name = "استراحت / نماز و ناهار", Category = DowntimeCategory.Planned, IsPlanned = true, Color = "#9e9e9e" },
            new DowntimeReason { Code = "DT-UTL", Name = "قطعی برق / هوای فشرده", Category = DowntimeCategory.Utility, Color = "#37474f", PlcFaultCode = 301 });

        db.ScrapReasons.AddRange(
            new ScrapReason { Code = "SC-SHT", Name = "ناقص تزریق (Short shot)" },
            new ScrapReason { Code = "SC-FLS", Name = "پلیسه (Flash)", IsReworkable = true },
            new ScrapReason { Code = "SC-DIM", Name = "خارج از تلرانس ابعادی" },
            new ScrapReason { Code = "SC-SCR", Name = "خط و خش سطحی", IsReworkable = true },
            new ScrapReason { Code = "SC-ASM", Name = "خطای مونتاژ", IsReworkable = true },
            new ScrapReason { Code = "SC-MAT", Name = "عیب مواد اولیه" });

        foreach (var (type, prefix) in new[] { ("WorkOrder", "WO"), ("SalesOrder", "SO"), ("PurchaseOrder", "PO"), ("Inventory", "IT"), ("Maintenance", "MO") })
            db.NumberSequences.Add(new NumberSequence { DocumentType = type, Prefix = prefix, CurrentYear = PersianDate.Year(PersianDate.ToLocal(DateTime.UtcNow)) });

        db.AppSettings.AddRange(
            new AppSetting { Key = "Company.Name", Value = "شرکت صنایع نوین", Group = "Company" },
            new AppSetting { Key = "Company.Logo", Value = "/img/logo.svg", Group = "Company" },
            new AppSetting { Key = "Production.AutoReportFromSensors", Value = "true", Group = "Production" },
            new AppSetting { Key = "Production.SensorReportIntervalSeconds", Value = "60", Group = "Production" },
            new AppSetting { Key = "IIoT.HistoryRetentionDays", Value = "90", Group = "IIoT" });
        await db.SaveChangesAsync(ct);
    }

    // =====================================================================================
    private async Task SeedDemoAsync(CancellationToken ct)
    {
        // ---------------- سازمان
        var site = new Site { Code = "P1", Name = "کارخانه شماره ۱ - شهرک صنعتی", Address = "تهران، شهرک صنعتی شمس‌آباد" };
        db.Sites.Add(site);
        var cc = new CostCenter { Code = "CC-PRD", Name = "مرکز هزینه تولید", OverheadRatePerHour = 800_000 };
        db.CostCenters.Add(cc);
        var depProd = new Department { Code = "PRD", Name = "تولید", SiteId = site.Id, CostCenterId = cc.Id };
        var depQc = new Department { Code = "QC", Name = "کنترل کیفیت", SiteId = site.Id };
        var depMnt = new Department { Code = "MNT", Name = "نت و تعمیرات", SiteId = site.Id };
        db.Departments.AddRange(depProd, depQc, depMnt);
        var cal = new WorkCalendar { Code = "CAL-1", Name = "تقویم کاری دو شیفت", Pattern = ShiftPattern.Double };
        db.WorkCalendars.Add(cal);
        var shiftA = new Shift { Code = "A", Name = "شیفت صبح", StartTime = new(7, 0), EndTime = new(15, 0), BreakMinutes = 45, Sequence = 1, SiteId = site.Id };
        var shiftB = new Shift { Code = "B", Name = "شیفت عصر", StartTime = new(15, 0), EndTime = new(23, 0), BreakMinutes = 45, Sequence = 2, SiteId = site.Id };
        db.Shifts.AddRange(shiftA, shiftB);

        var uoms = await db.Uoms.ToDictionaryAsync(u => u.Code, ct);
        // ---------------- انبارها
        var whRaw = new Warehouse { Code = "WH-RM", Name = "انبار مواد اولیه", SiteId = site.Id };
        var whFg = new Warehouse { Code = "WH-FG", Name = "انبار محصول", SiteId = site.Id };
        var whWip = new Warehouse { Code = "WH-WIP", Name = "انبار نیمه‌ساخته (پای کار)", SiteId = site.Id, IsWip = true };
        var whSp = new Warehouse { Code = "WH-SP", Name = "انبار قطعات یدکی", SiteId = site.Id };
        var whScrap = new Warehouse { Code = "WH-SCR", Name = "انبار ضایعات", SiteId = site.Id, IsScrapWarehouse = true, AllowNegative = true };
        var whQ = new Warehouse { Code = "WH-QT", Name = "قرنطینه کیفی", SiteId = site.Id, IsQuarantine = true };
        db.Warehouses.AddRange(whRaw, whFg, whWip, whSp, whScrap, whQ);

        // ---------------- مشتریان و تأمین‌کنندگان
        var customers = new[]
        {
            new Customer { Code = "C001", Name = "فروشگاه‌های زنجیره‌ای افق", City = "تهران", Phone = "021-88000000", CreditLimit = 50_000_000_000, Rating = 92 },
            new Customer { Code = "C002", Name = "بازرگانی پارس الکتریک", City = "اصفهان", Phone = "031-36000000", CreditLimit = 20_000_000_000, Rating = 85 },
            new Customer { Code = "C003", Name = "شرکت توزیع سپهر", City = "مشهد", Phone = "051-38000000", CreditLimit = 15_000_000_000, Rating = 78 },
            new Customer { Code = "C004", Name = "هایپر استار", City = "شیراز", CreditLimit = 30_000_000_000, Rating = 88 },
        };
        db.Customers.AddRange(customers);
        var suppliers = new[]
        {
            new Supplier { Code = "S001", Name = "پتروشیمی جم (گرانول PP)", City = "بوشهر", AvgLeadTimeDays = 10, OnTimeDeliveryRate = 93, QualityRate = 99 },
            new Supplier { Code = "S002", Name = "فولاد مبارکه (ورق)", City = "اصفهان", AvgLeadTimeDays = 14, OnTimeDeliveryRate = 88, QualityRate = 98 },
            new Supplier { Code = "S003", Name = "الکتروموتور ایران", City = "تبریز", AvgLeadTimeDays = 7, OnTimeDeliveryRate = 95, QualityRate = 97 },
            new Supplier { Code = "S004", Name = "کارتن‌سازی البرز", City = "کرج", AvgLeadTimeDays = 3, OnTimeDeliveryRate = 98, QualityRate = 99 },
            new Supplier { Code = "S005", Name = "پیچ و مهره سازان", City = "تهران", AvgLeadTimeDays = 5, OnTimeDeliveryRate = 96, QualityRate = 99 },
        };
        db.Suppliers.AddRange(suppliers);

        // ---------------- گروه‌ها و کالاها
        var catRaw = new ItemCategory { Code = "RM", Name = "مواد اولیه" };
        var catPart = new ItemCategory { Code = "PART", Name = "قطعات" };
        var catFg = new ItemCategory { Code = "FG", Name = "محصولات" };
        var catSp = new ItemCategory { Code = "SP", Name = "قطعات یدکی" };
        db.ItemCategories.AddRange(catRaw, catPart, catFg, catSp);

        Item NewItem(string code, string name, ItemType type, ProcurementType proc, ItemCategory cat, string uom, decimal cost, decimal price = 0,
            decimal safety = 0, decimal reorder = 0, int lead = 0, bool lot = false, Supplier? sup = null, Warehouse? wh = null, decimal moq = 0)
        {
            var i = new Item
            {
                Code = code, Name = name, Type = type, Procurement = proc, CategoryId = cat.Id, UomId = uoms[uom].Id, StandardCost = cost, SalesPrice = price,
                SafetyStock = safety, ReorderPoint = reorder, LeadTimeDays = lead, IsLotTracked = lot, DefaultSupplierId = sup?.Id,
                DefaultWarehouseId = (wh ?? whRaw).Id, MinOrderQty = moq, Barcode = "626" + _rnd.Next(100000000, 999999999),
                RequiresIncomingInspection = type == ItemType.RawMaterial
            };
            db.Items.Add(i);
            return i;
        }

        var pp = NewItem("RM-PP-01", "گرانول پلی‌پروپیلن سفید", ItemType.RawMaterial, ProcurementType.Buy, catRaw, "KG", 950_000, safety: 500, reorder: 1500, lead: 10, lot: true, sup: suppliers[0], moq: 1000);
        var abs = NewItem("RM-ABS-01", "گرانول ABS مشکی", ItemType.RawMaterial, ProcurementType.Buy, catRaw, "KG", 1_400_000, safety: 300, reorder: 800, lead: 10, lot: true, sup: suppliers[0], moq: 500);
        var steel = NewItem("RM-ST-01", "ورق فولادی ۰.۸ میلی‌متر", ItemType.RawMaterial, ProcurementType.Buy, catRaw, "KG", 650_000, safety: 400, reorder: 1000, lead: 14, lot: true, sup: suppliers[1], moq: 1000);
        var paint = NewItem("RM-PNT-01", "رنگ پودری الکترواستاتیک سفید", ItemType.RawMaterial, ProcurementType.Buy, catRaw, "KG", 2_800_000, safety: 50, reorder: 120, lead: 7, lot: true, sup: suppliers[1]);
        var motor = NewItem("PT-MOT-40", "الکتروموتور ۴۰ وات", ItemType.RawMaterial, ProcurementType.Buy, catPart, "PCS", 4_500_000, safety: 200, reorder: 500, lead: 7, sup: suppliers[2], moq: 200);
        var cable = NewItem("PT-CBL-01", "کابل و دوشاخه ۱.۸ متر", ItemType.RawMaterial, ProcurementType.Buy, catPart, "PCS", 850_000, safety: 300, reorder: 800, lead: 5, sup: suppliers[2]);
        var sw = NewItem("PT-SW-03", "کلید ۳ سرعته", ItemType.RawMaterial, ProcurementType.Buy, catPart, "PCS", 420_000, safety: 300, reorder: 800, lead: 5, sup: suppliers[2]);
        var screw = NewItem("PT-SCR-M4", "پیچ M4×12", ItemType.Consumable, ProcurementType.Buy, catPart, "PCS", 8_000, safety: 5000, reorder: 20000, lead: 5, sup: suppliers[4], moq: 10000);
        var box = NewItem("PK-BOX-01", "کارتن بسته‌بندی چاپی", ItemType.Packaging, ProcurementType.Buy, catPart, "PCS", 350_000, safety: 300, reorder: 1000, lead: 3, sup: suppliers[3], moq: 500);
        var foam = NewItem("PK-FOM-01", "یونولیت محافظ", ItemType.Packaging, ProcurementType.Buy, catPart, "SET", 120_000, safety: 300, reorder: 1000, lead: 3, sup: suppliers[3]);

        var housing = NewItem("SF-HSG-01", "بدنه پلاستیکی پنکه", ItemType.SemiFinished, ProcurementType.Make, catPart, "PCS", 1_150_000, safety: 100, wh: whWip);
        var blade = NewItem("SF-BLD-01", "پره ۵ شاخه", ItemType.SemiFinished, ProcurementType.Make, catPart, "PCS", 480_000, safety: 100, wh: whWip);
        var grill = NewItem("SF-GRL-01", "توری فلزی رنگ‌شده", ItemType.SemiFinished, ProcurementType.Make, catPart, "SET", 900_000, safety: 100, wh: whWip);
        var baseP = NewItem("SF-BAS-01", "پایه ABS", ItemType.SemiFinished, ProcurementType.Make, catPart, "PCS", 700_000, safety: 100, wh: whWip);

        var fan = NewItem("FG-FAN-40", "پنکه رومیزی ۴۰ سانتی نوین", ItemType.FinishedGood, ProcurementType.Make, catFg, "PCS", 11_500_000, 16_900_000, safety: 150, lead: 3, lot: true, wh: whFg);
        var fanPro = NewItem("FG-FAN-45P", "پنکه ایستاده ۴۵ سانتی پرو", ItemType.FinishedGood, ProcurementType.Make, catFg, "PCS", 14_800_000, 21_500_000, safety: 80, lead: 3, lot: true, wh: whFg);
        fan.ShelfLifeDays = null;

        var spBearing = NewItem("SP-BRG-6204", "بلبرینگ 6204", ItemType.SparePart, ProcurementType.Buy, catSp, "PCS", 950_000, safety: 10, reorder: 20, lead: 5, wh: whSp);
        var spHeater = NewItem("SP-HTR-01", "المنت گرمکن سیلندر تزریق", ItemType.SparePart, ProcurementType.Buy, catSp, "PCS", 7_500_000, safety: 4, reorder: 6, lead: 10, wh: whSp);
        NewItem("SP-SEAL-01", "کیت آب‌بندی هیدرولیک", ItemType.SparePart, ProcurementType.Buy, catSp, "SET", 12_000_000, safety: 2, reorder: 3, lead: 14, wh: whSp);

        // ---------------- مراکز کاری و ماشین‌ها
        WorkCenter Wc(string code, string name, decimal machineRate, decimal laborRate, int parallel, string color) =>
            new() { Code = code, Name = name, SiteId = site.Id, DepartmentId = depProd.Id, CalendarId = cal.Id, MachineRatePerHour = machineRate,
                LaborRatePerHour = laborRate, OverheadRatePerHour = 600_000, ParallelCapacity = parallel, HoursPerDay = 16, EfficiencyPercent = 90,
                WipWarehouseId = whWip.Id, Color = color };
        var wcInj = Wc("WC-INJ", "سالن تزریق پلاستیک", 3_500_000, 1_200_000, 2, "#1e88e5");
        var wcPrs = Wc("WC-PRS", "پرس‌کاری", 2_500_000, 1_100_000, 1, "#fb8c00");
        var wcPnt = Wc("WC-PNT", "رنگ پودری", 2_000_000, 1_000_000, 1, "#8e24aa");
        var wcAsm = Wc("WC-ASM", "خط مونتاژ", 800_000, 1_000_000, 1, "#43a047");
        var wcPck = Wc("WC-PCK", "بسته‌بندی", 500_000, 900_000, 1, "#00acc1");
        db.WorkCenters.AddRange(wcInj, wcPrs, wcPnt, wcAsm, wcPck);

        Machine M(string code, string name, WorkCenter wc, string maker, string model, double cycle, int perCycle, decimal kw, string crit) =>
            new() { Code = code, Name = name, SiteId = site.Id, WorkCenterId = wc.Id, Manufacturer = maker, Model = model, IdealCycleTimeSeconds = cycle,
                UnitsPerCycle = perCycle, RatedPowerKw = kw, Criticality = crit, SerialNumber = $"SN-{_rnd.Next(10000, 99999)}",
                InstallDate = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-_rnd.Next(1, 8))), State = MachineState.Idle, StateSince = DateTime.UtcNow,
                RunHours = _rnd.Next(2000, 15000), CycleCount = _rnd.Next(100000, 2000000) };
        var inj1 = M("INJ-01", "تزریق ۱ (۲۵۰ تن)", wcInj, "Haitian", "MA2500", 38, 1, 22, "A");
        var inj2 = M("INJ-02", "تزریق ۲ (۴۵۰ تن)", wcInj, "Engel", "Victory 450", 45, 1, 35, "A");
        var prs1 = M("PRS-01", "پرس ضربه‌ای ۸۰ تن", wcPrs, "Amada", "TP-80", 6, 1, 15, "B");
        var pnt1 = M("PNT-01", "کوره و بوث رنگ", wcPnt, "Wagner", "PX-1", 20, 4, 40, "B");
        var asm1 = M("ASM-01", "خط مونتاژ ۱", wcAsm, "نوین", "AL-12", 55, 1, 5, "A");
        var pck1 = M("PCK-01", "دستگاه بسته‌بندی شرینک", wcPck, "Smipack", "BP800", 25, 1, 8, "C");
        var machines = new[] { inj1, inj2, prs1, pnt1, asm1, pck1 };
        db.Machines.AddRange(machines);

        db.Tools.AddRange(
            new Tool { Code = "MLD-HSG", Name = "قالب بدنه پنکه (۱ حفره)", ToolType = "قالب تزریق", Cavities = 1, LifeShots = 500_000, UsedShots = 212_000, CurrentMachineId = inj2.Id },
            new Tool { Code = "MLD-BLD", Name = "قالب پره (۲ حفره)", ToolType = "قالب تزریق", Cavities = 2, LifeShots = 800_000, UsedShots = 640_000, CurrentMachineId = inj1.Id },
            new Tool { Code = "DIE-GRL", Name = "قالب پرس توری", ToolType = "قالب پرس", Cavities = 1, LifeShots = 1_000_000, UsedShots = 350_000, CurrentMachineId = prs1.Id });

        // ---------------- BOM و مسیر
        Bom NewBom(Item parent, params (Item Comp, decimal Qty, decimal Scrap, int? Op)[] lines)
        {
            var b = new Bom { ItemId = parent.Id, Version = "1", IsDefault = true, IsApproved = true, Description = "BOM استاندارد" };
            var n = 10;
            foreach (var (comp, qty, scrap, op) in lines)
                b.Lines.Add(new BomLine { BomId = b.Id, LineNo = n += 10, ComponentId = comp.Id, Quantity = qty, ScrapPercent = scrap, OperationSeq = op, Backflush = true });
            db.Boms.Add(b);
            return b;
        }
        Routing NewRouting(Item parent, params (int Seq, string Name, WorkCenter Wc, Machine? M, decimal Setup, decimal Run, bool Insp)[] ops)
        {
            var r = new Routing { ItemId = parent.Id, Version = "1", IsDefault = true };
            foreach (var (seq, name, wc, m, setup, run, insp) in ops)
                r.Operations.Add(new RoutingOperation { RoutingId = r.Id, Sequence = seq, Name = name, WorkCenterId = wc.Id, PreferredMachineId = m?.Id,
                    SetupMinutes = setup, RunMinutesPerUnit = run, RequiresInspection = insp, QueueMinutes = 30,
                    WorkInstructions = $"۱. بررسی دستورالعمل ایمنی\n۲. کنترل مواد و ابزار\n۳. انجام {name} مطابق نقشه\n۴. ثبت تعداد در ترمینال" });
            db.Routings.Add(r);
            return r;
        }

        NewBom(housing, (pp, 0.85m, 2, null));
        NewRouting(housing, (10, "تزریق بدنه", wcInj, inj2, 45, 0.75m, true));
        NewBom(blade, (pp, 0.32m, 2, null));
        NewRouting(blade, (10, "تزریق پره", wcInj, inj1, 30, 0.35m, true));
        NewBom(baseP, (abs, 0.55m, 2, null));
        NewRouting(baseP, (10, "تزریق پایه", wcInj, inj1, 30, 0.65m, false));
        NewBom(grill, (steel, 0.6m, 5, 10), (paint, 0.04m, 3, 20));
        NewRouting(grill, (10, "پرس و شکل‌دهی توری", wcPrs, prs1, 20, 0.12m, false), (20, "رنگ‌آمیزی و پخت", wcPnt, pnt1, 15, 0.1m, true));
        NewBom(fan, (housing, 1, 0, null), (blade, 1, 0, null), (grill, 1, 0, null), (baseP, 1, 0, null), (motor, 1, 0, null), (cable, 1, 0, null),
            (sw, 1, 0, null), (screw, 12, 1, null), (box, 1, 0.5m, 20), (foam, 1, 0.5m, 20));
        NewRouting(fan, (10, "مونتاژ و تست ایمنی", wcAsm, asm1, 20, 0.9m, true), (20, "بسته‌بندی", wcPck, pck1, 10, 0.4m, false));
        NewBom(fanPro, (housing, 1, 0, null), (blade, 1, 0, null), (grill, 2, 0, null), (baseP, 1, 0, null), (motor, 1, 0, null), (cable, 1, 0, null),
            (sw, 1, 0, null), (screw, 16, 1, null), (box, 1, 0.5m, 20), (foam, 2, 0.5m, 20));
        NewRouting(fanPro, (10, "مونتاژ و تست ایمنی", wcAsm, asm1, 25, 1.2m, true), (20, "بسته‌بندی", wcPck, pck1, 10, 0.5m, false));

        // ---------------- پرسنل
        var names = new[] { ("علی", "احمدی"), ("رضا", "محمدی"), ("مریم", "حسینی"), ("حسن", "کریمی"), ("زهرا", "رضایی"), ("مهدی", "نوری"),
            ("فاطمه", "موسوی"), ("امیر", "صادقی"), ("سارا", "جعفری"), ("محمد", "قاسمی"), ("نرگس", "اکبری"), ("حمید", "رحیمی") };
        var employees = names.Select((n, i) => new Employee
        {
            Code = $"E{101 + i}", FirstName = n.Item1, LastName = n.Item2, SiteId = site.Id, DepartmentId = i < 8 ? depProd.Id : i < 10 ? depQc.Id : depMnt.Id,
            JobTitle = i < 8 ? "اپراتور" : i < 10 ? "بازرس کیفیت" : "تکنسین نت", HourlyRate = 1_000_000 + i * 50_000,
            DefaultShiftId = i % 2 == 0 ? shiftA.Id : shiftB.Id, BadgeNumber = $"RFID{7000 + i}", HireDate = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-1 - i % 5))
        }).ToList();
        db.Employees.AddRange(employees);
        var skills = new[] { new Skill { Code = "SK-INJ", Name = "اپراتوری تزریق" }, new Skill { Code = "SK-ASM", Name = "مونتاژ" },
            new Skill { Code = "SK-QC", Name = "اندازه‌گیری و SPC" }, new Skill { Code = "SK-ELC", Name = "برق صنعتی", RequiresCertificate = true } };
        db.Skills.AddRange(skills);
        for (var i = 0; i < employees.Count; i++)
            db.EmployeeSkills.Add(new EmployeeSkill { EmployeeId = employees[i].Id, SkillId = skills[i % skills.Length].Id, Level = 1 + i % 4 });

        await db.SaveChangesAsync(ct);

        // ---------------- موجودی اولیه (از طریق موتور انبار)
        async Task Receive(Item item, Warehouse wh, decimal qty, decimal cost, string? lot = null)
        {
            await inventory.StageAsync(InventoryTransactionType.PurchaseReceipt, item, wh.Id, qty, cost,
                lot is null ? null : (await inventory.GetOrCreateLotAsync(item, lot, null, null, ct)).Id, "Opening", null, "موجودی اول دوره", "موجودی افتتاحیه", ct);
        }
        await Receive(pp, whRaw, 4200, 950_000, "PP-1404-021");
        await Receive(pp, whRaw, 1800, 985_000, "PP-1404-034");
        await Receive(abs, whRaw, 900, 1_400_000, "ABS-1404-008");
        await Receive(steel, whRaw, 2500, 650_000, "ST-1404-112");
        await Receive(paint, whRaw, 160, 2_800_000, "PNT-1404-05");
        await Receive(motor, whRaw, 640, 4_500_000);
        await Receive(cable, whRaw, 1200, 850_000);
        await Receive(sw, whRaw, 380, 420_000);
        await Receive(screw, whRaw, 36000, 8_000);
        await Receive(box, whRaw, 900, 350_000);
        await Receive(foam, whRaw, 1100, 120_000);
        await Receive(housing, whWip, 260, 1_150_000);
        await Receive(blade, whWip, 420, 480_000);
        await Receive(grill, whWip, 180, 900_000);
        await Receive(baseP, whWip, 300, 700_000);
        await Receive(fan, whFg, 340, 11_500_000, "FG-1404-0610");
        await Receive(fanPro, whFg, 95, 14_800_000, "FGP-1404-0602");
        await Receive(spBearing, whSp, 14, 950_000);
        await Receive(spHeater, whSp, 3, 7_500_000);
        await db.SaveChangesAsync(ct);

        // ---------------- فروش، پیش‌بینی و خرید
        var soDates = new[] { 3, 6, 10, 15, 21, 28 };
        for (var i = 0; i < soDates.Length; i++)
        {
            var so = new SalesOrder
            {
                Number = await numbering.NextAsync("SalesOrder", ct), CustomerId = customers[i % customers.Length].Id, DueDate = DateTime.UtcNow.Date.AddDays(soDates[i]),
                Status = OrderStatus.Confirmed, Priority = i == 0 ? Priority.High : Priority.Normal, SiteId = site.Id, DocumentDate = DateTime.UtcNow.AddDays(-5 + i)
            };
            var q1 = 150 + _rnd.Next(0, 10) * 50;
            so.Lines.Add(new SalesOrderLine { SalesOrderId = so.Id, LineNo = 1, ItemId = fan.Id, Quantity = q1, UnitPrice = fan.SalesPrice });
            if (i % 2 == 0) so.Lines.Add(new SalesOrderLine { SalesOrderId = so.Id, LineNo = 2, ItemId = fanPro.Id, Quantity = 60 + _rnd.Next(0, 6) * 20, UnitPrice = fanPro.SalesPrice });
            so.TotalAmount = so.Lines.Sum(l => l.Amount);
            db.SalesOrders.Add(so);
        }
        var monthStart = PersianDate.ToUtc(PersianDate.StartOfShamsiMonth(PersianDate.ToLocal(DateTime.UtcNow)));
        for (var m = 1; m <= 3; m++)
        {
            db.DemandForecasts.Add(new DemandForecast { ItemId = fan.Id, PeriodStart = monthStart.AddMonths(m), Quantity = 1800 + m * 150, Method = "Holt-Winters" });
            db.DemandForecasts.Add(new DemandForecast { ItemId = fanPro.Id, PeriodStart = monthStart.AddMonths(m), Quantity = 450 + m * 40, Method = "Holt-Winters" });
        }
        var po = new PurchaseOrder { Number = await numbering.NextAsync("PurchaseOrder", ct), SupplierId = suppliers[2].Id, ExpectedDate = DateTime.UtcNow.AddDays(5), Status = OrderStatus.Confirmed, SiteId = site.Id };
        po.Lines.Add(new PurchaseOrderLine { PurchaseOrderId = po.Id, LineNo = 1, ItemId = motor.Id, Quantity = 500, UnitPrice = 4_450_000 });
        po.Lines.Add(new PurchaseOrderLine { PurchaseOrderId = po.Id, LineNo = 2, ItemId = sw.Id, Quantity = 600, UnitPrice = 410_000 });
        po.TotalAmount = po.Lines.Sum(l => l.Amount);
        db.PurchaseOrders.Add(po);
        await db.SaveChangesAsync(ct);

        // ---------------- IIoT: دستگاه‌ها، تگ‌ها، آلارم‌ها و فرمان‌ها
        var tagMap = new Dictionary<Guid, Dictionary<TagPurpose, DeviceTag>>();
        foreach (var m in machines)
        {
            var dev = new Device
            {
                Code = "PLC-" + m.Code, Name = "کنترلر " + m.Name, Protocol = DeviceProtocol.Simulator, Endpoint = "sim://" + m.Code.ToLowerInvariant(),
                Options = $"cycle={m.IdealCycleTimeSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)};scrapRate=0.02;downChance=0.0006;perCycle={m.UnitsPerCycle}",
                PollingIntervalMs = 1000, MachineId = m.Id, IsEnabled = true, AllowRemoteControl = true, SiteId = site.Id
            };
            var tags = new Dictionary<TagPurpose, DeviceTag>();
            DeviceTag T(TagPurpose purpose, string name, string display, TagDataType type, string? unit, double? min = null, double? max = null, bool writable = false, double deadband = 0)
            {
                var t = new DeviceTag { DeviceId = dev.Id, Name = name, DisplayName = display, Address = name, DataType = type, Purpose = purpose, Unit = unit,
                    MinValue = min, MaxValue = max, IsWritable = writable, Deadband = deadband };
                dev.Tags.Add(t);
                tags[purpose] = t;
                return t;
            }
            T(TagPurpose.GoodCounter, "GoodCount", "شمارنده سالم", TagDataType.UInt32, "عدد");
            T(TagPurpose.ScrapCounter, "ScrapCount", "شمارنده ضایعات", TagDataType.UInt32, "عدد");
            T(TagPurpose.RunningState, "Running", "در حال کار", TagDataType.Boolean, null);
            T(TagPurpose.FaultCode, "FaultCode", "کد خطا", TagDataType.Int16, null);
            T(TagPurpose.Temperature, "Temperature", m.Code.StartsWith("INJ") ? "دمای سیلندر" : m.Code.StartsWith("PNT") ? "دمای کوره" : "دمای موتور",
                TagDataType.Float32, "°C", 0, m.Code.StartsWith("INJ") ? 260 : m.Code.StartsWith("PNT") ? 220 : 90, deadband: 0.2);
            T(TagPurpose.Pressure, "Pressure", "فشار هیدرولیک", TagDataType.Float32, "bar", 0, 200, deadband: 0.5);
            T(TagPurpose.Vibration, "Vibration", "لرزش", TagDataType.Float32, "mm/s", 0, 12, deadband: 0.05);
            T(TagPurpose.Power, "Power", "توان لحظه‌ای", TagDataType.Float32, "kW", 0, (double)(m.RatedPowerKw ?? 20) * 1.2, deadband: 0.1);
            T(TagPurpose.Energy, "Energy", "انرژی تجمعی", TagDataType.Float64, "kWh", deadband: 0.01);
            T(TagPurpose.CycleTime, "CycleTime", "زمان سیکل", TagDataType.Float32, "s", deadband: 0.1);
            T(TagPurpose.Setpoint, "TempSetpoint", "نقطه تنظیم دما", TagDataType.Float32, "°C", 0, m.Code.StartsWith("INJ") ? 250 : 200, writable: true);
            T(TagPurpose.Command, "Command", "فرمان", TagDataType.Int16, null, 0, 99, writable: true);
            db.Devices.Add(dev);
            tagMap[m.Id] = tags;

            var temp = tags[TagPurpose.Temperature];
            db.AlarmRules.Add(new AlarmRule { Name = $"دمای بالا - {m.Name}", TagId = temp.Id, Condition = AlarmCondition.GreaterThan,
                Threshold = temp.MaxValue!.Value * 0.93, Hysteresis = 3, DelaySeconds = 5, Severity = Severity.Major, Message = $"دمای {m.Name} از حد مجاز بالاتر رفت", NotifyExternal = true });
            db.AlarmRules.Add(new AlarmRule { Name = $"لرزش شدید - {m.Name}", TagId = tags[TagPurpose.Vibration].Id, Condition = AlarmCondition.GreaterThan,
                Threshold = 7.1, Hysteresis = 0.5, DelaySeconds = 10, Severity = Severity.Critical, Message = $"لرزش غیرعادی در {m.Name} — احتمال خرابی بلبرینگ",
                CreateMaintenanceOrder = true });
            db.AlarmRules.Add(new AlarmRule { Name = $"فشار پایین - {m.Name}", TagId = tags[TagPurpose.Pressure].Id, Condition = AlarmCondition.LessThan,
                Threshold = 20, Hysteresis = 5, DelaySeconds = 15, Severity = Severity.Minor, Message = $"فشار هیدرولیک {m.Name} پایین است", IsEnabled = m.Code.StartsWith("INJ") || m.Code.StartsWith("PRS") });

            var running = tags[TagPurpose.RunningState];
            db.RemoteCommands.AddRange(
                new RemoteCommand { Name = "شروع", DeviceId = dev.Id, Kind = RemoteCommandKind.Start, RequiresConfirmation = true, InterlockTagId = tags[TagPurpose.FaultCode].Id, InterlockValue = 0, Icon = "play_arrow", Color = "success" },
                new RemoteCommand { Name = "توقف", DeviceId = dev.Id, Kind = RemoteCommandKind.Stop, RequiresConfirmation = true, Icon = "stop", Color = "warning" },
                new RemoteCommand { Name = "توقف اضطراری", DeviceId = dev.Id, Kind = RemoteCommandKind.EmergencyStop, RequiresConfirmation = true, Icon = "dangerous", Color = "error", RequiredPermission = Perm.RemoteControl.EmergencyStop },
                new RemoteCommand { Name = "ریست خطا", DeviceId = dev.Id, Kind = RemoteCommandKind.ResetFault, RequiresConfirmation = true, Icon = "restart_alt", Color = "info" },
                new RemoteCommand { Name = "تنظیم دمای کاری", DeviceId = dev.Id, Kind = RemoteCommandKind.WriteTag, TagId = tags[TagPurpose.Setpoint].Id,
                    MinValue = 0, MaxValue = tags[TagPurpose.Setpoint].MaxValue, RequiresApproval = m.Criticality == "A", RequiresConfirmation = true, Icon = "thermostat", Color = "primary",
                    InterlockTagId = running.Id, InterlockValue = null });
            if (m == inj1 || m == inj2)
            {
                var recipe = new Recipe { Code = m == inj1 ? "RCP-BLADE" : "RCP-HOUSING", Name = m == inj1 ? "دستورالعمل تزریق پره" : "دستورالعمل تزریق بدنه", DeviceId = dev.Id, ItemId = (m == inj1 ? blade : housing).Id };
                recipe.Parameters.Add(new RecipeParameter { RecipeId = recipe.Id, TagId = tags[TagPurpose.Setpoint].Id, Value = m == inj1 ? 225 : 235 });
                db.Recipes.Add(recipe);
                db.RemoteCommands.Add(new RemoteCommand { Name = "بارگذاری Recipe", DeviceId = dev.Id, Kind = RemoteCommandKind.LoadRecipe, Value = recipe.Code, RequiresApproval = true, Icon = "menu_book", Color = "secondary" });
            }
        }

        // نمونه پیکربندی دستگاه‌های واقعی (غیرفعال) برای راهنمایی
        var modbus = new Device { Code = "GW-MODBUS", Name = "گیت‌وی Modbus TCP کمپرسور", Protocol = DeviceProtocol.ModbusTcp, Endpoint = "192.168.1.50:502", Options = "unitId=1;byteOrder=ABCD", IsEnabled = false, SiteId = site.Id };
        modbus.Tags.Add(new DeviceTag { DeviceId = modbus.Id, Name = "AirPressure", DisplayName = "فشار هوای فشرده", Address = "HR:40001", DataType = TagDataType.Float32, Unit = "bar", Scale = 0.01 });
        modbus.Tags.Add(new DeviceTag { DeviceId = modbus.Id, Name = "CompressorRun", DisplayName = "کمپرسور روشن", Address = "CO:1", DataType = TagDataType.Boolean, IsWritable = true });
        var opc = new Device { Code = "GW-OPCUA", Name = "سرور OPC UA خط رنگ", Protocol = DeviceProtocol.OpcUa, Endpoint = "opc.tcp://192.168.1.60:4840", Options = "security=None", IsEnabled = false, SiteId = site.Id };
        opc.Tags.Add(new DeviceTag { DeviceId = opc.Id, Name = "OvenTemp", DisplayName = "دمای کوره", Address = "ns=2;s=Oven.Temperature", DataType = TagDataType.Float32, Unit = "°C" });
        var mqtt = new Device { Code = "GW-MQTT", Name = "سنسورهای بی‌سیم انرژی (MQTT)", Protocol = DeviceProtocol.Mqtt, Endpoint = "mqtt://localhost:1883", Options = "clientId=novinerp;qos=1", IsEnabled = false, SiteId = site.Id };
        mqtt.Tags.Add(new DeviceTag { DeviceId = mqtt.Id, Name = "MainMeter", DisplayName = "کنتور اصلی", Address = "factory/energy/main|$.kwh", DataType = TagDataType.Float64, Unit = "kWh", Purpose = TagPurpose.Energy });
        var s7 = new Device { Code = "GW-S7", Name = "PLC زیمنس S7-1200 پرس", Protocol = DeviceProtocol.SiemensS7, Endpoint = "192.168.0.10", Options = "cpu=S71200;rack=0;slot=1", IsEnabled = false, SiteId = site.Id };
        s7.Tags.Add(new DeviceTag { DeviceId = s7.Id, Name = "StrokeCount", DisplayName = "تعداد ضرب", Address = "DB1.DBD0", DataType = TagDataType.UInt32 });
        db.Devices.AddRange(modbus, opc, mqtt, s7);

        // ---------------- کیفیت
        var planHsg = new InspectionPlan { Code = "QP-HSG", Name = "کنترل ابعادی بدنه", ItemId = housing.Id, Type = InspectionType.InProcess, SampleSize = 5, FrequencyUnits = 100 };
        var chLen = new QualityCharacteristic { InspectionPlanId = planHsg.Id, Name = "قطر محل موتور", Type = CharacteristicType.Variable, Nominal = 62.0, Lsl = 61.8, Usl = 62.2, Unit = "mm", IsCritical = true, Gauge = "کولیس دیجیتال" };
        var chWeight = new QualityCharacteristic { InspectionPlanId = planHsg.Id, Name = "وزن قطعه", Type = CharacteristicType.Variable, Nominal = 820, Lsl = 800, Usl = 840, Unit = "g", Gauge = "ترازو" };
        planHsg.Characteristics.AddRange([chLen, chWeight]);
        var planFan = new InspectionPlan { Code = "QP-FAN", Name = "تست نهایی پنکه", ItemId = fan.Id, Type = InspectionType.Final, SampleSize = 1, FrequencyUnits = 1 };
        var chHipot = new QualityCharacteristic { InspectionPlanId = planFan.Id, Name = "تست عایقی (Hi-Pot)", Type = CharacteristicType.Attribute, IsCritical = true };
        var chRpm = new QualityCharacteristic { InspectionPlanId = planFan.Id, Name = "دور موتور سرعت ۳", Type = CharacteristicType.Variable, Nominal = 1350, Lsl = 1280, Usl = 1420, Unit = "rpm" };
        planFan.Characteristics.AddRange([chHipot, chRpm]);
        db.InspectionPlans.AddRange(planHsg, planFan);

        // ---------------- نگهداری
        foreach (var m in machines)
        {
            db.MaintenancePlans.Add(new MaintenancePlan { Code = $"PM-{m.Code}-M", Name = $"سرویس ماهانه {m.Name}", MachineId = m.Id, Trigger = MaintenanceTrigger.Calendar,
                Interval = 30, LastPerformedAt = DateTime.UtcNow.AddDays(-_rnd.Next(5, 29)), EstimatedMinutes = 120,
                Checklist = "بررسی سطح روغن هیدرولیک\nروغن‌کاری نقاط گریس‌خور\nبررسی اتصالات برقی\nتمیزکاری فیلترها\nبررسی سنسورهای ایمنی" });
            db.MaintenancePlans.Add(new MaintenancePlan { Code = $"PM-{m.Code}-H", Name = $"تعویض فیلتر روغن {m.Name}", MachineId = m.Id, Trigger = MaintenanceTrigger.RunHours,
                Interval = 2000, LastPerformedCounter = m.RunHours - _rnd.Next(100, 1900), EstimatedMinutes = 60, Checklist = "تعویض فیلتر\nنمونه‌برداری روغن" });
        }
        await db.SaveChangesAsync(ct);

        // ---------------- تاریخچه ۱۴ روزه (تولید، توقف، کیفیت، انرژی، تعمیرات)
        await SeedHistoryAsync(machines, tagMap, employees, fan, fanPro, housing, blade, grill, baseP, chLen, chWeight, chRpm, planHsg, planFan, whFg, ct);

        // ---------------- دستورات کار جاری (زنده با شبیه‌ساز)
        var live = new (Item Item, decimal Qty, Machine Machine, int DueDays, Priority P)[]
        {
            (blade, 1200, inj1, 2, Priority.High), (housing, 800, inj2, 3, Priority.Normal), (grill, 900, prs1, 4, Priority.Normal),
            (fan, 400, asm1, 3, Priority.Urgent), (fanPro, 150, pck1, 6, Priority.Normal)
        };
        foreach (var (item, qty, machine, due, p) in live)
        {
            var wo = await workOrders.CreateAsync(new CreateWorkOrderRequest(item.Id, qty, DateTime.UtcNow.AddHours(-3), DateTime.UtcNow.AddDays(due), p.ToString(), null, Release: true), ct);
            var op = await db.WorkOrderOperations.Where(o => o.WorkOrderId == wo.Id).OrderBy(o => o.Sequence).FirstAsync(ct);
            if (machine == pnt1) continue;
            await workOrders.OperationActionAsync(new OperationActionRequest(op.Id, "start", machine.Id), ct);
        }
        // دستورات برنامه‌ریزی‌شده آینده
        await workOrders.CreateAsync(new CreateWorkOrderRequest(fan.Id, 600, DateTime.UtcNow.AddDays(2), DateTime.UtcNow.AddDays(8), "Normal", null), ct);
        await workOrders.CreateAsync(new CreateWorkOrderRequest(fanPro.Id, 200, DateTime.UtcNow.AddDays(4), DateTime.UtcNow.AddDays(12), "Normal", null, CreateChildOrders: true), ct);

        db.WebhookSubscriptions.Add(new WebhookSubscription { Name = "نمونه اتصال به ERP مالی", Url = "https://example.com/novinerp/webhook", Events = "ProductionReported,WorkOrderStatusChanged", Secret = "change-me", IsActive = false });
        db.ScheduledReports.Add(new ScheduledReport { ReportKey = "oee-by-machine", Title = "گزارش روزانه OEE", Format = "xlsx", IntervalHours = 24, RangeDays = 1, IsActive = false });
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Demo data seeded.");
    }

    private async Task SeedHistoryAsync(Machine[] machines, Dictionary<Guid, Dictionary<TagPurpose, DeviceTag>> tagMap, List<Employee> employees,
        Item fan, Item fanPro, Item housing, Item blade, Item grill, Item baseP, QualityCharacteristic chLen, QualityCharacteristic chWeight,
        QualityCharacteristic chRpm, InspectionPlan planHsg, InspectionPlan planFan, Warehouse whFg, CancellationToken ct)
    {
        var reasons = await db.DowntimeReasons.Where(r => !r.IsPlanned).ToListAsync(ct);
        var scrapReasons = await db.ScrapReasons.ToListAsync(ct);
        var shifts = await db.Shifts.OrderBy(s => s.Sequence).ToListAsync(ct);
        var itemFor = new Dictionary<Guid, Item> { [machines[0].Id] = blade, [machines[1].Id] = housing, [machines[2].Id] = grill, [machines[3].Id] = grill, [machines[4].Id] = fan, [machines[5].Id] = fan };
        var todayLocal = PersianDate.ToLocal(DateTime.UtcNow).Date;

        foreach (var m in machines)
        {
            var item = itemFor[m.Id];
            // یک دستور کار تکمیل‌شده برای هر ماشین در بازه تاریخچه
            var wo = new WorkOrder
            {
                Number = await numbering.NextAsync("WorkOrder", ct), ItemId = item.Id, PlannedQty = 0, Status = WorkOrderStatus.Closed,
                PlannedStart = DateTime.UtcNow.AddDays(-14), PlannedEnd = DateTime.UtcNow.AddDays(-1), ActualStart = DateTime.UtcNow.AddDays(-14),
                ActualEnd = DateTime.UtcNow.AddDays(-1), DueDate = DateTime.UtcNow.AddDays(-1), Priority = Priority.Normal, SiteId = m.SiteId, Notes = "داده تاریخچه نمونه"
            };
            var op = new WorkOrderOperation { WorkOrderId = wo.Id, Sequence = 10, Name = "عملیات اصلی", WorkCenterId = m.WorkCenterId!.Value, MachineId = m.Id, Status = OperationStatus.Completed };
            wo.Operations.Add(op);
            db.WorkOrders.Add(wo);

            var quality = 0.94 + _rnd.NextDouble() * 0.05;
            var perf = 0.78 + _rnd.NextDouble() * 0.17;
            var energyTag = tagMap[m.Id][TagPurpose.Energy];
            double energy = _rnd.Next(20_000, 90_000);

            for (var d = 14; d >= 0; d--)
            {
                var day = todayLocal.AddDays(-d);
                if (day.DayOfWeek == DayOfWeek.Friday && d > 0) continue;
                foreach (var s in shifts)
                {
                    var start = PersianDate.ToUtc(day + s.StartTime.ToTimeSpan());
                    if (start >= DateTime.UtcNow.AddMinutes(-20)) continue;
                    var shiftMinutes = s.NetHours * 60;
                    // امروز: فقط تا لحظه راه‌اندازی (دقیقه‌های باقی‌مانده را شمارنده زنده ثبت می‌کند)
                    if (start.AddMinutes(shiftMinutes) > DateTime.UtcNow) shiftMinutes = Math.Max(10, (DateTime.UtcNow - start).TotalMinutes - 2);
                    var downMinutes = _rnd.NextDouble() < 0.55 ? Math.Min(_rnd.Next(10, 95), (int)(shiftMinutes / 4)) : 0;
                    if (downMinutes > 0)
                    {
                        var ds = start.AddMinutes(_rnd.Next(5, Math.Max(6, (int)(shiftMinutes - downMinutes))));
                        db.DowntimeEvents.Add(new DowntimeEvent { MachineId = m.Id, StartTime = ds, EndTime = ds.AddMinutes(downMinutes),
                            ReasonId = reasons[_rnd.Next(reasons.Count)].Id, Source = _rnd.NextDouble() < 0.6 ? "Sensor" : "Manual", WorkOrderId = wo.Id, SiteId = m.SiteId });
                    }
                    var run = shiftMinutes - downMinutes;
                    var total = Math.Floor(run * 60 / m.IdealCycleTimeSeconds * m.UnitsPerCycle * (perf + (_rnd.NextDouble() - 0.5) * 0.08));
                    var good = Math.Floor(total * (quality + (_rnd.NextDouble() - 0.5) * 0.02));
                    var scrap = total - good;
                    var emp = employees[_rnd.Next(0, 8)];
                    db.ProductionReports.Add(new ProductionReport
                    {
                        WorkOrderId = wo.Id, OperationId = op.Id, MachineId = m.Id, EmployeeId = emp.Id, ShiftId = s.Id, StartTime = start, EndTime = start.AddMinutes(shiftMinutes),
                        GoodQty = (decimal)good, ScrapQty = (decimal)scrap, ScrapReasonId = scrap > 0 ? scrapReasons[_rnd.Next(scrapReasons.Count)].Id : null,
                        Source = "Sensor", SiteId = m.SiteId, CreatedBy = "history"
                    });
                    wo.GoodQty += (decimal)good;
                    wo.ScrapQty += (decimal)scrap;
                    op.GoodQty += (decimal)good;
                    op.ScrapQty += (decimal)scrap;
                    op.ActualRunMinutes += (decimal)run;

                    // انرژی ساعتی
                    for (var h = 0; h < Math.Ceiling(shiftMinutes / 60); h++)
                    {
                        var hour = start.AddHours(h);
                        var kwh = (double)(m.RatedPowerKw ?? 10) * (0.55 + _rnd.NextDouble() * 0.35);
                        db.TagHourlyAggregates.Add(new TagHourlyAggregate { TagId = energyTag.Id, Hour = new DateTime(hour.Year, hour.Month, hour.Day, hour.Hour, 0, 0, DateTimeKind.Utc),
                            First = energy, Last = energy + kwh, Min = energy, Max = energy + kwh, Avg = energy + kwh / 2, Count = 3600 });
                        energy += kwh;
                    }
                }
            }
            energyTag.LastValue = Math.Round(energy, 3);
            energyTag.LastValueAt = DateTime.UtcNow;
            energyTag.LastQualityGood = true;
            wo.PlannedQty = wo.GoodQty + wo.ScrapQty;
            wo.LaborCost = Math.Round(op.ActualRunMinutes / 60 * 1_100_000, 0);
            wo.MachineCost = Math.Round(op.ActualRunMinutes / 60 * 2_500_000, 0);
            wo.OverheadCost = Math.Round(op.ActualRunMinutes / 60 * 600_000, 0);
            wo.MaterialCost = Math.Round(wo.GoodQty * item.StandardCost * 0.55m, 0);
            wo.StandardCost = Math.Round(wo.PlannedQty * item.StandardCost, 0);
            m.TotalCount = (long)(wo.GoodQty + wo.ScrapQty);
        }

        // بازرسی‌ها برای SPC (۳۰ زیرگروه)
        var start0 = DateTime.UtcNow.AddDays(-12);
        for (var g = 0; g < 30; g++)
        {
            var insp = new Inspection { Number = $"QC-H{g + 1:000}", InspectionPlanId = planHsg.Id, Type = InspectionType.InProcess, ItemId = housing.Id, InspectedQty = 5,
                Result = InspectionResult.Passed, Inspector = "خانم حسینی", DocumentDate = start0.AddHours(g * 9) };
            var drift = g > 22 ? (g - 22) * 0.012 : 0;
            for (var s = 0; s < 5; s++)
            {
                var v = Math.Round(62.0 + drift + Normal() * 0.045, 3);
                var w = Math.Round(820 + Normal() * 5.5, 1);
                insp.Measurements.Add(new InspectionMeasurement { InspectionId = insp.Id, CharacteristicId = chLen.Id, SampleNo = s + 1, Subgroup = 1, Value = v, Passed = chLen.IsInSpec(v), MeasuredAt = insp.DocumentDate, MachineId = machines[1].Id });
                insp.Measurements.Add(new InspectionMeasurement { InspectionId = insp.Id, CharacteristicId = chWeight.Id, SampleNo = s + 1, Subgroup = 1, Value = w, Passed = chWeight.IsInSpec(w), MeasuredAt = insp.DocumentDate, MachineId = machines[1].Id });
            }
            if (insp.Measurements.Any(x => !x.Passed)) { insp.Result = InspectionResult.Failed; insp.RejectedQty = insp.Measurements.Count(x => !x.Passed); }
            db.Inspections.Add(insp);
        }
        for (var g = 0; g < 25; g++)
        {
            var insp = new Inspection { Number = $"QC-F{g + 1:000}", InspectionPlanId = planFan.Id, Type = InspectionType.Final, ItemId = fan.Id, InspectedQty = 1,
                Result = InspectionResult.Passed, Inspector = "خانم حسینی", DocumentDate = start0.AddHours(g * 10) };
            var rpm = Math.Round(1350 + Normal() * 18, 0);
            insp.Measurements.Add(new InspectionMeasurement { InspectionId = insp.Id, CharacteristicId = chRpm.Id, SampleNo = 1, Subgroup = 1, Value = rpm, Passed = chRpm.IsInSpec(rpm), MeasuredAt = insp.DocumentDate });
            db.Inspections.Add(insp);
        }
        db.NonConformances.Add(new NonConformance { Number = "NCR-0001", Title = "پلیسه در لبه بدنه پنکه", ItemId = housing.Id, Quantity = 48, Severity = Severity.Major,
            Status = CaseStatus.InProgress, Disposition = NcrDisposition.Rework, DefectDescription = "پلیسه ۰.۳ میلی‌متری در خط جدایش قالب", RootCause = "سایش سطح جدایش قالب", CostOfQuality = 6_500_000 });
        db.CorrectiveActions.Add(new CorrectiveAction { Number = "CAPA-0001", Title = "پولیش و اصلاح خط جدایش قالب بدنه", Owner = "واحد ابزارسازی", DueDate = DateTime.UtcNow.AddDays(7),
            Analysis = "۵ چرا: پلیسه ← نشتی مذاب ← فاصله در سطح جدایش ← سایش ← عدم اجرای PM قالب", Action = "پولیش قالب + افزودن PM قالب هر ۵۰ هزار شات", Status = CaseStatus.Open });

        // سوابق تعمیرات
        var types = new[] { MaintenanceType.Corrective, MaintenanceType.Preventive, MaintenanceType.Corrective, MaintenanceType.Emergency };
        for (var i = 0; i < 10; i++)
        {
            var m = machines[_rnd.Next(machines.Length)];
            var req = DateTime.UtcNow.AddDays(-_rnd.Next(1, 14)).AddHours(-_rnd.Next(0, 10));
            var type = types[i % types.Length];
            db.MaintenanceOrders.Add(new MaintenanceOrder
            {
                Number = await numbering.NextAsync("Maintenance", ct), Title = type == MaintenanceType.Preventive ? $"سرویس دوره‌ای {m.Name}" : $"رفع خرابی {m.Name}",
                MachineId = m.Id, Type = type, Priority = type == MaintenanceType.Emergency ? Priority.Critical : Priority.Normal,
                Status = i < 8 ? CaseStatus.Closed : CaseStatus.Open, RequestedAt = req, StartedAt = i < 8 ? req.AddMinutes(15) : null,
                CompletedAt = i < 8 ? req.AddMinutes(_rnd.Next(40, 240)) : null, MachineStopped = type != MaintenanceType.Preventive,
                ProblemDescription = type == MaintenanceType.Preventive ? "اجرای چک‌لیست ماهانه" : "صدای غیرعادی و افزایش لرزش",
                WorkPerformed = i < 8 ? "تعویض بلبرینگ و تنظیم تسمه" : null, FailureCause = type == MaintenanceType.Preventive ? null : "فرسودگی بلبرینگ",
                LaborCost = _rnd.Next(2, 12) * 1_000_000, PartsCost = _rnd.Next(0, 3) * 950_000, ReportedBy = "operator", SiteId = m.SiteId
            });
        }
        await db.SaveChangesAsync(ct);
    }

    private double Normal()
    {
        var u1 = 1.0 - _rnd.NextDouble();
        var u2 = 1.0 - _rnd.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
    }
}
