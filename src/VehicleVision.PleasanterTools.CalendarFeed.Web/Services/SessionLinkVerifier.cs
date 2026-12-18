using Microsoft.Extensions.Primitives;
using SessionLink = VehicleVision.PleasanterTools.SessionLink;

namespace VehicleVision.PleasanterTools.CalendarFeed.Web.Services;

/// <summary>Pleasanter のログインの本人確認と所属の確認を、共有部品 SessionLink で行う（Issue #285・#296）。</summary>
/// <remarks>
/// <para>
/// <b>cookie の選別・本人確認（<c>POST /api/users/get</c> を <c>Own</c> で絞る）・所属の取得と判定は SessionLink に任せる。</b>
/// 本アプリが持つのは、結果を入口・再検証が使う形（<see cref="PleasanterLoginResult"/>）へ写すことだけ。
/// SessionLink の本人確認の設定（<see cref="PleasanterSsoConfiguration.Client"/>）は、設定の読み取りで組み立て済み。
/// </para>
/// <para>
/// 転送する cookie は、設定の名前の<b>完全一致</b>（と ASP.NET Core の分割 <c>C1</c>…）。本アプリの cookie（<c>calendarfeed_</c>）に重なる名前は、設定の読み取りが拒否する。
/// </para>
/// <para>
/// 所属は、本人の cookie で Pleasanter に聞く（<c>api/groups/get</c>。直接・組織経由・入れ子の所属は Pleasanter が展開済み）。
/// 許可する組織・グループは、SessionLink の許可の一覧（<see cref="SessionLink.LoginAccessEvaluator"/>）で判定する。
/// </para>
/// <para>
/// ⚠️ <b>利用者の API 利用が禁止されている（403）ときは、本人確認できない。</b> 本アプリの API キーで引き直す経路は、SessionLink に無い
/// （Issue #296。以前は Core.Web の検証器で引き直していた）。理由 <c>api-unavailable</c> の失敗として扱う。
/// </para>
/// <para>
/// <b>SessionLink の client は要求ごとに作る。</b> 設定（内部 URL・cookie の名前・待ち時間）は管理画面から再起動なしで変わるため。
/// ハンドラーは <see cref="IHttpMessageHandlerFactory"/> のもの（cookie を覚えない・転送を追わない。<c>Program.cs</c> が登録する）を使い回し、
/// SessionLink が client と一緒に破棄しないように包んで渡す。
/// </para>
/// </remarks>
/// <param name="handlers">ハンドラーの工場。名前は <see cref="HttpClientName"/>。</param>
/// <param name="logger">ログの出し先。</param>
public sealed class SessionLinkVerifier(
    IHttpMessageHandlerFactory handlers,
    ILogger<SessionLinkVerifier> logger,
    IConfiguration? appConfiguration = null)
{
    /// <summary>問い合わせに使うハンドラーの名前。cookie を覚えない・転送を追わない設定で登録する。</summary>
    public const string HttpClientName = "PleasanterSso";

    /// <summary>要求の cookie で、Pleasanter に本人を聞く。許可する所属の指定があれば、所属も確かめる。</summary>
    /// <param name="cookieHeaders">ブラウザから届いた <c>Cookie</c> ヘッダの生値。</param>
    /// <param name="configuration">本アプリの Pleasanter のログインの設定。</param>
    /// <param name="cancellationToken">要求の取り消し。</param>
    public async Task<PleasanterLoginResult> VerifyAsync(
        StringValues cookieHeaders,
        PleasanterSsoConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.Admin;
        if (!options.Enabled || configuration.Client is not { } clientOptions)
        {
            return PleasanterLoginResult.Error("disabled");
        }

        using var client = new SessionLink.PleasanterSsoClient(
            clientOptions,
            new PooledHandler(handlers.CreateHandler(HttpClientName)));

        string[] headers = [.. cookieHeaders.OfType<string>()];
        if (client.GetForwardingCookie(headers) is null)
        {
            // **送るものが無ければ聞くまでもない。** 名前の違う cookie・値の不正な cookie・長すぎる cookie も、ここで落ちる
            return PleasanterLoginResult.Unauthenticated("no-cookie");
        }

        var session = await client.VerifyAsync(headers, cancellationToken: cancellationToken).ConfigureAwait(false);
        switch (session.Status)
        {
            case SessionLink.SessionCheck.NotLoggedIn:
                // 0.6.0 から FailureReason に Unauthorized（401）などが付くが、判定は Status だけで行い、印も変えない
                logger.LogInformation("Pleasanter は未ログインと答えました。");
                return PleasanterLoginResult.Unauthenticated("not-logged-in");

            case SessionLink.SessionCheck.ApiUnavailable:
                logger.LogWarning("Pleasanter が利用者の API 利用を許していないため、本人を確認できませんでした。");
                return PleasanterLoginResult.Error("api-unavailable");

            case SessionLink.SessionCheck.Verified when session.TenantId is not null:
                break;

            default:
                var reason = ReasonOf(session.FailureReason);
                logger.LogWarning("Pleasanter の本人確認が成り立ちませんでした（{Reason}）。", reason);
                return PleasanterLoginResult.Error(reason);
        }

        var privileged = appConfiguration is not null && appConfiguration.GetValue<int?>("PleasanterSso:PrivilegedTenantId") == session.TenantId.Value
            && appConfiguration.GetSection("PleasanterSso:PrivilegedUsers").Get<string[]>() is { } privilegedUsers
            && privilegedUsers.Contains(session.LoginId, StringComparer.Ordinal);
        var requireTenantManager = appConfiguration?.GetValue<bool>("PleasanterSso:RequireTenantManager") == true;
        var tenantManagerOrPolicy = appConfiguration?.GetValue<bool>("PleasanterSso:TenantManagerOrLoginPolicy") == true;
        if (!privileged && requireTenantManager && (session.TenantManager != true || tenantManagerOrPolicy))
        {
            return new PleasanterLoginResult(PleasanterLoginStatus.NotAllowed, Reason: "tenant-manager-required");
        }

        if (!privileged && !(tenantManagerOrPolicy && session.TenantManager == true))
        {
            var policy = appConfiguration?.GetSection("PleasanterSso:LoginPolicy")
                .Get<SessionLink.LoginPolicyRules>(o => o.ErrorOnUnknownConfiguration = true);
            if (policy is null && tenantManagerOrPolicy)
            {
                return new PleasanterLoginResult(PleasanterLoginStatus.NotAllowed, Reason: "login-policy-denied");
            }

            if (policy is not null)
            {
                var outcome = await client.EvaluateLoginPolicyAsync(
                    headers, session.TenantId.Value, session, policy, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!outcome.Allowed)
                {
                    return outcome.Membership switch
                    {
                        SessionLink.MembershipCheck.Found => new PleasanterLoginResult(PleasanterLoginStatus.NotAllowed, Reason: "login-policy-denied"),
                        SessionLink.MembershipCheck.NotLoggedIn => PleasanterLoginResult.Unauthenticated("membership-not-logged-in"),
                        SessionLink.MembershipCheck.ApiUnavailable => PleasanterLoginResult.Error("membership-api-unavailable"),
                        _ => PleasanterLoginResult.Error("membership-failed"),
                    };
                }
            }
        }

        var identity = new PleasanterLoginIdentity(
            session.TenantId.Value, session.UserId, session.LoginId.Trim(), session.DisplayName, session.DeptId);
        if (!options.HasMembershipRestriction)
        {
            LogAuthenticated(identity);
            return new PleasanterLoginResult(PleasanterLoginStatus.Authenticated, identity);
        }

        var rules = options.ToLoginAccessRules();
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
                    return new PleasanterLoginResult(PleasanterLoginStatus.NotAllowed, Reason: "membership-not-allowed");
                }

                LogAuthenticated(identity);
                return new PleasanterLoginResult(PleasanterLoginStatus.Authenticated, identity);

            case SessionLink.MembershipCheck.NotLoggedIn:
                return PleasanterLoginResult.Unauthenticated("membership-not-logged-in");

            case SessionLink.MembershipCheck.ApiUnavailable:
                logger.LogWarning("Pleasanter が所属の問い合わせを許していないため、所属を確かめられませんでした。");
                return PleasanterLoginResult.Error("membership-api-unavailable");

            default:
                logger.LogWarning("Pleasanter から所属を取得できませんでした。");
                return PleasanterLoginResult.Error("membership-failed");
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

    private void LogAuthenticated(PleasanterLoginIdentity identity) =>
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
