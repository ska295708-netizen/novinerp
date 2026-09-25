using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NovinERP.Infrastructure.Identity;

namespace NovinERP.Tests;

[Collection("app")]
public class TwoFactorTests(AppFixture app)
{
    /// <summary>کد TOTP طبق RFC 6238 (همان الگوریتم برنامه‌های احراز هویت).</summary>
    public static string Totp(string base32Key, DateTime? at = null)
    {
        var key = Base32(base32Key.Replace(" ", "").ToUpperInvariant());
        var step = (long)((at ?? DateTime.UtcNow) - DateTime.UnixEpoch).TotalSeconds / 30;
        var counter = BitConverter.GetBytes(step);
        if (BitConverter.IsLittleEndian) Array.Reverse(counter);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    private static byte[] Base32(string s)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = 0; var value = 0; var output = new List<byte>();
        foreach (var c in s.TrimEnd('='))
        {
            value = (value << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8) { output.Add((byte)(value >> (bits - 8))); bits -= 8; }
        }
        return [.. output];
    }

    [Fact]
    public async Task Authenticator_enrollment_login_codes_and_recovery_codes()
    {
        await using var s = app.Scope();
        var users = s.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var twoFactor = s.ServiceProvider.GetRequiredService<TwoFactorService>();
        var user = new AppUser { UserName = "tfa-" + Guid.NewGuid().ToString("N")[..8], FullName = "آزمون دومرحله‌ای", Email = "tfa@novinerp.local" };
        Assert.True((await users.CreateAsync(user, "Tfa@12345")).Succeeded);

        var setup = await twoFactor.SetupAsync(user);
        Assert.StartsWith("otpauth://totp/NovinERP", setup.AuthenticatorUri);
        Assert.StartsWith("<svg", setup.QrSvg);
        await Assert.ThrowsAsync<NovinERP.Application.Abstractions.BusinessException>(() => twoFactor.EnableAsync(user, "000000"));

        var codes = await twoFactor.EnableAsync(user, Totp(setup.SharedKey));
        Assert.Equal(10, codes.Codes.Count);
        Assert.True((await twoFactor.StatusAsync(user)).Enabled);

        Assert.False(await twoFactor.VerifyLoginCodeAsync(user, "123456"));
        Assert.Equal(1, await users.GetAccessFailedCountAsync(user)); // کد نادرست در قفل حساب شمرده می‌شود
        Assert.True(await twoFactor.VerifyLoginCodeAsync(user, Totp(setup.SharedKey)));
        Assert.Equal(0, await users.GetAccessFailedCountAsync(user));

        Assert.True(await twoFactor.VerifyLoginCodeAsync(user, codes.Codes[0]));
        Assert.False(await twoFactor.VerifyLoginCodeAsync(user, codes.Codes[0])); // کد بازیابی یک‌بار مصرف
        Assert.Equal(9, (await twoFactor.StatusAsync(user)).RecoveryCodesLeft);

        await Assert.ThrowsAsync<NovinERP.Application.Abstractions.BusinessException>(() => twoFactor.DisableAsync(user, "wrong"));
        await twoFactor.DisableAsync(user, "Tfa@12345");
        Assert.False((await twoFactor.StatusAsync(user)).Enabled);
    }
}
