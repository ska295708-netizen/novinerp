using System.Text;
using Microsoft.AspNetCore.Identity;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;
using NovinERP.Infrastructure.Labels;

namespace NovinERP.Infrastructure.Identity;

/// <summary>
/// ورود دومرحله‌ای با برنامه‌های احراز هویت (TOTP — Google Authenticator، Microsoft Authenticator، ...):
/// فعال‌سازی با QR، کدهای بازیابی یک‌بار مصرف، و بازنشانی توسط مدیر برای کاربری که گوشی خود را از دست داده است.
/// کد نادرست در شمارش تلاش ناموفق (قفل حساب) لحاظ می‌شود.
/// </summary>
public sealed class TwoFactorService(UserManager<AppUser> users, TokenService tokens)
{
    public const string Issuer = "NovinERP";
    private string Provider => users.Options.Tokens.AuthenticatorTokenProvider;

    private static string Clean(string code) => code.ToLatinDigits().Replace(" ", "").Replace("-", "").Trim();

    public async Task<TwoFactorStatusDto> StatusAsync(AppUser user) =>
        new(await users.GetTwoFactorEnabledAsync(user), await users.CountRecoveryCodesAsync(user));

    public async Task<TwoFactorSetupDto> SetupAsync(AppUser user)
    {
        if (await users.GetTwoFactorEnabledAsync(user)) throw new BusinessException("ورود دومرحله‌ای قبلاً فعال شده است.");
        await users.ResetAuthenticatorKeyAsync(user);
        var key = await users.GetAuthenticatorKeyAsync(user) ?? throw new BusinessException("ایجاد کلید امکان‌پذیر نشد.");
        var label = Uri.EscapeDataString($"{Issuer}:{user.UserName}");
        var uri = $"otpauth://totp/{label}?secret={key}&issuer={Issuer}&digits=6&period=30";
        return new TwoFactorSetupDto(FormatKey(key), uri, LabelService.BarcodeSvg(uri, "qr"));
    }

    private static string FormatKey(string key)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < key.Length; i += 4) sb.Append(key.AsSpan(i, Math.Min(4, key.Length - i))).Append(' ');
        return sb.ToString().TrimEnd().ToLowerInvariant();
    }

    public async Task<RecoveryCodesDto> EnableAsync(AppUser user, string code)
    {
        if (!await users.VerifyTwoFactorTokenAsync(user, Provider, Clean(code)))
            throw new BusinessException("کد وارد‌شده صحیح نیست؛ ساعت گوشی را بررسی و کد جدید را وارد کنید.");
        await users.SetTwoFactorEnabledAsync(user, true);
        await tokens.RevokeAllAsync(user.Id); // نشست‌های قبلی (بدون مرحله دوم) باطل می‌شوند
        return new RecoveryCodesDto((await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10))?.ToList() ?? []);
    }

    public async Task<RecoveryCodesDto> RegenerateRecoveryCodesAsync(AppUser user, string code)
    {
        if (!await users.GetTwoFactorEnabledAsync(user)) throw new BusinessException("ورود دومرحله‌ای فعال نیست.");
        if (!await users.VerifyTwoFactorTokenAsync(user, Provider, Clean(code))) throw new BusinessException("کد وارد‌شده صحیح نیست.");
        return new RecoveryCodesDto((await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10))?.ToList() ?? []);
    }

    public async Task DisableAsync(AppUser user, string password)
    {
        if (!await users.CheckPasswordAsync(user, password)) throw new BusinessException("رمز عبور نادرست است.");
        await users.SetTwoFactorEnabledAsync(user, false);
        await users.ResetAuthenticatorKeyAsync(user);
    }

    /// <summary>بازنشانی توسط مدیر (گم شدن گوشی).</summary>
    public async Task AdminResetAsync(AppUser user)
    {
        await users.SetTwoFactorEnabledAsync(user, false);
        await users.ResetAuthenticatorKeyAsync(user);
        await tokens.RevokeAllAsync(user.Id);
    }

    /// <summary>بررسی کد مرحله دوم هنگام ورود (کد برنامه یا کد بازیابی). کد نادرست تلاش ناموفق شمرده می‌شود.</summary>
    public async Task<bool> VerifyLoginCodeAsync(AppUser user, string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        var clean = Clean(code);
        var ok = clean.Length == 6 && clean.All(char.IsAsciiDigit)
            ? await users.VerifyTwoFactorTokenAsync(user, Provider, clean)
            : (await users.RedeemTwoFactorRecoveryCodeAsync(user, code.Trim().ToLatinDigits())).Succeeded;
        if (ok) await users.ResetAccessFailedCountAsync(user);
        else await users.AccessFailedAsync(user);
        return ok;
    }
}
