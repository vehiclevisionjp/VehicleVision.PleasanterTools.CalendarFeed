namespace VehicleVision.PleasanterTools.CalendarFeed.Web.Services;

/// <summary>Pleasanter へ問い合わせた結果の種類。名前は管理画面の接続の試験が、そのまま返す。</summary>
public enum PleasanterLoginStatus
{
    /// <summary>Pleasanter にログインしている（2 要素まで済んでいる）。</summary>
    Authenticated,

    /// <summary>Pleasanter にログインしていない。</summary>
    Unauthenticated,

    /// <summary>本人だが、許可した組織・グループに所属していない。</summary>
    NotAllowed,

    /// <summary>問い合わせが成り立たなかった（接続できない・時間切れ・想定外の応答）。<b>成功とは決して扱わない。</b></summary>
    UpstreamError,
}

/// <summary>Pleasanter が返した本人。</summary>
public sealed record PleasanterLoginIdentity(int TenantId, int UserId, string LoginId, string? Name, int? DeptId = null);

/// <summary>Pleasanter へ問い合わせた結果。</summary>
/// <param name="Status">結果の種類。</param>
/// <param name="Identity">本人（<see cref="PleasanterLoginStatus.Authenticated"/> のときだけ）。</param>
/// <param name="Reason">ログと監査ログに残す短い理由（英小文字とハイフン）。<b>画面へは出さない。</b></param>
public sealed record PleasanterLoginResult(
    PleasanterLoginStatus Status,
    PleasanterLoginIdentity? Identity = null,
    string Reason = "")
{
    public static PleasanterLoginResult Unauthenticated(string reason) =>
        new(PleasanterLoginStatus.Unauthenticated, Reason: reason);

    public static PleasanterLoginResult Error(string reason) =>
        new(PleasanterLoginStatus.UpstreamError, Reason: reason);
}
