using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Contracts;
using NovinERP.Domain.Common;

namespace NovinERP.Application.Data;

/// <summary>
/// سرویس CRUD عمومی مبتنی بر متادیتا: جست‌وجو، فیلتر، مرتب‌سازی، صفحه‌بندی، ترجمه ارجاع‌ها،
/// اعتبارسنجی، حذف منطقی، و Upsert برای ورود دسته‌ای داده.
/// </summary>
public sealed class EntityCrudService(IAppDbContext db, EntityRegistry registry, ICurrentUser user)
{
    private static readonly MethodInfo QueryMethod = typeof(EntityCrudService).GetMethod(nameof(QueryTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo LookupMethod = typeof(EntityCrudService).GetMethod(nameof(LookupTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo TextsMethod = typeof(EntityCrudService).GetMethod(nameof(TextsTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo FindUniqueMethod = typeof(EntityCrudService).GetMethod(nameof(FindByUniqueTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo AllMethod = typeof(EntityCrudService).GetMethod(nameof(AllTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;

    public EntityDescriptor Describe(string route) => registry.ByRoute(route) ?? throw new NotFoundException("موجودیت", route);

    public void EnsureCanView(EntityDescriptor d)
    {
        if (!user.HasPermission(d.ViewPermission)) throw new ForbiddenException();
    }

    public void EnsureCanEdit(EntityDescriptor d)
    {
        if (!user.HasPermission(d.EditPermission)) throw new ForbiddenException();
    }

    // ------------------------------------------------------------------ Query
    public async Task<PagedResult<Dictionary<string, object?>>> QueryAsync(EntityDescriptor d, QueryRequest q, CancellationToken ct = default)
    {
        EnsureCanView(d);
        var task = (Task<PagedResult<Dictionary<string, object?>>>)QueryMethod.MakeGenericMethod(d.Type).Invoke(this, [d, q, ct])!;
        return await task;
    }

    private async Task<PagedResult<Dictionary<string, object?>>> QueryTypedAsync<T>(EntityDescriptor d, QueryRequest q, CancellationToken ct) where T : class
    {
        IQueryable<T> query = db.Set<T>().AsNoTracking();
        query = ApplySearch(query, d, q.Search);
        query = ApplyFilter(query, d, q.Filter);
        var total = await query.CountAsync(ct);
        query = ApplySort(query, d, q.SortBy, q.Descending);
        var pageSize = Math.Clamp(q.PageSize, 1, 5000);
        var page = Math.Max(1, q.Page);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var rows = await ToRowsAsync(d, items.Cast<object>().ToList(), ct);
        return new PagedResult<Dictionary<string, object?>>(rows, total, page, pageSize);
    }

    public async Task<List<object>> GetAllAsync(EntityDescriptor d, string? search = null, string? filter = null, CancellationToken ct = default)
    {
        EnsureCanView(d);
        var task = (Task<List<object>>)AllMethod.MakeGenericMethod(d.Type).Invoke(this, [d, search, filter, ct])!;
        return await task;
    }

    private async Task<List<object>> AllTypedAsync<T>(EntityDescriptor d, string? search, string? filter, CancellationToken ct) where T : class
    {
        IQueryable<T> query = db.Set<T>().AsNoTracking();
        query = ApplySearch(query, d, search);
        query = ApplyFilter(query, d, filter);
        query = ApplySort(query, d, null, false);
        return (await query.Take(100_000).ToListAsync(ct)).Cast<object>().ToList();
    }

    /// <summary>تبدیل موجودیت‌ها به ردیف‌های کلید/مقدار همراه با متن نمایشی ارجاع‌ها و عنوان enumها.</summary>
    public async Task<List<Dictionary<string, object?>>> ToRowsAsync(EntityDescriptor d, IReadOnlyList<object> items, CancellationToken ct)
    {
        var lookupTexts = new Dictionary<string, Dictionary<Guid, string>>();
        foreach (var f in d.Fields.Where(f => f.LookupType is not null))
        {
            var ids = items.Select(i => f.Property.GetValue(i)).OfType<Guid>().Where(g => g != Guid.Empty).Distinct().ToList();
            lookupTexts[f.Name] = ids.Count == 0 ? [] : await GetTextsAsync(f.LookupType!, ids, ct);
        }
        var rows = new List<Dictionary<string, object?>>(items.Count);
        foreach (var item in items)
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in d.Fields)
            {
                var v = f.Property.GetValue(item);
                row[f.Name] = v is Enum e ? e.ToString() : v;
                if (f.LookupType is not null)
                    row[f.Name + "__text"] = v is Guid g && lookupTexts[f.Name].TryGetValue(g, out var text) ? text : null;
                else if (f.EnumType is not null && v is Enum ev)
                    row[f.Name + "__text"] = ev.Title();
            }
            row["__display"] = d.DisplayText(item);
            rows.Add(row);
        }
        return rows;
    }

    public async Task<Dictionary<Guid, string>> GetTextsAsync(Type target, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var td = registry.ByType(target);
        if (td is null) return [];
        var task = (Task<Dictionary<Guid, string>>)TextsMethod.MakeGenericMethod(target).Invoke(this, [td, ids, ct])!;
        return await task;
    }

    private async Task<Dictionary<Guid, string>> TextsTypedAsync<T>(EntityDescriptor d, IReadOnlyList<Guid> ids, CancellationToken ct) where T : class
    {
        var list = await db.Set<T>().AsNoTracking().IgnoreQueryFilters().Where(x => ids.Contains(EF.Property<Guid>(x, "Id"))).ToListAsync(ct);
        return list.ToDictionary(x => (Guid)d.KeyProperty!.GetValue(x)!, x => d.DisplayText(x));
    }

    public async Task<List<LookupItem>> LookupAsync(EntityDescriptor d, string? search, int take = 50, CancellationToken ct = default)
    {
        var task = (Task<List<LookupItem>>)LookupMethod.MakeGenericMethod(d.Type).Invoke(this, [d, search, take, ct])!;
        return await task;
    }

    private async Task<List<LookupItem>> LookupTypedAsync<T>(EntityDescriptor d, string? search, int take, CancellationToken ct) where T : class
    {
        IQueryable<T> query = db.Set<T>().AsNoTracking();
        if (d.Field("IsActive") is not null)
            query = query.Where(x => EF.Property<bool>(x, "IsActive"));
        query = ApplySearch(query, d, search);
        query = ApplySort(query, d, null, false);
        var list = await query.Take(take).ToListAsync(ct);
        return list.Select(x => new LookupItem((Guid)d.KeyProperty!.GetValue(x)!, d.DisplayText(x))).ToList();
    }

    public async Task<object?> FindAsync(EntityDescriptor d, string id, CancellationToken ct = default)
    {
        EnsureCanView(d);
        var key = ConvertValue(id, d.KeyProperty!.PropertyType);
        return await db.FindAsyncUntyped(d.Type, key!, ct);
    }

    // ------------------------------------------------------------------ Mutations
    public async Task<object> CreateAsync(EntityDescriptor d, IDictionary<string, object?> values, CancellationToken ct = default)
    {
        EnsureCanEdit(d);
        if (!d.CanCreate) throw new BusinessException($"ایجاد «{d.Title}» از این مسیر مجاز نیست؛ از فرم تخصصی استفاده کنید.");
        var entity = Activator.CreateInstance(d.Type)!;
        Apply(d, entity, values, isNew: true);
        await ValidateAsync(d, entity, isNew: true, ct);
        if (entity is AuditableEntity a) a.CreatedBy = user.UserName;
        db.AddUntyped(entity);
        await db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task<object> UpdateAsync(EntityDescriptor d, string id, IDictionary<string, object?> values, CancellationToken ct = default)
    {
        EnsureCanEdit(d);
        if (!d.CanEdit) throw new BusinessException($"ویرایش «{d.Title}» مجاز نیست.");
        var entity = await FindAsync(d, id, ct) ?? throw new NotFoundException(d.Title, id);
        Apply(d, entity, values, isNew: false);
        await ValidateAsync(d, entity, isNew: false, ct);
        if (entity is AuditableEntity a) { a.ModifiedBy = user.UserName; }
        await db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task DeleteAsync(EntityDescriptor d, string id, CancellationToken ct = default)
    {
        EnsureCanEdit(d);
        if (!d.CanDelete) throw new BusinessException($"حذف «{d.Title}» مجاز نیست.");
        var entity = await FindAsync(d, id, ct) ?? throw new NotFoundException(d.Title, id);
        db.RemoveUntyped(entity); // در DbContext به حذف منطقی تبدیل می‌شود
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            throw new BusinessException("این رکورد در اسناد دیگر استفاده شده و قابل حذف نیست؛ می‌توانید آن را غیرفعال کنید.");
        }
    }

    /// <summary>درج یا به‌روزرسانی بر اساس کلید یکتا (کد/شماره) یا شناسه — برای ورود داده از Excel/CSV/JSON.</summary>
    public async Task<(bool Inserted, object Entity)> UpsertAsync(EntityDescriptor d, IDictionary<string, object?> values, CancellationToken ct = default)
    {
        object? existing = null;
        if (values.TryGetValue("Id", out var idVal) && idVal is not null && !string.IsNullOrWhiteSpace(idVal.ToString()))
            existing = await FindAsync(d, idVal.ToString()!, ct);
        if (existing is null && d.UniqueProperty is not null && values.TryGetValue(d.UniqueProperty.Name, out var uv) && uv is not null)
        {
            var task = (Task<object?>)FindUniqueMethod.MakeGenericMethod(d.Type).Invoke(this, [d.UniqueProperty.Name, uv.ToString()!, ct])!;
            existing = await task;
        }
        if (existing is null)
        {
            values.Remove("Id");
            return (true, await CreateAsync(d, values, ct));
        }
        Apply(d, existing, values, isNew: false);
        await ValidateAsync(d, existing, false, ct);
        await db.SaveChangesAsync(ct);
        return (false, existing);
    }

    private async Task<object?> FindByUniqueTypedAsync<T>(string property, string value, CancellationToken ct) where T : class =>
        await db.Set<T>().FirstOrDefaultAsync(x => EF.Property<string>(x, property) == value, ct);

    private void Apply(EntityDescriptor d, object entity, IDictionary<string, object?> values, bool isNew)
    {
        foreach (var (key, raw) in values)
        {
            var f = d.Field(key);
            if (f is null || f.ReadOnly) continue;
            var value = raw;
            // پشتیبانی از ورود متن نمایشی به جای شناسه برای ارجاع‌ها (مثلاً کد کالا در فایل Excel)
            if (f.LookupType is not null && value is not null && value is not Guid && !Guid.TryParse(Unwrap(value)?.ToString(), out _))
            {
                var text = Unwrap(value)?.ToString();
                value = string.IsNullOrWhiteSpace(text) ? null : ResolveLookupByText(f.LookupType, text!);
            }
            try
            {
                f.Property.SetValue(entity, ConvertValue(value, f.Property.PropertyType));
            }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException)
            {
                throw new BusinessException($"مقدار فیلد «{f.Title}» نامعتبر است: {Unwrap(value)}");
            }
        }
    }

    private Guid? ResolveLookupByText(Type target, string text)
    {
        var td = registry.ByType(target);
        if (td?.UniqueProperty is null) return null;
        var code = text.Split(" - ")[0].Trim();
        var task = (Task<object?>)FindUniqueMethod.MakeGenericMethod(target).Invoke(this, [td.UniqueProperty.Name, code, CancellationToken.None])!;
        var entity = task.GetAwaiter().GetResult();
        return entity is null ? throw new BusinessException($"«{text}» در «{td.Title}» یافت نشد.") : (Guid)td.KeyProperty!.GetValue(entity)!;
    }

    private async Task ValidateAsync(EntityDescriptor d, object entity, bool isNew, CancellationToken ct)
    {
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(entity, new ValidationContext(entity), results, true))
            throw new BusinessException(string.Join(" | ", results.Select(r => Localize(d, r))));

        foreach (var f in d.Fields.Where(f => f.Required && f.Kind == "lookup"))
            if (f.Property.GetValue(entity) is Guid g && g == Guid.Empty)
                throw new BusinessException($"فیلد «{f.Title}» الزامی است.");

        if (d.UniqueProperty is not null && d.UniqueProperty.GetValue(entity) is string unique && !string.IsNullOrWhiteSpace(unique))
        {
            var id = d.KeyProperty!.GetValue(entity);
            var task = (Task<object?>)FindUniqueMethod.MakeGenericMethod(d.Type).Invoke(this, [d.UniqueProperty.Name, unique, ct])!;
            var other = await task;
            if (other is not null && !Equals(d.KeyProperty.GetValue(other), id))
                throw new BusinessException($"{d.Fields.First(f => f.Name == d.UniqueProperty.Name).Title} «{unique}» تکراری است.");
        }
    }

    private static string Localize(EntityDescriptor d, ValidationResult r)
    {
        var field = r.MemberNames.Select(d.Field).FirstOrDefault(f => f is not null);
        var title = field?.Title ?? r.MemberNames.FirstOrDefault() ?? "";
        var msg = r.ErrorMessage ?? "";
        if (msg.Contains("required", StringComparison.OrdinalIgnoreCase)) return $"فیلد «{title}» الزامی است.";
        if (msg.Contains("maximum length", StringComparison.OrdinalIgnoreCase)) return $"طول فیلد «{title}» بیش از حد مجاز است ({field?.MaxLength}).";
        if (msg.Contains("e-mail", StringComparison.OrdinalIgnoreCase)) return $"«{title}» یک ایمیل معتبر نیست.";
        if (msg.Contains("URL", StringComparison.OrdinalIgnoreCase)) return $"«{title}» یک آدرس اینترنتی معتبر نیست.";
        if (msg.Contains("between", StringComparison.OrdinalIgnoreCase)) return $"مقدار «{title}» خارج از محدوده مجاز است.";
        return d.Fields.Aggregate(msg, (acc, f) => acc.Replace(f.Name, f.Title));
    }

    // ------------------------------------------------------------------ Expression helpers
    private static IQueryable<T> ApplySearch<T>(IQueryable<T> query, EntityDescriptor d, string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return query;
        var s = search.NormalizePersian();
        var x = Expression.Parameter(typeof(T), "x");
        Expression? body = null;
        var contains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
        foreach (var f in d.Fields.Where(f => f.Kind == "string" && (f.ShowInGrid || f.Name is "Code" or "Name" or "Number")).Take(8))
        {
            var prop = Expression.Property(x, f.Property);
            var cond = Expression.AndAlso(Expression.NotEqual(prop, Expression.Constant(null, typeof(string))),
                Expression.Call(prop, contains, Expression.Constant(s)));
            body = body is null ? cond : Expression.OrElse(body, cond);
        }
        if (Guid.TryParse(s, out var gid) && d.KeyProperty?.PropertyType == typeof(Guid))
        {
            var eq = Expression.Equal(Expression.Property(x, d.KeyProperty), Expression.Constant(gid));
            body = body is null ? eq : Expression.OrElse(body, eq);
        }
        return body is null ? query : query.Where(Expression.Lambda<Func<T, bool>>(body, x));
    }

    /// <summary>فیلتر ساده: Status=Released;PlannedQty>=100;Name~پیچ</summary>
    private static IQueryable<T> ApplyFilter<T>(IQueryable<T> query, EntityDescriptor d, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return query;
        var x = Expression.Parameter(typeof(T), "x");
        foreach (var part in filter.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] ops = [">=", "<=", "!=", "=", ">", "<", "~"];
            var op = ops.FirstOrDefault(part.Contains);
            if (op is null) continue;
            var idx = part.IndexOf(op, StringComparison.Ordinal);
            var name = part[..idx].Trim();
            var raw = part[(idx + op.Length)..].Trim();
            var f = d.Field(name);
            if (f is null) continue;
            var prop = Expression.Property(x, f.Property);
            Expression cond;
            if (op == "~" && f.Kind == "string")
            {
                cond = Expression.AndAlso(Expression.NotEqual(prop, Expression.Constant(null, typeof(string))),
                    Expression.Call(prop, typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!, Expression.Constant(raw)));
            }
            else
            {
                object? value = raw is "null" or "" ? null : ConvertValue(raw, f.Property.PropertyType);
                var constant = Expression.Constant(value, f.Property.PropertyType);
                cond = op switch
                {
                    "=" => Expression.Equal(prop, constant),
                    "!=" => Expression.NotEqual(prop, constant),
                    ">" => Expression.GreaterThan(prop, constant),
                    "<" => Expression.LessThan(prop, constant),
                    ">=" => Expression.GreaterThanOrEqual(prop, constant),
                    "<=" => Expression.LessThanOrEqual(prop, constant),
                    _ => Expression.Equal(prop, constant)
                };
            }
            query = query.Where(Expression.Lambda<Func<T, bool>>(cond, x));
        }
        return query;
    }

    private static IQueryable<T> ApplySort<T>(IQueryable<T> query, EntityDescriptor d, string? sortBy, bool desc)
    {
        var f = sortBy is null ? null : d.Field(sortBy);
        f ??= d.Field("Code") ?? d.Field("Number") ?? d.Field("Name") ?? d.Field("CreatedAt") ?? d.Field("Timestamp");
        var ordered = false;
        if (f is not null)
        {
            if (sortBy is null && f.Name is "CreatedAt" or "Timestamp" or "Number") desc = true;
            query = Order(query, f.Property, desc ? "OrderByDescending" : "OrderBy");
            ordered = true;
        }
        // کلید یکتا به عنوان معیار دوم تا صفحه‌بندی پایدار باشد (بدون تکرار یا جا افتادن ردیف‌های با مقدار برابر)
        var id = typeof(T).GetProperty("Id");
        if (id is not null && f?.Property.Name != "Id") query = Order(query, id, ordered ? (desc ? "ThenByDescending" : "ThenBy") : "OrderBy");
        return query;
    }

    private static IQueryable<T> Order<T>(IQueryable<T> query, System.Reflection.PropertyInfo property, string methodName)
    {
        var x = Expression.Parameter(typeof(T), "x");
        var lambda = Expression.Lambda(Expression.Property(x, property), x);
        var method = typeof(Queryable).GetMethods().First(m => m.Name == methodName && m.GetParameters().Length == 2)
            .MakeGenericMethod(typeof(T), property.PropertyType);
        return (IQueryable<T>)method.Invoke(null, [query, lambda])!;
    }

    private static object? Unwrap(object? value) => value is JsonElement je
        ? je.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => je.GetString(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => je.GetRawText(),
            _ => je.GetRawText()
        }
        : value;

    public static object? ConvertValue(object? raw, Type target)
    {
        raw = Unwrap(raw);
        var underlying = Nullable.GetUnderlyingType(target);
        var isNullable = !target.IsValueType || underlying is not null;
        var t = underlying ?? target;
        if (raw is null || raw is string { Length: 0 } || raw is string s0 && string.IsNullOrWhiteSpace(s0))
            return isNullable ? null : t == typeof(string) ? string.Empty : Activator.CreateInstance(t);
        if (t.IsInstanceOfType(raw)) return raw;

        var str = Convert.ToString(raw, CultureInfo.InvariantCulture)!.Trim().ToLatinDigits();
        if (t == typeof(string)) return raw.ToString();
        if (t == typeof(Guid)) return Guid.Parse(str);
        if (t.IsEnum)
        {
            if (int.TryParse(str, out var n)) return Enum.ToObject(t, n);
            if (Enum.TryParse(t, str, true, out var ev)) return ev;
            foreach (var e in Enum.GetValues(t).Cast<Enum>())
                if (e.Title() == str) return e;
            throw new FormatException(str);
        }
        if (t == typeof(bool))
            return str.ToLowerInvariant() switch
            {
                "1" or "true" or "yes" or "بله" or "دارد" or "فعال" or "✓" => true,
                _ => false
            };
        if (t == typeof(DateTime))
        {
            if (PersianDate.TryParseShamsi(str, out var sh)) return PersianDate.ToUtc(sh);
            var dt = DateTime.Parse(str, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        }
        if (t == typeof(DateOnly))
        {
            if (PersianDate.TryParseShamsi(str, out var sh)) return DateOnly.FromDateTime(sh);
            return DateOnly.FromDateTime(DateTime.Parse(str, CultureInfo.InvariantCulture));
        }
        if (t == typeof(TimeOnly)) return TimeOnly.Parse(str, CultureInfo.InvariantCulture);
        str = str.Replace(",", "").Replace("٫", ".");
        return Convert.ChangeType(str, t, CultureInfo.InvariantCulture);
    }
}

/// <summary>متدهای کمکی غیرجنریک روی DbContext.</summary>
public static class DbContextUntypedExtensions
{
    public static async Task<object?> FindAsyncUntyped(this IAppDbContext db, Type type, object key, CancellationToken ct)
    {
        var method = typeof(DbContextUntypedExtensions).GetMethod(nameof(FindTyped), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);
        return await (Task<object?>)method.Invoke(null, [db, key, ct])!;
    }

    private static async Task<object?> FindTyped<T>(IAppDbContext db, object key, CancellationToken ct) where T : class =>
        await db.Set<T>().FindAsync([key], ct);

    public static void AddUntyped(this IAppDbContext db, object entity)
    {
        var method = typeof(DbContextUntypedExtensions).GetMethod(nameof(AddTyped), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(entity.GetType());
        method.Invoke(null, [db, entity]);
    }

    private static void AddTyped<T>(IAppDbContext db, T entity) where T : class => db.Set<T>().Add(entity);

    public static void RemoveUntyped(this IAppDbContext db, object entity)
    {
        var method = typeof(DbContextUntypedExtensions).GetMethod(nameof(RemoveTyped), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(entity.GetType());
        method.Invoke(null, [db, entity]);
    }

    private static void RemoveTyped<T>(IAppDbContext db, T entity) where T : class => db.Set<T>().Remove(entity);
}
