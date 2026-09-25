# نوین ERP — سامانه یکپارچه مدیریت و اتوماسیون تولید

نوین ERP یک سامانه کامل **ERP + MES + IIoT** فارسی برای هر نوع کارخانه (گسسته، فرایندی، مونتاژی، تزریق، بسته‌بندی، ...) است
که در سه نسخه ارائه می‌شود:

| نسخه | فناوری | کاربرد |
|---|---|---|
| **وب** (سرور + رابط کاربری) | ASP.NET Core 10، Blazor Server، MudBlazor، SignalR | همه بخش‌ها، مدیریت، گزارش‌ها، API |
| **دسکتاپ** | .NET 10 + Avalonia (ویندوز / لینوکس / مک) | اتاق کنترل، ترمینال اپراتور، داشبورد زنده |
| **اندروید** | Kotlin + Jetpack Compose (Material 3) | کف کارگاه: ترمینال، اسکن بارکد، آلارم، کنترل از راه دور |

همه نسخه‌ها کاملاً فارسی و راست‌به‌چپ هستند، تاریخ‌ها شمسی نمایش داده می‌شوند و از قلم وزیرمتن استفاده می‌کنند.

---

## امکانات

### برنامه‌ریزی و تولید (MES / APS)
- دستور کار با **انفجار خودکار BOM و مسیر تولید** (قطعات فانتوم، زیرمونتاژها، دستورهای کار فرزند)
- ترمینال اپراتور: صف کار ماشین، راه‌اندازی/شروع/توقف/تکمیل عملیات، ثبت تولید سالم و ضایعات، اعلام توقف با علت
- کسر خودکار مواد (Backflush) به روش FEFO، رسید خودکار محصول، ردیابی بچ/لات (Genealogy رو به جلو و عقب)
- **MRP II** با سطح‌بندی LLC، سیاست‌های اندازه انباشته، Pegging و تبدیل پیشنهاد به دستور کار/درخواست خرید
- **زمان‌بندی ظرفیت محدود** (EDD، اولویت، SPT، کمترین Slack، FIFO) با نمودار گانت
- بهای تمام‌شده دستور کار (مواد، دستمزد، ماشین، سربار)

### پایش ماشین‌آلات و OEE
- محاسبه **OEE** استاندارد (دسترس‌پذیری × عملکرد × کیفیت) بر اساس شیفت‌ها، توقفات برنامه‌ریزی‌شده/نشده و زمان سیکل ایده‌آل
- تشخیص خودکار وضعیت ماشین (در حال کار، بیکار، خراب، راه‌اندازی، تعمیرات) از روی سنسورها
- ثبت خودکار توقف و ثبت خودکار تولید از شمارنده‌های PLC
- داشبورد زنده، صفحه **Andon** برای نمایشگرهای سالن، پارتو توقفات و ضایعات

### اینترنت اشیای صنعتی (IIoT)
- اتصال به **Modbus TCP / RTU، OPC UA، MQTT، Siemens S7، HTTP/JSON، پورت سریال (ASCII/Regex)** و شبیه‌ساز
- مقیاس‌بندی، Deadband، ثبت تاریخچه (Historian) با تجمیع ساعتی و نگهداری قابل تنظیم
- موتور آلارم با تأخیر، هیسترزیس، تشخیص داده کهنه، تأیید (Acknowledge) و اعلان
- دریافت داده از Edge و گیت‌وی‌ها از طریق API (`/api/v1/iiot/ingest`)

### کنترل از راه دور
- فرمان‌های شروع، توقف، **توقف اضطراری**، ریست خطا، پالس، نوشتن مقدار و بارگذاری Recipe
- محدوده مجاز مقدار، **اینترلاک ایمنی**، تأیید دو‌نفره (اصل چهار چشم) با مهلت، مجوز جداگانه برای توقف اضطراری
- ثبت کامل سوابق (چه کسی، چه زمانی، چه مقداری، به چه دلیل) و تأیید بیومتریک در اندروید

### کیفیت، نگهداری و انبار
- بازرسی ورودی/حین تولید/نهایی، **SPC** (نمودار X̄-R و I-MR، Cp/Cpk/Pp/Ppk، قوانین Western Electric)، NCR
- نت پیشگیرانه بر اساس تقویم، ساعت کارکرد، تعداد سیکل یا شرایط سنسور؛ درخواست تعمیر؛ MTBF و MTTR
- انبارهای چندگانه، بچ و تاریخ انقضا، انتقال، انبارگردانی، نقطه سفارش، میانگین موزون بها، اسکن بارکد
- فروش، خرید، تأمین‌کنندگان، مشتریان، منابع انسانی و شیفت‌ها

### گزارش، داده و یکپارچگی
- **۲۴ گزارش آماده** (OEE، تولید، توقفات، ضایعات، انرژی، بهای تمام‌شده، انبار، کیفیت، نت، ممیزی فرمان‌ها و ...) با خروجی
  Excel، PDF، CSV، JSON، XML و HTML و ارسال زمان‌بندی‌شده با ایمیل
- مدیریت داده عمومی برای **۷۴ موجودیت** با جستجو، فیلتر، ورود/خروج Excel/CSV/JSON/XML و قالب ورود داده
- **REST API** کامل با مستندات OpenAPI در `/api-docs`، احراز هویت JWT یا کلید API
- **وب‌هوک** با امضای HMAC-SHA256، اعلان ایمیل و پیامک، پشتیبان‌گیری خودکار

### امنیت و دسترسی
- نقش‌ها و **بیش از ۵۰ مجوز** ریز (قابل تعریف برای هر نقش یا هر کاربر)، ۹ نقش پیش‌فرض
- JWT با توکن تمدید چرخشی، قفل حساب، محدودیت نرخ درخواست، ثبت ممیزی همه تغییرات، حذف نرم

---

## معماری

```
src/
  Core/NovinERP.Domain            موجودیت‌ها و قوانین دامنه
  Core/NovinERP.Application       موتورهای کسب‌وکار (MRP، زمان‌بندی، OEE، SPC، انبار، کنترل از راه دور، گزارش‌ها)
  Shared/NovinERP.Contracts       DTOها، مجوزها و کلاینت API (مشترک بین سرور و دسکتاپ)
  Infrastructure/NovinERP.Infrastructure   EF Core، Identity، خروجی‌ها، وب‌هوک، زمان‌بندها، داده اولیه
  Infrastructure/NovinERP.IIoT    درایورهای تجهیزات، مدیر دستگاه‌ها، Historian و موتور آلارم
  Server/NovinERP.Server          API، هاب SignalR و رابط کاربری وب (Blazor)
  Clients/NovinERP.Desktop        برنامه دسکتاپ (Avalonia)
  Clients/android                 برنامه اندروید (Kotlin / Compose)
tests/NovinERP.Tests              آزمون‌های واحد و یکپارچگی
```

پایگاه داده: **SQLite** (پیش‌فرض، بدون نیاز به نصب)، **SQL Server** یا **PostgreSQL**.

---

## اجرای سریع

### با .NET (توسعه و آزمایش)
نیازمندی: [.NET SDK 10](https://dotnet.microsoft.com/download)

```bash
dotnet run --project src/Server/NovinERP.Server
```
سپس `http://localhost:5080` را باز کنید. در اولین اجرا پایگاه داده SQLite در `data/` ساخته می‌شود و یک کارخانه نمونه
(تولید پنکه) با ۶ ماشین شبیه‌سازی‌شده، ۱۴ روز سابقه تولید، سفارش‌ها و موجودی ایجاد می‌شود.

### با Docker (استقرار عملیاتی)
```bash
cp .env.example .env        # رمز پایگاه داده و JWT_SIGNING_KEY را تنظیم کنید (openssl rand -base64 48)
docker compose up -d
```
این دستور سرور (پورت 8080)، **PostgreSQL 16** و کارگزار **MQTT** (پورت 1883) را اجرا می‌کند.

### حساب‌های نمایشی
| نام کاربری | رمز | نقش |
|---|---|---|
| admin | Admin@123 | مدیر سیستم |
| manager | Manager@123 | مدیر کارخانه |
| planner | Planner@123 | برنامه‌ریز تولید |
| supervisor | Supervisor@123 | سرپرست تولید |
| operator | Operator@123 | اپراتور |
| quality | Quality@123 | بازرس کیفیت |
| maint | Maint@123 | تکنسین تعمیرات |
| store | Store@123 | انباردار |

> حساب‌های نمایشی (به‌جز admin) فقط وقتی `Database:SeedDemoData=true` باشد ساخته می‌شوند.

---

## نسخه دسکتاپ
```bash
dotnet run --project src/Clients/NovinERP.Desktop
```
در صفحه ورود آدرس سرور را وارد کنید. برای ساخت فایل اجرایی مستقل (بدون نیاز به نصب .NET):
```bash
./deploy/publish-desktop.sh                 # win-x64، linux-x64 و osx-arm64
./deploy/publish-desktop.sh win-x64         # فقط ویندوز
```

## نسخه اندروید
نیازمندی: Android Studio (یا JDK 17 + Android SDK 35). حداقل اندروید ۸٫۰.
```bash
cd src/Clients/android
./gradlew assembleDebug        # خروجی: app/build/outputs/apk/debug/app-debug.apk
```
آدرس سرور در صفحه ورود قابل تغییر است (پیش‌فرض در `app/build.gradle.kts` → `DEFAULT_SERVER`).
برای اتصال HTTP بدون TLS در شبکه داخلی، `res/xml/network_security_config.xml` تنظیم شده است؛ در محیط عملیاتی از HTTPS استفاده کنید.

امکانات: داشبورد و OEE زنده، وضعیت ماشین‌ها و نمودار سنسورها، دستورهای کار، ترمینال اپراتور، اسکن بارکد/QR با دوربین و
ثبت تراکنش انبار، آلارم‌ها با اعلان سیستمی (حتی وقتی برنامه بسته است)، کنترل از راه دور با تأیید اثر انگشت، درخواست تعمیر و گزارش‌ها.

---

## اتصال به تجهیزات و سنسورها

از منوی **داده‌ها ← دستگاه / PLC / گیت‌وی** دستگاه تعریف کنید، سپس برای آن **تگ** بسازید. تنظیمات اضافه در فیلد
«گزینه‌ها» به شکل `key=value;key2=value2` وارد می‌شود.

| پروتکل | نمونه آدرس دستگاه (Endpoint) | نمونه آدرس تگ | گزینه‌ها |
|---|---|---|---|
| Modbus TCP | `192.168.1.50:502` | `HR:40001`، `IR:30010`، `CO:1`، `DI:10001`، بیت: `HR:40010.3` | `unitId=1;byteOrder=CDAB` |
| Modbus RTU | `COM3` یا `/dev/ttyUSB0` | مانند بالا | `baud=9600;parity=None;stopBits=1;unitId=1` |
| OPC UA | `opc.tcp://10.0.0.5:4840` | `ns=2;s=Line1.Temperature` | `security=None;user=...;password=...` |
| MQTT | `mqtt://broker:1883` یا `mqtts://...` | `factory/line1/sensors\|temperature` (موضوع\|مسیر JSON) | `user=...;password=...;qos=1` |
| Siemens S7 | `192.168.0.10` | `DB1.DBD0`، `M0.0`، `DB10.DBW4` | `cpu=S71500;rack=0;slot=1` |
| HTTP/JSON | `http://gateway/api/values` | مسیر JSON مثل `data.temperature` | `writeUrl=...` |
| پورت سریال | `COM4` | عبارت منظم، مثلاً `T=([0-9.]+)` | `baud=9600;newLine=\r\n` |
| شبیه‌ساز | `sim://line1` | — (بر اساس «کاربرد» تگ) | `cycle=30;scrapRate=0.02` |

با تعیین **کاربرد تگ** (شمارنده سالم، شمارنده ضایعات، وضعیت کار، کد خطا، دما، انرژی، ...) سیستم به‌طور خودکار
وضعیت ماشین، توقفات، تولید و OEE را محاسبه می‌کند.

### ارسال داده از Edge / اسکریپت
```bash
curl -X POST http://SERVER/api/v1/iiot/ingest \
  -H "X-Api-Key: <کلید API>" -H "Content-Type: application/json" \
  -d '{"device":"EDGE-01","values":[{"tag":"line1.temp","value":72.4}]}'
```

---

## یکپارچگی با نرم‌افزارهای دیگر
- **REST API**: همه امکانات در `/api/v1/...` — مستندات تعاملی در `/api-docs`، مشخصات OpenAPI در `/openapi/v1.json`
- **احراز هویت**: `POST /api/v1/auth/login` برای JWT، یا هدر `X-Api-Key` (کلیدها در بخش «یکپارچگی» ساخته می‌شوند)
- **داده عمومی**: `GET/POST/PUT/DELETE /api/v1/data/{route}`، خروجی `.../export?format=xlsx|csv|json|xml|pdf|html`، ورود `.../import`
- **گزارش مستقیم** برای Power BI / Excel: `GET /api/v1/reports/{key}/export?format=csv&from=1405/01/01&to=1405/06/31`
- **وب‌هوک**: رویدادهای `WorkOrderCreated`، `WorkOrderStatusChanged`، `ProductionReported`، `AlarmRaised`، `InventoryPosted`،
  `NcrCreated`، `MachineDown` و `MaintenanceCreated` با هدرهای `X-Novin-Event` و امضای `X-Novin-Signature: sha256=<HMAC>`
- **زمان واقعی**: هاب SignalR در `/hubs/live` (تله‌متری، وضعیت ماشین، آلارم‌ها، اعلان‌ها)

---

## پیکربندی (appsettings.json یا متغیر محیطی)

| کلید | متغیر محیطی | توضیح |
|---|---|---|
| `Database:Provider` | `Database__Provider` | `Sqlite`، `SqlServer` یا `PostgreSQL` |
| `Database:ConnectionString` | `Database__ConnectionString` | رشته اتصال |
| `Database:SeedDemoData` | `Database__SeedDemoData` | ساخت کارخانه نمونه و کاربران نمایشی |
| `Jwt:SigningKey` | `Jwt__SigningKey` | **الزامی در محیط عملیاتی** (حداقل ۳۲ کاراکتر تصادفی) |
| `IIoT:RetentionDays` | `IIoT__RetentionDays` | مدت نگهداری داده خام سنسورها |
| `Backup:*` | `Backup__Folder` و ... | پشتیبان‌گیری خودکار |
| `Notifications:*` | `Notifications__SmtpHost` و ... | ایمیل (SMTP) و پیامک |

### نکات امنیتی استقرار
1. `Jwt:SigningKey` را مقداردهی کنید؛ سرور در محیط عملیاتی با کلید پیش‌فرض اجرا نمی‌شود.
2. رمز `admin` را پس از اولین ورود تغییر دهید و برای استقرار واقعی `SeedDemoData=false` قرار دهید.
3. سرور را پشت یک Reverse Proxy با HTTPS (مثل Nginx یا IIS) قرار دهید.
4. در کارگزار MQTT احراز هویت را فعال کنید (`deploy/mosquitto/mosquitto.conf`).

---

## آزمون‌ها
```bash
dotnet test
```
شامل آزمون موتورهای MRP، SPC، OEE، آلارم، Modbus و شبیه‌ساز و آزمون یکپارچه جریان کامل تولید، مجوزها و کنترل از راه دور.
