using VehicleVision.PleasanterTools.CalendarFeed.Security;

namespace VehicleVision.PleasanterTools.CalendarFeed.Core.Tests;

/// <summary>
/// 暗号化の文脈の値を固定する。文脈は暗号文へ束縛されるので、変えると既存のデータが読めなくなる（Issue #262）。
/// </summary>
public sealed class SecretContextsTests
{
    [Fact]
    public void 文脈の値は変えない()
    {
        Assert.Equal("calendarfeed:apikey:", SecretContexts.FeedApiKeyPrefix);
        Assert.Equal("calendarfeed:setting:", SecretContexts.AppSettingPrefix);
        Assert.Equal("calendarfeed:mail", SecretContexts.MailPayload);
        Assert.Equal("calendarfeed:saml-relay", SecretContexts.SamlRelay);
    }

    [Fact]
    public void フィードと設定ごとの文脈は_接頭辞に_ID_とキーを足した形()
    {
        var id = Guid.Parse("00000000-0000-0000-0000-000000000001");

        Assert.Equal("calendarfeed:apikey:00000000-0000-0000-0000-000000000001", SecretContexts.FeedApiKey(id));
        Assert.Equal("calendarfeed:setting:Smtp.Password", SecretContexts.AppSetting("Smtp.Password"));
    }
}
