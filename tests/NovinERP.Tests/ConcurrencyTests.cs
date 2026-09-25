using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NovinERP.Application.Data;
using NovinERP.Contracts;
using NovinERP.Infrastructure.Identity;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Tests;

/// <summary>مواردی که در آزمون بار پیدا شدند.</summary>
[Collection("app")]
public class ConcurrencyTests(AppFixture app)
{
    [Fact]
    public async Task Parallel_requests_with_the_same_api_key_are_all_authenticated()
    {
        string raw;
        await using (var s = app.Scope())
            (raw, _) = await s.ServiceProvider.GetRequiredService<ApiKeyService>().CreateAsync("gateway", "IIoT.Configure", null);

        // دو درخواست همزمان: درخواست دوم کلید را پیش از ذخیره درخواست اول خوانده است
        await using var second = app.Scope();
        var secondDb = second.ServiceProvider.GetRequiredService<AppDbContext>();
        _ = await secondDb.ApiKeys.SingleAsync(k => k.Name == "gateway");
        await using (var first = app.Scope())
            Assert.NotNull(await first.ServiceProvider.GetRequiredService<ApiKeyService>().ValidateAsync(raw, "10.0.0.5"));
        Assert.NotNull(await second.ServiceProvider.GetRequiredService<ApiKeyService>().ValidateAsync(raw, "10.0.0.6"));

        await using var check = app.Scope();
        var key = await check.ServiceProvider.GetRequiredService<AppDbContext>().ApiKeys.SingleAsync(k => k.Name == "gateway");
        Assert.NotNull(key.LastUsedAt);
    }

    [Fact]
    public async Task Paging_is_stable_when_sort_values_repeat()
    {
        await using var s = app.Scope();
        var crud = s.ServiceProvider.GetRequiredService<EntityCrudService>();
        var d = crud.Describe("tags"); // نام تگ‌ها (مثلاً Temperature) در دستگاه‌های مختلف تکراری است
        var total = (await crud.QueryAsync(d, new QueryRequest { Page = 1, PageSize = 1 })).Total;
        Assert.True(total > 20);

        var ids = new List<object?>();
        for (var page = 1; (page - 1) * 7 < total; page++)
            ids.AddRange((await crud.QueryAsync(d, new QueryRequest { Page = page, PageSize = 7 })).Items.Select(r => r["Id"]));

        Assert.Equal(total, ids.Count);
        Assert.Equal(total, ids.Distinct().Count());
    }
}
