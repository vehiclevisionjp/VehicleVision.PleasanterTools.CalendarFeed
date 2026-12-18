using VehicleVision.PleasanterTools.CalendarFeed.Localization;
using SessionLink = VehicleVision.PleasanterTools.SessionLink;

namespace VehicleVision.PleasanterTools.CalendarFeed.Web.Services;

/// <summary>Pleasanter のログインの設定の一式（Issue #296）。</summary>
/// <param name="Admin">管理画面で決める項目（SessionLink の <c>PleasanterSsoAdminSettings</c> が読む）。</param>
/// <param name="Client">本人確認の設定（SessionLink の <c>PleasanterSsoOptions</c>）。内部 URL が未設定のときは <c>null</c>。</param>
public sealed record PleasanterSsoConfiguration(
    SessionLink.PleasanterSsoAdminSettings Admin,
    SessionLink.PleasanterSsoOptions? Client)
{
    /// <summary>内部 URL が空のとき、形の検査だけを通すための仮の値（<see cref="Client"/> は <c>null</c> にする）。</summary>
    private const string PlaceholderBaseUrl = "https://placeholder.invalid/";

    /// <summary>本人確認の時間切れの秒の既定。設定が空のときの値（SessionLink の既定は 10 秒）。</summary>
    private const int DefaultTimeoutSeconds = 5;

    /// <summary>
    /// 設定の値から読む。<b>読み取りと検証は SessionLink が行う</b>（管理画面の項目は <c>PleasanterSsoAdminSettings.FromValues</c>、
    /// 本人確認の項目は <c>PleasanterSsoOptions.FromValues</c>）。ここでは、本アプリの設定の形に合わせる値の補いと、
    /// 誤りを多言語の文言の鍵つきの <see cref="SettingException"/> へ写すことだけを行う。無効のときも、誤記は拒否する。
    /// </summary>
    /// <exception cref="SettingException">設定の誤り。</exception>
    public static PleasanterSsoConfiguration FromValues(
        Func<string, string?> valueOf, string prefix, string ownCookiePrefix,
        IReadOnlyList<string> registerRoles, string defaultRegisterRole)
    {
        ArgumentNullException.ThrowIfNull(valueOf);
        var keys = new SessionLink.PleasanterSsoOptionKeys(prefix);
        try
        {
            var admin = SessionLink.PleasanterSsoAdminSettings.FromValues(valueOf, prefix, registerRoles, defaultRegisterRole);
            var hasBaseUrl = !string.IsNullOrWhiteSpace(valueOf(keys.InternalBaseUrlKey));

            // 本アプリの設定の形に合わせる補い。
            // - 内部 URL が空なら、仮の値で他の項目の検査だけ通す
            // - 内部の http は従来どおり許す（本アプリの設定に ALLOWINTERNALHTTP は無い）
            // - 本人確認は常に厳格にする
            // - 時間切れの既定は 5 秒（本アプリの設定の既定）
            string? Value(string key) =>
                key == keys.InternalBaseUrlKey && !hasBaseUrl ? PlaceholderBaseUrl
                : key == keys.AllowInternalHttpKey ? "true"
                : key == keys.StrictVerificationKey ? "true"
                : key == keys.TimeoutSecondsKey && string.IsNullOrWhiteSpace(valueOf(key)) ? DefaultTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : valueOf(key);

            var client = SessionLink.PleasanterSsoOptions.FromValues(Value, prefix, ownCookiePrefix);
            return new PleasanterSsoConfiguration(admin, hasBaseUrl ? client : null);
        }
        catch (SessionLink.PleasanterSsoSettingException exception)
        {
            throw Translate(exception, keys, valueOf, ownCookiePrefix, registerRoles);
        }
    }

    private static SettingException Translate(
        SessionLink.PleasanterSsoSettingException exception, SessionLink.PleasanterSsoOptionKeys keys,
        Func<string, string?> valueOf, string ownCookiePrefix, IReadOnlyList<string> registerRoles)
    {
        var key = exception.Key;
        var value = valueOf(key)?.Trim() ?? string.Empty;
        return exception.Error switch
        {
            SessionLink.PleasanterSsoSettingError.Required or SessionLink.PleasanterSsoSettingError.RequiredWhenEnabled =>
                new(ServerMessageKeys.SettingRequiredWhenEnabled, [keys.EnabledKey, key]),
            SessionLink.PleasanterSsoSettingError.UrlInvalid or SessionLink.PleasanterSsoSettingError.HttpNotAllowed =>
                new(ServerMessageKeys.SsoInternalUrlInvalid, [key, value]),
            SessionLink.PleasanterSsoSettingError.BooleanInvalid =>
                new(ServerMessageKeys.SettingBooleanValueInvalid, [key, value]),
            SessionLink.PleasanterSsoSettingError.IntegerRangeInvalid =>
                new(ServerMessageKeys.SettingIntegerRangeInvalid, [key, .. RangeOf(key, keys), value]),
            SessionLink.PleasanterSsoSettingError.CookieNameInvalid =>
                new(ServerMessageKeys.SsoCookieNameInvalidChars, [key, CookieNamesOf(value).FirstOrDefault(part => !part.All(IsCookieNameCharacter)) ?? value]),
            SessionLink.PleasanterSsoSettingError.CookieNameOverlapsOwn =>
                new(ServerMessageKeys.SsoCookieNameOverlapsOwn, [key, ownCookiePrefix,
                    CookieNamesOf(value).FirstOrDefault(part => Overlaps(part, ownCookiePrefix)) ?? value]),
            SessionLink.PleasanterSsoSettingError.CookieNamesEmpty =>
                new(ServerMessageKeys.SsoCookieNamesEmpty, [key]),
            SessionLink.PleasanterSsoSettingError.UnknownValue =>
                new(ServerMessageKeys.SettingUnknownValue, [key, value, key == keys.UnknownUserKey
                    ? string.Join(" / ", Enum.GetNames<SessionLink.PleasanterSsoUnknownUserPolicy>())
                    : string.Join(" / ", registerRoles)]),
            SessionLink.PleasanterSsoSettingError.BrowserUrlInvalid =>
                new(ServerMessageKeys.SsoBrowserUrlInvalid, [key, value]),
            SessionLink.PleasanterSsoSettingError.IdListTooLong =>
                new(ServerMessageKeys.SsoIdListTooLong, [key]),
            SessionLink.PleasanterSsoSettingError.IdListInvalid =>
                new(ServerMessageKeys.SsoIdListInvalid, [key]),
            _ => throw new ArgumentOutOfRangeException(nameof(exception), exception.Error, "未対応の設定エラーです。"),
        };
    }

    /// <summary>整数の設定の範囲（下限・上限）。メッセージに入れる。</summary>
    private static object[] RangeOf(string key, SessionLink.PleasanterSsoOptionKeys keys) =>
        key == keys.RevalidateMinutesKey
            ? [SessionLink.PleasanterSsoAdminSettings.MinimumRevalidateMinutes, SessionLink.PleasanterSsoAdminSettings.MaximumRevalidateMinutes]
            : key == keys.TimeoutSecondsKey
                ? [SessionLink.PleasanterSsoOptions.MinimumTimeoutSeconds, SessionLink.PleasanterSsoOptions.MaximumTimeoutSeconds]
                : key == keys.MaxCookieValueLengthKey
                    ? [1, SessionLink.PleasanterSsoOptions.MaximumCookieValueLength]
                    : [0, 128];

    private static string[] CookieNamesOf(string raw) =>
        raw.Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool Overlaps(string part, string ownCookiePrefix) =>
        part.StartsWith(ownCookiePrefix, StringComparison.OrdinalIgnoreCase)
        || ownCookiePrefix.StartsWith(part, StringComparison.OrdinalIgnoreCase);

    // RFC 6265 の cookie-name（token）に使える文字だけを許す（SessionLink と同じ規則）。
    private static bool IsCookieNameCharacter(char character) =>
        character is > ' ' and < (char)0x7F
        && "()<>@,;:\\\"/[]?={}".IndexOf(character, StringComparison.Ordinal) < 0;
}
