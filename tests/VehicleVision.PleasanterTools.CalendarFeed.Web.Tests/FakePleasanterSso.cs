using System.Net;
using System.Text;
using System.Text.Json;

namespace VehicleVision.PleasanterTools.CalendarFeed.Web.Tests;

/// <summary>Pleasanter の利用者・グループ・セッションの API を真似る（Pleasanter のログインで入る機能の検証用）。</summary>
internal sealed class FakePleasanterSso : HttpMessageHandler
{
    public const string AuthCookie = ".AspNetCore.Cookies";
    public const string ApiKey = "global-api-key";

    /// <summary>Pleasanter の利用者。</summary>
    public sealed record User(int TenantId, int UserId, string LoginId, string Name, int DeptId = 1, bool TenantManager = false);

    /// <summary>Pleasanter のグループ。</summary>
    public sealed record Group(int GroupId, bool Disabled, string[] Members, string[] Children, int TenantId = 1);

    /// <summary>送られた問い合わせ。</summary>
    public sealed record Call(string Path, string? Cookie, string Body);

    /// <summary>cookie の値 → その cookie でログインしている利用者。</summary>
    public Dictionary<string, User> Sessions { get; } = [];

    /// <summary>API キーで引ける利用者。</summary>
    public Dictionary<int, User> Users { get; } = [];

    public Dictionary<int, Group> Groups { get; } = [];

    /// <summary>cookie で呼ぶ <c>/api/users/get</c> に、利用者の API 利用の禁止（403）を返すか。</summary>
    public bool ApiForbidden { get; set; }

    /// <summary>cookie で呼ぶ <c>/api/users/get</c> の本人行から <c>TenantId</c> を外すか（想定外の形）。</summary>
    public bool OmitTenantId { get; set; }

    /// <summary>cookie で呼ぶ <c>/api/groups/get</c> に 403 を返すか。</summary>
    public bool GroupsForbidden { get; set; }

    /// <summary>この状態を返す（<c>null</c> なら本物らしく答える）。</summary>
    public HttpStatusCode? Fail { get; set; }

    /// <summary>JSON でない応答（ログイン画面の HTML など）を返すか。</summary>
    public bool ReturnHtml { get; set; }

    public List<Call> Calls { get; } = [];

    public User Login(string cookie, User user)
    {
        Sessions[cookie] = user;
        Users[user.UserId] = user;
        return user;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var cookie = request.Headers.TryGetValues("Cookie", out var values) && string.Join("; ", values) is { Length: > 0 } joined ? joined : null;
        var path = request.RequestUri!.AbsolutePath;
        Calls.Add(new Call(path, cookie, body));

        if (Fail is { } status)
        {
            return new HttpResponseMessage(status) { Content = new StringContent("fail") };
        }

        if (ReturnHtml)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>login</html>", Encoding.UTF8, "text/html") };
        }

        var sessionUser = SessionUserOf(cookie);
        var keyed = body.Contains($"\"ApiKey\":\"{ApiKey}\"", StringComparison.Ordinal);

        if (path == "/api/users/get")
        {
            if (sessionUser is null)
            {
                return Business(401, null);
            }

            if (ApiForbidden)
            {
                return Business(403, null);
            }

            var row = UserJson(sessionUser);
            return Ok(OmitTenantId ? row.Replace($"\"TenantId\": {sessionUser.TenantId}, ", string.Empty, StringComparison.Ordinal) : row);
        }

        if (path == "/api/sessions/set")
        {
            return sessionUser is null ? Business(401, null) : Ok(null, $$"""{ "UserId": {{sessionUser.UserId}} }""");
        }

        if (path.StartsWith("/api/users/", StringComparison.Ordinal) && path.EndsWith("/get", StringComparison.Ordinal))
        {
            if (!keyed)
            {
                return Business(401, null);
            }

            var id = int.Parse(path.Split('/')[3]);
            return Users.TryGetValue(id, out var user) ? Ok(UserJson(user)) : Ok(null, null, empty: true);
        }

        if (path == "/api/groups/get")
        {
            // 本人の cookie で、所属するグループを聞く（SessionLink の所属の取得。GroupMembers に本人の ID）
            if (sessionUser is null)
            {
                return Business(401, null);
            }

            if (GroupsForbidden)
            {
                return Business(403, null);
            }

            var rows = GroupsOf(sessionUser).Select(g => $$"""{ "TenantId": {{g.TenantId}}, "GroupId": {{g.GroupId}}, "GroupName": "g{{g.GroupId}}" }""").ToList();
            return Ok(null, $$"""{ "Offset": 0, "PageSize": 200, "TotalCount": {{rows.Count}}, "Data": [ {{string.Join(", ", rows)}} ] }""");
        }

        if (path.StartsWith("/api/groups/", StringComparison.Ordinal) && path.EndsWith("/get", StringComparison.Ordinal))
        {
            if (!keyed)
            {
                return Business(401, null);
            }

            var id = int.Parse(path.Split('/')[3]);
            return Groups.TryGetValue(id, out var group) ? Ok(GroupJson(group)) : Ok(null, null, empty: true);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// 利用者が所属するグループ（直接・組織経由・子グループ経由）。無効なグループは含めない。
    /// Pleasanter が <c>api/groups/get</c> の <c>GroupMembers</c> で展開して返すものを真似る。
    /// </summary>
    private IEnumerable<Group> GroupsOf(User user)
    {
        var found = Groups.Values
            .Where(g => !g.Disabled && g.Members.Any(m => m.StartsWith($"User,{user.UserId},", StringComparison.Ordinal)
                || (user.DeptId > 0 && m.StartsWith($"Dept,{user.DeptId},", StringComparison.Ordinal))))
            .ToDictionary(g => g.GroupId);
        bool added;
        do
        {
            added = false;
            foreach (var parent in Groups.Values.Where(g => !g.Disabled && !found.ContainsKey(g.GroupId)))
            {
                if (parent.Children.Any(c => found.Keys.Any(id => c.StartsWith($"Group,{id},", StringComparison.Ordinal))))
                {
                    found[parent.GroupId] = parent;
                    added = true;
                }
            }
        }
        while (added);

        return found.Values;
    }

    private User? SessionUserOf(string? cookie)
    {
        if (cookie is null)
        {
            return null;
        }

        foreach (var part in cookie.Split(';', StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith(AuthCookie + "=", StringComparison.Ordinal)
                && Sessions.TryGetValue(part[(AuthCookie.Length + 1)..], out var user))
            {
                return user;
            }
        }

        return null;
    }

    private static string UserJson(User u) =>
        $$"""{ "TenantId": {{u.TenantId}}, "UserId": {{u.UserId}}, "LoginId": {{JsonSerializer.Serialize(u.LoginId)}}, "Name": {{JsonSerializer.Serialize(u.Name)}}, "DeptId": {{u.DeptId}}, "TenantManager": {{JsonSerializer.Serialize(u.TenantManager)}} }""";

    private static string GroupJson(Group g) =>
        $$"""{ "TenantId": {{g.TenantId}}, "GroupId": {{g.GroupId}}, "Disabled": {{(g.Disabled ? "true" : "false")}}, "GroupMembers": {{JsonSerializer.Serialize(g.Members)}}, "GroupChildren": {{JsonSerializer.Serialize(g.Children)}} }""";

    private static HttpResponseMessage Ok(string? row, string? response = null, bool empty = false) =>
        Json(HttpStatusCode.OK, response is not null
            ? $$"""{ "StatusCode": 200, "Response": {{response}} }"""
            : $$"""{ "StatusCode": 200, "Response": { "Offset": 0, "PageSize": 200, "TotalCount": {{(empty ? 0 : 1)}}, "Data": [ {{row}} ] } }""");

    /// <summary>業務のエラー。**HTTP の状態も同じ値**（Pleasanter の <c>ApiResults.Get</c> は <c>StatusCode</c> を HTTP の状態にも使う）。</summary>
    private static HttpResponseMessage Business(int status, string? _) =>
        Json((HttpStatusCode)status, $$"""{ "StatusCode": {{status}}, "Message": "x" }""");

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}
