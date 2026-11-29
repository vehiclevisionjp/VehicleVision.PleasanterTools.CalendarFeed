using System.Security.Cryptography;
using VehicleVision.PleasanterTools.CalendarFeed.Feeds;
using VehicleVision.PleasanterTools.CalendarFeed.Security;

namespace VehicleVision.PleasanterTools.CalendarFeed.Core.Tests;

/// <summary>
/// 秘密の暗号化（Core.Security へ置き換えた <see cref="CoreSecretProtector"/>。Issue #262）。
/// 既存のデータは、置き換え前の自前の実装が書いた <c>v1:</c> の固定ベクトルで確かめる。
/// </summary>
public sealed class SecretProtectorTests
{
    private static readonly string Key = CoreSecretProtector.GenerateKey();

    /// <summary>
    /// 置き換え前（21d1153 の自前の SecretProtector）で作った暗号文。鍵は 0x00〜0x1F の 32 バイト。
    /// **これが読めなくなったら、既存の行が読めなくなる。**
    /// </summary>
    private const string VectorKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    public static TheoryData<string, string, string> LegacyVectors => new()
    {
        {
            "calendarfeed:apikey:00000000-0000-0000-0000-000000000001",
            "pleasanter-api-key-0123456789abcdef",
            "v1:R6lGRSzbIpX7blqu9WH0eGiPUng5kkCrvhwhdz4w8yqVb07LRqNRJhx85Pr+ZO2nx8vjhbADK9pg4RKJzQiM"
        },
        {
            "calendarfeed:setting:Smtp.Password",
            "p@ss/word+日本語",
            "v1:YI57DHkeRjBUh0qoFlxJTmdSPTUagubnzwU6NZV16HckoEsP2SelECltlPVEYuk="
        },
        {
            "calendarfeed:mail",
            "{\"to\":\"user@example.com\",\"subject\":\"件名\"}",
            "v1:B0hWmX4HLbUGRCGljStCTjBufpEe8OUhnBcmWSCdEbaRl1iukuNCpPhwZBxlUa4vMciYTT2/MvAnaUEoEHpkA9aapQ64WUUA"
        },
        {
            "calendarfeed:saml-relay",
            "request-1\n/admin/feeds",
            "v1:KgfL0BJs5iU3OXc8apKAIEXqT96ILyo8yHOPueeVCpoRxLWMLa3lL0838V84sCksytU="
        },
    };

    [Theory]
    [MemberData(nameof(LegacyVectors))]
    public void 置き換え前に書いた_v1_の暗号文を_そのまま読める(string context, string plain, string legacy) =>
        Assert.Equal(plain, new CoreSecretProtector(VectorKey).Unprotect(legacy, context));

    [Theory]
    [MemberData(nameof(LegacyVectors))]
    public void 旧の_v1_の暗号文は_別の文脈では読めない(string context, string plain, string legacy)
    {
        _ = plain;

        Assert.ThrowsAny<CryptographicException>(
            () => new CoreSecretProtector(VectorKey).Unprotect(legacy, context + "-other"));
    }

    [Theory]
    [InlineData("6ce6c0fd2f4aea3c093c3ebdd7d4ea3250a132b4867d68e7d1abe35c2499664a")]
    [InlineData("日本語🗓️のキー")]
    [InlineData("")]
    public void 暗号化して復号すると元に戻る_書くのは_v2(string plain)
    {
        var protector = new CoreSecretProtector(Key);

        var cipher = protector.Protect(plain, "ctx");

        // 新しい書き込みは v2$。旧の版は v1: しか読めないので、書き直した行は移行前の版では読めない（一方向）
        Assert.StartsWith("v2$", cipher, StringComparison.Ordinal);
        Assert.DoesNotContain(plain.Length > 4 ? plain : "\u0000", cipher, StringComparison.Ordinal);
        Assert.Equal(plain, protector.Unprotect(cipher, "ctx"));
    }

    [Fact]
    public void 同じ平文でも毎回違う暗号文になる()
    {
        var protector = new CoreSecretProtector(Key);

        Assert.NotEqual(protector.Protect("secret", "ctx"), protector.Protect("secret", "ctx"));
    }

    [Fact]
    public void 別の文脈では復号できない_別のフィードへの差し替えを防ぐ()
    {
        var protector = new CoreSecretProtector(Key);
        var cipher = protector.Protect("secret", "calendarfeed:apikey:feed-A");

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(cipher, "calendarfeed:apikey:feed-B"));
    }

    [Fact]
    public void 別の鍵では復号できない()
    {
        var cipher = new CoreSecretProtector(Key).Protect("secret", "ctx");

        Assert.ThrowsAny<CryptographicException>(
            () => new CoreSecretProtector(CoreSecretProtector.GenerateKey()).Unprotect(cipher, "ctx"));
    }

    [Fact]
    public void 改ざんを検知する()
    {
        var protector = new CoreSecretProtector(Key);
        var cipher = protector.Protect("secret", "ctx");
        var parts = cipher.Split('$');
        var body = Convert.FromBase64String(parts[3]);
        if (body.Length == 0)
        {
            body = [0];
        }
        else
        {
            body[^1] ^= 0x01;
        }

        var tampered = string.Join('$', parts[0], parts[1], parts[2], Convert.ToBase64String(body));

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(tampered, "ctx"));
    }

    [Theory]
    [InlineData("v3:AAAA")]
    [InlineData("v1:!!!not-base64!!!")]
    [InlineData("v1:AAAA")]
    [InlineData("v2$AAAA")]
    [InlineData("plain-text")]
    public void 壊れた暗号文は_Core_の_null_を_暗号の例外へ直す(string broken)
    {
        var protector = new CoreSecretProtector(Key);

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(broken, "ctx"));
    }

    [Fact]
    public void 空の暗号文と空の文脈は_引数の例外_従来どおり()
    {
        var protector = new CoreSecretProtector(Key);

        Assert.Throws<ArgumentException>(() => protector.Unprotect("", "ctx"));
        Assert.Throws<ArgumentException>(() => protector.Unprotect("v1:AAAA", ""));
        Assert.Throws<ArgumentException>(() => protector.Protect("x", ""));
    }

    [Theory]
    [InlineData("not base64 !!")]
    [InlineData("AAAA")]
    [InlineData("")]
    public void 鍵の書式と長さを検証する_設定名を挙げる(string key)
    {
        var ex = Assert.ThrowsAny<ArgumentException>(() => new CoreSecretProtector(key));

        if (key.Length > 0)
        {
            Assert.Contains("CALENDARFEED_SECRET_KEY", ex.Message);
        }
    }

    [Fact]
    public void 作った鍵は32バイトで毎回違う()
    {
        var a = CoreSecretProtector.GenerateKey();
        var b = CoreSecretProtector.GenerateKey();

        Assert.Equal(32, Convert.FromBase64String(a).Length);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void 鍵が未設定なら使おうとしたときに設定名を挙げて止まる()
    {
        ISecretProtector protector = new UnconfiguredSecretProtector();

        Assert.False(protector.IsConfigured);
        var ex = Assert.Throws<InvalidOperationException>(() => protector.Protect("x", "ctx"));
        Assert.Contains("CALENDARFEED_SECRET_KEY", ex.Message);
        Assert.Throws<InvalidOperationException>(() => protector.Unprotect("v1:AAAA", "ctx"));
    }
}

public sealed class FeedLanguagesTests
{
    [Theory]
    [InlineData("en-US", "en")]
    [InlineData("JA", "ja")]
    [InlineData("zh_CN", "zh")]
    [InlineData(" de ", "de")]
    [InlineData(null, "ja")]
    [InlineData("", "ja")]
    [InlineData("fr", "ja")]
    public void 言語を正規化し対応外は既定へ落とす(string? input, string expected) =>
        Assert.Equal(expected, FeedLanguages.Normalize(input));

    [Fact]
    public void 全言語に仮の件名がある()
    {
        Assert.Equal(7, FeedLanguages.Supported.Count);
        foreach (var language in FeedLanguages.Supported)
        {
            Assert.False(string.IsNullOrWhiteSpace(FeedLanguages.Untitled(language)));
        }

        Assert.Equal("(無題)", FeedLanguages.Untitled("ja"));
        Assert.Equal("(Untitled)", FeedLanguages.Untitled("en"));
    }
}
