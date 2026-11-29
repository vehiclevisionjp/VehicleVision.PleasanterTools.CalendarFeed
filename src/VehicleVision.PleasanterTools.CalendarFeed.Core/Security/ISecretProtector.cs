using System.Security.Cryptography;

namespace VehicleVision.PleasanterTools.CalendarFeed.Security;

/// <summary>DB に置く秘密の暗号化と復号。</summary>
public interface ISecretProtector
{
    /// <summary>鍵が設定されているか。</summary>
    bool IsConfigured { get; }

    /// <summary>暗号化する。<paramref name="context"/> は暗号文を持ち主に束縛する（復号時に同じ値が要る）。</summary>
    string Protect(string plainText, string context);

    /// <summary>復号する。改ざん・別の <paramref name="context"/>・別の鍵なら <see cref="CryptographicException"/>。</summary>
    string Unprotect(string protectedText, string context);
}

/// <summary>鍵が未設定のときの実装。**使おうとしたときに、設定名を挙げて止まる。**</summary>
public sealed class UnconfiguredSecretProtector : ISecretProtector
{
    public const string SettingName = "CALENDARFEED_SECRET_KEY";

    public bool IsConfigured => false;

    public string Protect(string plainText, string context) => throw Missing();

    public string Unprotect(string protectedText, string context) => throw Missing();

    private static InvalidOperationException Missing() => new(
        $"秘密の鍵（{SettingName}）が設定されていません。API キーを保管・使用できません。"
        + "`--generate-secret-key` で鍵を作れます。");
}
