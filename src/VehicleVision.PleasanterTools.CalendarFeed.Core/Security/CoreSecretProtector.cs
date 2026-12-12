using System.Security.Cryptography;
using CoreProtector = VehicleVision.PleasanterTools.Core.Security.SecretProtector;

namespace VehicleVision.PleasanterTools.CalendarFeed.Security;

/// <summary>Core.Security の <c>SecretProtector</c>（AES-256-GCM）を、本アプリの <see cref="ISecretProtector"/> に合わせる。</summary>
/// <remarks>
/// <para>
/// **Data Protection の鍵束を使わない。** 運用者が持つ 1 本の鍵を設定（<c>CALENDARFEED_SECRET_KEY</c>）から受け取る。
/// App Service では鍵の保存先が既定で一時領域になり、再起動で鍵を失うと保管した API キーが全部使えなくなるため。
/// **鍵を失うと復号できない。** その場合は API キーを登録し直す。
/// </para>
/// <para>
/// **暗号文は <c>context</c> に束縛する**（GCM の追加認証データ。<see cref="SecretContexts"/>）。別のフィードの行へ暗号文を
/// 差し替えても復号できない。
/// </para>
/// <para>
/// **書き込みは <c>v2$</c> の書式。旧の <c>v1:</c>（自前の実装が書いた形）は、そのまま読める。**
/// 書き直した行は、移行前の版では読めない。
/// </para>
/// <para>
/// Core.Security は復号の失敗を例外ではなく <c>null</c> で返す。本アプリの呼び出し側（<c>FeedStore</c>・
/// <c>AppSettingsProvider</c>・<c>AdminSamlEndpoints</c>・<c>MailPayloadProtector</c> など）は従来どおり
/// <see cref="CryptographicException"/> を捕まえるので、ここで <see cref="CryptographicException"/> へ直す。
/// </para>
/// </remarks>
public sealed class CoreSecretProtector : ISecretProtector
{
    private readonly CoreProtector _inner;

    /// <param name="base64Key">256 ビットの鍵を Base64 にしたもの。</param>
    /// <exception cref="ArgumentException">Base64 でない、または 32 バイトでない。設定名を添えて伝える。</exception>
    public CoreSecretProtector(string base64Key)
    {
        try
        {
            _inner = new CoreProtector(base64Key);
        }
        catch (ArgumentException exception) when (exception.ParamName == nameof(base64Key))
        {
            // Core の文面に設定名は無い。運用者が直す場所を挙げる（実際の長さなどは内側の例外にある）
            throw new ArgumentException(
                $"秘密の鍵は Base64 で、32 バイト（256 ビット）で与えてください（{UnconfiguredSecretProtector.SettingName}）",
                nameof(base64Key), exception);
        }
    }

    public bool IsConfigured => true;

    /// <summary>新しい鍵を作る（Base64）。設定の <c>CALENDARFEED_SECRET_KEY</c> へ書く。</summary>
    public static string GenerateKey() => CoreProtector.GenerateKey();

    public string Protect(string plainText, string context) => _inner.Protect(plainText, context);

    public string Unprotect(string protectedText, string context)
    {
        ArgumentException.ThrowIfNullOrEmpty(protectedText);
        ArgumentException.ThrowIfNullOrEmpty(context);

        return _inner.Unprotect(protectedText, context)
            ?? throw new CryptographicException("暗号文を復号できません（書式の誤り・改ざん・別の文脈・別の鍵）。");
    }
}
