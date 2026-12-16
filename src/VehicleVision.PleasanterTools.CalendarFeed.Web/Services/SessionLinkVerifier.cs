using Microsoft.Extensions.Primitives;
using VehicleVision.PleasanterTools.Core.Web;
using SessionLink = VehicleVision.PleasanterTools.SessionLink;

namespace VehicleVision.PleasanterTools.CalendarFeed.Web.Services;

/// <summary>Pleasanter のログインの本人確認と所属の確認を、共有部品 SessionLink で行う（Issue #285）。</summary>
/// <remarks>
/// <para>
/// <b>cookie の選別・本人確認（<c>POST /api/users/get</c> を <c>Own</c> で絞る）・所属の取得と判定は SessionLink に任せる。</b>
/// 本アプリが持つのは、設定（<see cref="PleasanterSsoOptions"/>）から SessionLink の設定への写しと、結果を入口・再検証が使う形
/// （Core.Web の <see cref="PleasanterSessionResult"/>）へ写すことだけ。
/// </para>
/// <para>
/// 転送する cookie は、設定の名前の<b>完全一致</b>（と ASP.NET Core の分割 <c>C1</c>…）。1 つ目を <c>CookieName</c>、残りを
/// <c>AdditionalCookieNames</c> に渡す。本アプリの cookie（<c>calendarfeed_</c>）に重なる名前は、設定の読み取りが拒否する。
/// </para>
/// <para>
/// 所属は、本人の cookie で Pleasanter に聞く（<c>api/groups/get</c>。直接・組織経由・入れ子の所属は Pleasanter が展開済み）。
/// 許可する組織・グループは、SessionLink の許可の一覧（<see cref="SessionLink.LoginAccessEvaluator"/>）で判定する。
/// </para>
/// <para>
/// ⚠️ <b>利用者の API 利用が禁止されている（403）ときの代わりの経路は、SessionLink に無い。</b>
/// その場合だけ、Core.Web の検証器（<paramref name="apiKeyFallback"/>。本アプリの API キーで本人を引き直す）へ委ねる。
/// 渡す cookie は、SessionLink が選んだものだけ。SessionLink 側に経路ができたら、ここを外す。
/// </para>
/// <para>
/// <b>SessionLink の client は要求ごとに作る。</b> 設定（内部 URL・cookie の名前・待ち時間）は管理画面から再起動なしで変わるため。
/// ハンドラーは <see cref="IHttpMessageHandlerFactory"/> のもの（cookie を覚えない・転送を追わない。Core.Web が登録する）を使い回し、
/// SessionLink が client と一緒に破棄しないように包んで渡す。
/// </para>
/// </remarks>
/// <param name="handlers">ハンドラーの工場。名前は <see cref="PleasanterSessionVerifier.HttpClientName"/>。</param>
/// <param name="apiKeyFallback">403 のときだけ使う Core.Web の検証器。</param>
/// <param name="logger">ログの出し先。</param>
public sealed class SessionLinkVerifier(
    IHttpMessageHandlerFactory handlers,
    IPleasanterSessionVerifier apiKeyFallback,
    ILogger<SessionLinkVerifier> logger)
{
    /// <summary>要求の cookie で、Pleasanter に本人を聞く。許可する所属の指定があれば、所属も確かめる。</summary>
    /// <param name="cookieHeaders">ブラウザから届いた <c>Cookie</c> ヘッダの生値。</param>
    /// <param name="options">本アプリの Pleasanter のログインの設定。</param>
    /// <param name="cancellationToken">要求の取り消し。</param>
    public async Task<PleasanterSessionResult> VerifyAsync(
        StringValues cookieHeaders,
        PleasanterSsoOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!options.Enabled || options.InternalBaseUrl is not { } baseUrl || options.CookieNamePrefixes.IsDefaultOrEmpty)
        {
            return PleasanterSessionResult.Error("disabled");
        }

        using var client = new SessionLink.PleasanterSsoClient(
            new SessionLink.PleasanterSsoOptions
            {
                BaseUrl = baseUrl,
                CookieName = options.CookieNamePrefixes[0],
                AdditionalCookieNames = [.. options.CookieNamePrefixes.Skip(1)],
                StrictVerification = true,
                Timeout = options.Timeout,
                // 内部 URL はサーバ間。Core.Web の設定の読み取りが http も認めているので、http のときだけ許す
                AllowInternalHttp = baseUrl.Scheme == Uri.UriSchemeHttp,
            },
            new PooledHandler(handlers.CreateHandler(PleasanterSessionVerifier.HttpClientName)));

        string[] headers = [.. cookieHeaders.OfType<string>()];
        if (client.GetForwardingCookie(headers) is not { } forwarding)
        {
            // **送るものが無ければ聞くまでもない。** 名前の違う cookie・値の不正な cookie・長すぎる cookie も、ここで落ちる
            return PleasanterSessionResult.Unauthenticated("no-cookie");
        }

        var session = await client.VerifyAsync(headers, cancellationToken: cancellationToken).ConfigureAwait(false);
        switch (session.Status)
        {
            case SessionLink.SessionCheck.NotLoggedIn:
                // 0.6.0 から FailureReason に Unauthorized（401）などが付くが、判定は Status だけで行い、印も変えない
                logger.LogInformation("Pleasanter は未ログインと答えました。");
                return PleasanterSessionResult.Unauthenticated("not-logged-in");

            case SessionLink.SessionCheck.ApiUnavailable:
                logger.LogInformation("Pleasanter が利用者の API 利用を許していないため、本アプリの API キーで本人を引き直します。");
                return await apiKeyFallback.VerifyAsync(new StringValues(forwarding), options, cancellationToken).ConfigureAwait(false);

            case SessionLink.SessionCheck.Verified when session.TenantId is { } tenantId:
                break;

            default:
                var reason = ReasonOf(session.FailureReason);
                logger.LogWarning("Pleasanter の本人確認が成り立ちませんでした（{Reason}）。", reason);
                return PleasanterSessionResult.Error(reason);
        }

        var identity = new PleasanterIdentity(
            session.TenantId.Value, session.UserId, session.LoginId.Trim(), session.DisplayName, session.DeptId);
        if (!options.HasMembershipRestriction)
        {
            LogAuthenticated(identity);
            return new PleasanterSessionResult(PleasanterSessionStatus.Authenticated, identity);
        }

        var rules = new SessionLink.LoginAccessRules
        {
            Allow = new SessionLink.LoginAccessRule
            {
                Depts = [.. options.AllowedDeptIds.Select(id => (long)id)],
                Groups = [.. options.AllowedGroupIds.Select(id => (long)id)],
            },
        };
        var membership = await client.GetMembershipAsync(
            headers,
            identity.TenantId,
            session,
            rules.NeedsGroups
                ? SessionLink.MembershipScope.DepartmentId | SessionLink.MembershipScope.Groups
                : SessionLink.MembershipScope.DepartmentId,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        switch (membership.Status)
        {
            case SessionLink.MembershipCheck.Found when membership.Membership is { } found:
                var decision = SessionLink.LoginAccessEvaluator.Evaluate(rules, identity.TenantId, identity.UserId, found);
                if (!decision.Allowed)
                {
                    logger.LogInformation("Pleasanter SSO の許可した所属に該当しないため拒否しました（{Reason}）。", decision.Reason);
                    return new PleasanterSessionResult(PleasanterSessionStatus.NotAllowed, Reason: "membership-not-allowed");
                }

                LogAuthenticated(identity);
                return new PleasanterSessionResult(PleasanterSessionStatus.Authenticated, identity);

            case SessionLink.MembershipCheck.NotLoggedIn:
                return PleasanterSessionResult.Unauthenticated("membership-not-logged-in");

            case SessionLink.MembershipCheck.ApiUnavailable:
                logger.LogWarning("Pleasanter が所属の問い合わせを許していないため、所属を確かめられませんでした。");
                return PleasanterSessionResult.Error("membership-api-unavailable");

            default:
                logger.LogWarning("Pleasanter から所属を取得できませんでした。");
                return PleasanterSessionResult.Error("membership-failed");
        }
    }

    /// <summary>SessionLink の失敗の理由を、監査ログに残す短い理由（英小文字とハイフン）へ写す。<b>画面へは出さない。</b></summary>
    /// <remarks>
    /// SessionLink 0.6.0 から、未ログイン（<c>SessionCheck.NotLoggedIn</c>）にも理由（<c>NoCookie</c>・<c>Unauthorized</c>）が付く。
    /// 本アプリは未ログインを <c>Status</c> で判定するので、ここへは来ない。来ても、未ログインの既存の印（<c>no-cookie</c>・<c>not-logged-in</c>）にそろえる。
    /// </remarks>
    public static string ReasonOf(SessionLink.SessionFailureReason reason) => reason switch
    {
        SessionLink.SessionFailureReason.NoCookie => "no-cookie",
        SessionLink.SessionFailureReason.Unauthorized => "not-logged-in",
        SessionLink.SessionFailureReason.Redirect => "redirect",
        SessionLink.SessionFailureReason.NotJson => "not-json",
        SessionLink.SessionFailureReason.UnexpectedStatus => "unexpected-status",
        SessionLink.SessionFailureReason.ResponseTooLarge => "too-large",
        SessionLink.SessionFailureReason.Timeout => "timeout",
        SessionLink.SessionFailureReason.Unreachable => "unreachable",
        SessionLink.SessionFailureReason.UnexpectedShape => "unexpected-shape",
        SessionLink.SessionFailureReason.NotSingle => "not-single",
        _ => "failed",
    };

    private void LogAuthenticated(PleasanterIdentity identity) =>
        logger.LogInformation(
            "Pleasanter が本人を返しました（TenantId {TenantId}、UserId {UserId}）。",
            identity.TenantId,
            identity.UserId);

    /// <summary>SessionLink は渡されたハンドラーを client と一緒に破棄する。工場のハンドラーの寿命は工場に任せる。</summary>
    private sealed class PooledHandler(HttpMessageHandler handler) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker invoker = new(handler, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            invoker.SendAsync(request, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                invoker.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
