using Microsoft.Net.Http.Headers;
using VehicleVision.PleasanterTools.CalendarFeed.Localization;
using VehicleVision.PleasanterTools.Core.Web;

namespace VehicleVision.PleasanterTools.CalendarFeed.Web.Localization;

/// <summary>要求の言語（<c>Accept-Language</c>）。サーバが返す文言の言語を決める。</summary>
/// <remarks>
/// 管理画面が、自分の言語を <c>Accept-Language</c> で明示して送る（ブラウザの言語設定ではなく、画面で選んだ言語）。
/// 対応する言語がなければ <c>null</c>（<see cref="ServerMessages"/> が <c>en</c> → <c>ja</c> の順で落とす）。地域（<c>en-US</c>）は見ない。
/// </remarks>
public static class RequestLanguage
{
    private static readonly HashSet<string> Supported = new(ServerMessages.Languages, StringComparer.Ordinal);

    /// <summary>要求の言語。品質値（<c>q</c>）の高い順に見て、最初に対応する言語を返す（解釈は Core.Web の <c>AcceptLanguage</c>）。</summary>
    public static string? Of(HttpContext? http) =>
        http is not null && http.Request.Headers.TryGetValue(HeaderNames.AcceptLanguage, out var values)
            ? AcceptLanguage.Resolve(values, Supported)
            : null;
}

/// <summary>
/// 言語ごとの文言で返すエラー応答。<b>応答を書く時点で要求の言語を決める</b>ので、呼ぶ側は <c>HttpContext</c> を持ち回らなくてよい。
/// 本文は <c>{ "error": "文言" }</c>（従来と同じ形）。
/// </summary>
public sealed class ApiError(int statusCode, string key, object[] args) : IResult
{
    /// <summary>エラー応答を作る。</summary>
    public static IResult Of(int statusCode, string key, params object[] args) => new ApiError(statusCode, key, args);

    public Task ExecuteAsync(HttpContext httpContext)
    {
        var message = ServerMessages.Get(key, RequestLanguage.Of(httpContext), args);
        return Results.Json(new { error = message }, statusCode: statusCode).ExecuteAsync(httpContext);
    }
}
