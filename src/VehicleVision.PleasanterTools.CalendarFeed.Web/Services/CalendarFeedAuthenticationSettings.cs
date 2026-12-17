using VehicleVision.PleasanterTools.CalendarFeed.Admin;
using VehicleVision.PleasanterTools.CalendarFeed.Localization;
using VehicleVision.PleasanterTools.Core.Web;

namespace VehicleVision.PleasanterTools.CalendarFeed.Web.Services;

/// <summary>認証の設定の読み取り。SAML は Core の設定へ本アプリの値を渡して誤りを多言語例外へ戻し、Pleasanter のログインは本アプリが読む（Issue #296）。</summary>
public static class CalendarFeedAuthenticationSettings
{
    public const string Prefix = "CALENDARFEED_";
    public const string OwnCookiePrefix = "calendarfeed_";
    public static PleasanterLoginSettingKeys SsoKeys { get; } = new(Prefix);
    public static SamlSettingKeys SamlKeys { get; } = new(Prefix);

    /// <summary>
    /// 転送する cookie の名前の既定。**Pleasanter の認証 cookie だけ**（SessionLink の既定と同じ。Issue #285）。
    /// <c>Pleasanter_SessionGuid</c> は含めない。<c>Pleasanter_SessionGuid</c> を送ると、
    /// Pleasanter の <c>TokenCheck</c> が有効なときに API が通らなくなる（SessionLink の利用マニュアル 5 章）。
    /// </summary>
    public const string DefaultPleasanterSsoCookieNames = ".AspNetCore.Cookies";

    public static PleasanterLoginOptions ReadSso(Func<string, string?> valueOf)
    {
        ArgumentNullException.ThrowIfNull(valueOf);
        return PleasanterLoginOptions.FromValues(
            valueOf, SsoKeys, OwnCookiePrefix, AdminRoles.All, AdminRoles.Editor, DefaultPleasanterSsoCookieNames);
    }

    public static SamlOptions ReadSaml(Func<string, string?> valueOf)
    {
        try
        {
            return SamlOptions.FromValues(valueOf, SamlKeys, AdminRoles.All, AdminRoles.Editor);
        }
        catch (AuthenticationSettingException exception)
        {
            throw Translate(exception);
        }
    }

    private static SettingException Translate(AuthenticationSettingException exception)
    {
        var key = exception.Error switch
        {
            AuthenticationSettingError.RequiredWhenEnabled => ServerMessageKeys.SettingRequiredWhenEnabled,
            AuthenticationSettingError.BooleanValueInvalid => ServerMessageKeys.SettingBooleanValueInvalid,
            AuthenticationSettingError.IntegerRangeInvalid => ServerMessageKeys.SettingIntegerRangeInvalid,
            AuthenticationSettingError.UnknownValue => ServerMessageKeys.SettingUnknownValue,
            AuthenticationSettingError.AbsoluteUrlInvalid => ServerMessageKeys.SettingAbsoluteUrlInvalid,
            AuthenticationSettingError.CertificateRequired => ServerMessageKeys.SamlCertificateRequired,
            AuthenticationSettingError.LoginIdClaimRequired => ServerMessageKeys.SamlLoginIdClaimRequired,
            AuthenticationSettingError.CertificatePemIncomplete => ServerMessageKeys.SamlCertificatePemIncomplete,
            AuthenticationSettingError.CertificatePemUnreadable => ServerMessageKeys.SamlCertificatePemUnreadable,
            AuthenticationSettingError.CertificateNotFound => ServerMessageKeys.SamlCertificateNotFound,
            AuthenticationSettingError.CertificateUnreadable => ServerMessageKeys.SamlCertificateUnreadable,
            _ => throw new ArgumentOutOfRangeException(nameof(exception), exception.Error, "未対応の認証設定エラーです。"),
        };
        return new SettingException(key, [.. exception.Arguments], exception.InnerException);
    }
}
