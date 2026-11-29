namespace VehicleVision.PleasanterTools.CalendarFeed.Security;

/// <summary>
/// DB や Cookie へ置く秘密を暗号化するときの文脈（AES-GCM の追加認証データ）。用途ごとに固定する。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **ここの値は変えない。** 文脈は暗号文へ束縛されるので、変えると、それまでに書いた値が復号できなくなる
/// （フィードの API キー・設定の秘密・送信待ちメール・SAML の中継の値）。
/// 値を固定する試験（<c>SecretContextsTests</c>）がある。
/// </para>
/// <para>
/// 管理者の TOTP の共有鍵（<c>calendarfeed:totp:{管理者 ID}</c>）は、Core.Data が文脈を組む。ここには置かない。
/// </para>
/// </remarks>
public static class SecretContexts
{
    /// <summary>フィードの API キーの接頭辞。フィード ID を足して使う。</summary>
    public const string FeedApiKeyPrefix = "calendarfeed:apikey:";

    /// <summary>管理画面で保存する設定の秘密（SMTP パスワードなど）の接頭辞。設定のキーを足して使う。</summary>
    public const string AppSettingPrefix = "calendarfeed:setting:";

    /// <summary>送信待ちのメール（<c>OutgoingMail</c> の JSON）。</summary>
    public const string MailPayload = "calendarfeed:mail";

    /// <summary>SAML のログインの中継（要求 ID と戻り先）。</summary>
    public const string SamlRelay = "calendarfeed:saml-relay";

    /// <summary>フィードごとの API キーの文脈。</summary>
    public static string FeedApiKey(Guid feedId) => $"{FeedApiKeyPrefix}{feedId:D}";

    /// <summary>設定のキーごとの文脈。</summary>
    public static string AppSetting(string key) => AppSettingPrefix + key;
}
