using VehicleVision.PleasanterTools.CalendarFeed.Data;
using VehicleVision.PleasanterTools.Core.Web;

namespace VehicleVision.PleasanterTools.CalendarFeed.Web.Services;

/// <summary>Core.Web の共有レート制限と、Core.Data の数え（<see cref="IRateLimitStore"/>）の橋渡し。</summary>
/// <remarks>
/// <para>
/// 判定（<c>SharedRateLimiter</c>）とエンドポイントフィルタ（<c>SharedRateLimitFilter</c>）は Core.Web が持つ。
/// 標準のレート制限は台ごとに数えるので、ログインの試行や Pleasanter のログインの確認は <b>DB の数えを共有</b>して、台をまたいで同じ枠で数える。
/// </para>
/// <para>
/// <b>DB を読み書きできないときは、この台の中だけの数えへ落とす</b>（Core.Web の既定）。
/// 購読 URL の枠（<c>feed</c>）は、要求が多く DB への書き込みが重いので、標準のまま台ごとの数えにする。
/// </para>
/// </remarks>
public sealed class StoreRateLimitCounter(IRateLimitStore store) : IRateLimitCounter
{
    /// <inheritdoc />
    public Task<int> HitAsync(string key, long window, CancellationToken cancellationToken = default) =>
        store.HitAsync(key, window, cancellationToken);
}

/// <summary>共有のレート制限の枠の定義と、エンドポイントへの掛け方。</summary>
public static class SharedRateLimits
{
    /// <summary>ログインの試行の枠（IP ごと 5 分に 10 回）。全体の枠に紛れさせると総当たりが通るので、別枠にする。</summary>
    public const string AdminLogin = "adminLogin";

    /// <summary>ログインの試行の枠を掛ける（回数と窓は <c>RateLimit.json</c> の <c>Policies:AdminLogin</c>）。</summary>
    public static TBuilder RequireAdminLoginRateLimit<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireSharedRateLimit(AdminLogin, FromParameter(FixedParameters.AdminLogin));

    /// <summary>Pleasanter のログインの確認の枠を掛ける（ログインの枠とは別）。</summary>
    public static TBuilder RequirePleasanterSsoRateLimit<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireSharedRateLimit(
            Endpoints.AdminPleasanterSsoEndpoints.CheckRateLimitPolicy, FromParameter(FixedParameters.PleasanterSso));

    /// <summary>回数と窓を、要求のたびに <see cref="FixedParameters"/> の枠（<c>RateLimit.json</c> の <c>Policies</c>）から引く。</summary>
    public static Func<IServiceProvider, SharedRateLimitPolicy> FromParameter(string parameter) => services =>
    {
        var policy = services.GetRequiredService<FixedParameters>().Policy(parameter);
        return new SharedRateLimitPolicy(policy.Limit, policy.Window);
    };
}

/// <summary>古い数えの行を消す（掃除の本体）。</summary>
public sealed class RateLimitPurgeService(IRateLimitStore store, TimeProvider time)
{
    /// <summary>窓が 1 日より前の行は要らない（最長の窓でも 5 分）。</summary>
    private static readonly TimeSpan Keep = TimeSpan.FromDays(1);

    /// <summary>古い行を消す。消した件数を返す。</summary>
    public async Task<int> SweepAsync(CancellationToken cancellationToken) =>
        await store.PurgeAsync((time.GetUtcNow() - Keep).ToUnixTimeSeconds(), cancellationToken).ConfigureAwait(false);
}

/// <summary>
/// 掃除（<see cref="RateLimitPurgeService"/>）を、起動時と一定間隔で呼ぶ常駐処理。
/// </summary>
/// <remarks>
/// 掃除の本体と分けてあるのは、テストが常駐処理だけを外せるようにするため。
/// 起動直後の掃除がテストの書き込みと競合し、掃除の件数を数えるテストがまれに落ちる（Issue #288。監査ログの掃除の #179 と同じ）。
/// </remarks>
public sealed class RateLimitPurgeWorker(RateLimitPurgeService purge, ILogger<RateLimitPurgeWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await purge.SweepAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "レート制限の古い数えの掃除に失敗しました");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
