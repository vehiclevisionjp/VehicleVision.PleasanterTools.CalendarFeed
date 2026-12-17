using System.Collections.Immutable;
using System.Globalization;
using VehicleVision.PleasanterTools.CalendarFeed.Localization;
using SessionLink = VehicleVision.PleasanterTools.SessionLink;

namespace VehicleVision.PleasanterTools.CalendarFeed.Web.Services;

/// <summary>本アプリに居ない利用者が Pleasanter から来たときの扱い。</summary>
public enum PleasanterLoginUnknownUserPolicy
{
    Reject = 0,
    Register = 1,
}

/// <summary>Pleasanter のログインの設定名。アプリの接頭辞（末尾の下線を含む。例: <c>CALENDARFEED_</c>）から導く。</summary>
public sealed class PleasanterLoginSettingKeys
{
    public PleasanterLoginSettingKeys(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        Prefix = prefix + "PLEASANTERSSO_";
    }

    private string Prefix { get; }
    public string EnabledKey => Prefix + "ENABLED";
    public string AllowedDeptIdsKey => Prefix + "ALLOWEDDEPTIDS";
    public string AllowedGroupIdsKey => Prefix + "ALLOWEDGROUPIDS";
    public string InternalBaseUrlKey => Prefix + "INTERNALBASEURL";
    public string LoginUrlKey => Prefix + "LOGINURL";
    public string LogoutUrlKey => Prefix + "LOGOUTURL";
    public string CookieNamesKey => Prefix + "COOKIENAMES";
    public string UnknownUserKey => Prefix + "UNKNOWNUSER";
    public string RegisterRoleKey => Prefix + "REGISTERROLE";
    public string RevalidateMinutesKey => Prefix + "REVALIDATEMINUTES";
    public string TimeoutSecondsKey => Prefix + "TIMEOUTSECONDS";
    public string ButtonLabelKey => Prefix + "BUTTONLABEL";
}

/// <summary>Pleasanter の cookie で本人を確かめる、本アプリの設定（Issue #28・#296）。</summary>
/// <remarks>
/// <para>
/// <b>設定の読み取り（キー名・既定値・誤りの伝え方）は本アプリが持つ。</b> SessionLink の <c>PleasanterSsoOptions</c> は本人確認の項目だけを持ち、
/// ログイン・ログアウトの URL・再検証の間隔・未登録の利用者の扱い・役割・許可する所属などの管理画面の項目は扱わないため。
/// 誤りは、多言語の文言の鍵つきの <see cref="SettingException"/> で直接伝える。
/// </para>
/// <para>
/// 本人確認に使う SessionLink の設定（<see cref="Client"/>）と、許可する所属の規則（<see cref="AccessRules"/>）は、読み取りのときに組み立てる。
/// </para>
/// </remarks>
public sealed class PleasanterLoginOptions
{
    public const int DefaultRevalidateMinutes = 5;
    public const int MinimumRevalidateMinutes = 1;
    public const int MaximumRevalidateMinutes = 60;
    public const int DefaultTimeoutSeconds = 5;
    public const int MinimumTimeoutSeconds = 1;
    public const int MaximumTimeoutSeconds = 30;

    /// <summary>設定に何を書いても転送しない、本アプリの cookie の接頭辞。</summary>
    public string OwnCookiePrefix { get; init; } = string.Empty;

    public ImmutableArray<int> AllowedDeptIds { get; init; } = [];
    public ImmutableArray<int> AllowedGroupIds { get; init; } = [];
    public bool HasMembershipRestriction => !AllowedDeptIds.IsDefaultOrEmpty || !AllowedGroupIds.IsDefaultOrEmpty;
    public bool Enabled { get; init; }
    public Uri? InternalBaseUrl { get; init; }
    public string LoginUrl { get; init; } = string.Empty;
    public string LogoutUrl { get; init; } = string.Empty;

    /// <summary>転送する cookie の名前（完全一致。ASP.NET Core の分割 <c>C1</c>… を含む）。先頭が SessionLink の <c>CookieName</c>、残りが <c>AdditionalCookieNames</c>。</summary>
    public ImmutableArray<string> CookieNames { get; init; } = [];

    public PleasanterLoginUnknownUserPolicy UnknownUser { get; init; }
    public string RegisterRole { get; init; } = string.Empty;
    public TimeSpan RevalidateInterval { get; init; } = TimeSpan.FromMinutes(DefaultRevalidateMinutes);
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(DefaultTimeoutSeconds);
    public string ButtonLabel { get; init; } = string.Empty;

    /// <summary>SessionLink の本人確認の設定。内部 URL が無いとき（無効のまま未設定）は <c>null</c>。</summary>
    public SessionLink.PleasanterSsoOptions? Client { get; init; }

    /// <summary>許可する組織・グループの規則（SessionLink の許可の一覧）。</summary>
    public SessionLink.LoginAccessRules AccessRules { get; init; } = new();

    /// <summary>生値から読む。無効のときも、数値・列挙・URL・cookie・所属の誤記は拒否する。</summary>
    /// <exception cref="SettingException">設定の誤り。</exception>
    public static PleasanterLoginOptions FromValues(
        Func<string, string?> valueOf, PleasanterLoginSettingKeys keys, string ownCookiePrefix,
        IReadOnlyList<string> registerRoles, string defaultRegisterRole, string defaultCookieNames)
    {
        ArgumentNullException.ThrowIfNull(valueOf);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownCookiePrefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultRegisterRole);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultCookieNames);

        var enabled = ParseBoolean(valueOf(keys.EnabledKey), keys.EnabledKey);
        var internalBaseUrl = Trim(valueOf(keys.InternalBaseUrlKey));
        var loginUrl = Trim(valueOf(keys.LoginUrlKey));
        var logoutUrl = Trim(valueOf(keys.LogoutUrlKey));
        var cookieNames = Trim(valueOf(keys.CookieNamesKey));
        var unknownUser = ParseUnknownUser(valueOf(keys.UnknownUserKey), keys.UnknownUserKey);
        var registerRole = ParseRole(valueOf(keys.RegisterRoleKey), keys.RegisterRoleKey, registerRoles, defaultRegisterRole);
        var revalidateMinutes = ParseInteger(valueOf(keys.RevalidateMinutesKey), keys.RevalidateMinutesKey,
            DefaultRevalidateMinutes, MinimumRevalidateMinutes, MaximumRevalidateMinutes);
        var timeoutSeconds = ParseInteger(valueOf(keys.TimeoutSecondsKey), keys.TimeoutSecondsKey,
            DefaultTimeoutSeconds, MinimumTimeoutSeconds, MaximumTimeoutSeconds);
        var names = ParseCookieNames(cookieNames.Length == 0 ? defaultCookieNames : cookieNames, keys, ownCookiePrefix);

        Uri? internalUri = null;
        if (internalBaseUrl.Length > 0)
        {
            internalUri = ParseBaseUrl(internalBaseUrl, keys.InternalBaseUrlKey);
        }

        if (loginUrl.Length > 0)
        {
            ValidateBrowserUrl(loginUrl, keys.LoginUrlKey);
        }

        if (logoutUrl.Length > 0)
        {
            ValidateBrowserUrl(logoutUrl, keys.LogoutUrlKey);
        }

        if (enabled)
        {
            if (internalUri is null)
            {
                throw Required(keys.EnabledKey, keys.InternalBaseUrlKey);
            }

            if (loginUrl.Length == 0)
            {
                throw Required(keys.EnabledKey, keys.LoginUrlKey);
            }
        }

        var timeout = TimeSpan.FromSeconds(timeoutSeconds);
        var deptIds = ParseAllowedIds(valueOf(keys.AllowedDeptIdsKey), keys.AllowedDeptIdsKey);
        var groupIds = ParseAllowedIds(valueOf(keys.AllowedGroupIdsKey), keys.AllowedGroupIdsKey);
        return new PleasanterLoginOptions
        {
            OwnCookiePrefix = ownCookiePrefix,
            Enabled = enabled,
            AllowedDeptIds = deptIds,
            AllowedGroupIds = groupIds,
            InternalBaseUrl = internalUri,
            LoginUrl = loginUrl,
            LogoutUrl = logoutUrl,
            CookieNames = names,
            UnknownUser = unknownUser,
            RegisterRole = registerRole,
            RevalidateInterval = TimeSpan.FromMinutes(revalidateMinutes),
            Timeout = timeout,
            ButtonLabel = Trim(valueOf(keys.ButtonLabelKey)),
            Client = internalUri is null
                ? null
                : new SessionLink.PleasanterSsoOptions
                {
                    BaseUrl = internalUri,
                    CookieName = names[0],
                    AdditionalCookieNames = [.. names.Skip(1)],
                    // 厳格にする（200 でも JSON でない応答・TenantId の無い応答を拒否する。ログイン画面の HTML を成功と取り違えない）
                    StrictVerification = true,
                    Timeout = timeout,
                    // 内部 URL はサーバ間。設定の読み取りが http も認めているので、http のときだけ許す
                    AllowInternalHttp = internalUri.Scheme == Uri.UriSchemeHttp,
                },
            AccessRules = new SessionLink.LoginAccessRules
            {
                Allow = new SessionLink.LoginAccessRule
                {
                    Depts = [.. deptIds.Select(id => (long)id)],
                    Groups = [.. groupIds.Select(id => (long)id)],
                },
            },
        };
    }

    /// <summary>転送する cookie の名前を読む。本アプリの接頭辞と両方向で重なる指定は拒否。</summary>
    private static ImmutableArray<string> ParseCookieNames(string raw, PleasanterLoginSettingKeys keys, string ownCookiePrefix)
    {
        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (var part in raw.Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!part.All(IsCookieNameCharacter))
            {
                throw new SettingException(ServerMessageKeys.SsoCookieNameInvalidChars, [keys.CookieNamesKey, part]);
            }

            if (part.StartsWith(ownCookiePrefix, StringComparison.OrdinalIgnoreCase)
                || ownCookiePrefix.StartsWith(part, StringComparison.OrdinalIgnoreCase))
            {
                throw new SettingException(ServerMessageKeys.SsoCookieNameOverlapsOwn, [keys.CookieNamesKey, ownCookiePrefix, part]);
            }

            if (!builder.Contains(part, StringComparer.Ordinal))
            {
                builder.Add(part);
            }
        }

        if (builder.Count == 0)
        {
            throw new SettingException(ServerMessageKeys.SsoCookieNamesEmpty, [keys.CookieNamesKey]);
        }

        return builder.ToImmutable();
    }

    // RFC 6265 の cookie-name（token）に使える文字だけを許す。
    private static bool IsCookieNameCharacter(char character) =>
        character is > ' ' and < (char)0x7F
        && "()<>@,;:\\\"/[]?={}".IndexOf(character, StringComparison.Ordinal) < 0;

    private static string Trim(string? value) => value?.Trim() ?? string.Empty;

    private static Uri ParseBaseUrl(string value, string key)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new SettingException(ServerMessageKeys.SsoInternalUrlInvalid, [key, value]);
        }

        return uri.AbsolutePath.EndsWith('/') ? uri : new Uri(uri.GetLeftPart(UriPartial.Path) + "/");
    }

    private static void ValidateBrowserUrl(string value, string key)
    {
        if (value.StartsWith('/'))
        {
            if (value.StartsWith("//", StringComparison.Ordinal)
                || value.StartsWith("/\\", StringComparison.Ordinal)
                || value.Any(char.IsControl))
            {
                throw BrowserUrlInvalid(key, value);
            }

            return;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw BrowserUrlInvalid(key, value);
        }
    }

    private static SettingException BrowserUrlInvalid(string key, string value) =>
        new(ServerMessageKeys.SsoBrowserUrlInvalid, [key, value]);

    private static ImmutableArray<int> ParseAllowedIds(string? raw, string key)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var parts = raw.Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (raw.Length > 1024 || parts.Length is 0 or > 64)
        {
            throw new SettingException(ServerMessageKeys.SsoIdListTooLong, [key]);
        }

        var ids = ImmutableArray.CreateBuilder<int>();
        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                throw new SettingException(ServerMessageKeys.SsoIdListInvalid, [key]);
            }

            if (!ids.Contains(id))
            {
                ids.Add(id);
            }
        }

        return ids.ToImmutable();
    }

    private static bool ParseBoolean(string? value, string key)
    {
        var trimmed = Trim(value);
        if (trimmed.Length == 0)
        {
            return false;
        }

        if (!bool.TryParse(trimmed, out var parsed))
        {
            throw new SettingException(ServerMessageKeys.SettingBooleanValueInvalid, [key, trimmed]);
        }

        return parsed;
    }

    private static int ParseInteger(string? value, string key, int defaultValue, int minimum, int maximum)
    {
        var trimmed = Trim(value);
        if (trimmed.Length == 0)
        {
            return defaultValue;
        }

        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            || parsed < minimum || parsed > maximum)
        {
            throw new SettingException(ServerMessageKeys.SettingIntegerRangeInvalid, [key, minimum, maximum, trimmed]);
        }

        return parsed;
    }

    private static string ParseRole(string? value, string key, IReadOnlyList<string> roles, string defaultRole)
    {
        if (roles.Count == 0 || roles.Any(string.IsNullOrWhiteSpace)
            || !roles.Contains(defaultRole, StringComparer.Ordinal))
        {
            throw new ArgumentException("役割の一覧と、その一覧に含まれる既定の役割を指定してください。", nameof(roles));
        }

        var trimmed = Trim(value);
        return trimmed.Length == 0
            ? defaultRole
            : roles.FirstOrDefault(role => string.Equals(role, trimmed, StringComparison.OrdinalIgnoreCase))
                ?? throw UnknownValue(key, trimmed, string.Join(" / ", roles));
    }

    private static PleasanterLoginUnknownUserPolicy ParseUnknownUser(string? value, string key)
    {
        var trimmed = Trim(value);
        if (trimmed.Length == 0)
        {
            return PleasanterLoginUnknownUserPolicy.Reject;
        }

        // 数値は受け付けない（Enum.TryParse は "1" も読むため）
        if (!Enum.TryParse<PleasanterLoginUnknownUserPolicy>(trimmed, ignoreCase: true, out var parsed)
            || !Enum.IsDefined(parsed)
            || int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            throw UnknownValue(key, trimmed, string.Join(" / ", Enum.GetNames<PleasanterLoginUnknownUserPolicy>()));
        }

        return parsed;
    }

    private static SettingException UnknownValue(string key, string value, string names) =>
        new(ServerMessageKeys.SettingUnknownValue, [key, value, names]);

    private static SettingException Required(string enabledKey, string key) =>
        new(ServerMessageKeys.SettingRequiredWhenEnabled, [enabledKey, key]);
}
