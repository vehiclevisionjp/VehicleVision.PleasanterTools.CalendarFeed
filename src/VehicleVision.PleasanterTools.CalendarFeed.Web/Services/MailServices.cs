using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using VehicleVision.PleasanterTools.CalendarFeed.Admin;
using VehicleVision.PleasanterTools.CalendarFeed.Data;
using VehicleVision.PleasanterTools.Core.Mail;
using VehicleVision.PleasanterTools.CalendarFeed.Security;

namespace VehicleVision.PleasanterTools.CalendarFeed.Web.Services;

/// <summary>送信待ちの中身（宛先・件名・本文）を暗号化する。</summary>
/// <remarks>**平文の列を作らない。** 鍵が無い・違うと復号できず、送信ワーカーはデッドレターへ回す（2 要素の共有鍵と同じ前提）。</remarks>
public sealed class MailPayloadProtector(ISecretProtector protector) : IMailPayloadProtector
{
    private const string Context = SecretContexts.MailPayload;

    public string Protect(OutgoingMail mail)
    {
        ArgumentNullException.ThrowIfNull(mail);
        return protector.Protect(MailPayload.ToJson(mail), Context);
    }

    public OutgoingMail? Unprotect(string protectedPayload)
    {
        try
        {
            return MailPayload.FromJson(protector.Unprotect(protectedPayload, Context));
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidOperationException)
        {
            // 鍵の変更・破損・未設定。何度やっても読めないので、呼び出し側が分離する
            return null;
        }
    }
}

/// <summary>設定の送信経路（SMTP / Amazon SES / Azure Communication Services）で送る。</summary>
public sealed class ConfiguredMailTransport(RuntimeSettings settings, ILoggerFactory loggerFactory) : IMailTransport
{
    public async Task SendAsync(OutgoingMail mail, CancellationToken cancellationToken = default)
    {
        // 送るたびに、いまの設定を読む（管理画面で編集した設定が、再起動なしで効く）
        var options = settings.Current.Mail;
        if (!options.IsReady)
        {
            throw new MailDeliveryException("メールの設定が有効になっていません。管理画面の設定で有効にしてください。", isTransient: true);
        }

        IMailTransport transport = options.Transport switch
        {
            MailTransportKind.AmazonSes => new SesMailTransport(options, loggerFactory.CreateLogger<SesMailTransport>()),
            MailTransportKind.AzureCommunicationServices => new AcsMailTransport(options, loggerFactory.CreateLogger<AcsMailTransport>()),
            _ => new SmtpMailTransport(options, loggerFactory.CreateLogger<SmtpMailTransport>()),
        };

        try
        {
            await transport.SendAsync(mail, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            (transport as IDisposable)?.Dispose();
        }
    }
}

/// <summary>送信ワーカーの設定の名前。</summary>
public static class MailSenderSettings
{
    /// <summary>1 分あたりの送信数の上限。</summary>
    public const string MaxSendsPerMinuteKey = "CALENDARFEED_MAIL_SEND_PER_MINUTE";

    /// <summary>このインスタンスで送信ワーカーを動かすか（既定 true）。</summary>
    public const string WorkerKey = "CALENDARFEED_MAIL_WORKER";
}

/// <summary>Core.Mail の送信ワーカーと、Core.Data の送信待ち（<see cref="IMailOutbox"/>）の橋渡し。</summary>
public sealed class MailOutboxSource(IMailOutbox outbox) : IMailOutboxSource
{
    /// <inheritdoc />
    public async Task<ClaimedMail?> ClaimAsync(string lockedBy, TimeSpan lockDuration, CancellationToken cancellationToken = default) =>
        await outbox.ClaimAsync(lockedBy, lockDuration, cancellationToken).ConfigureAwait(false) is { } mail
            ? new ClaimedMail(mail.MailId, mail.Kind, mail.SubjectId, mail.PayloadProtected, mail.RetryCount)
            : null;

    /// <inheritdoc />
    public Task CompleteAsync(Guid mailId, CancellationToken cancellationToken = default) =>
        outbox.CompleteAsync(mailId, cancellationToken);

    /// <inheritdoc />
    public Task RescheduleAsync(Guid mailId, DateTimeOffset nextAttemptAt, string? error, CancellationToken cancellationToken = default) =>
        outbox.RescheduleAsync(mailId, nextAttemptAt, error, cancellationToken);

    /// <inheritdoc />
    public Task DeadLetterAsync(Guid mailId, string error, CancellationToken cancellationToken = default) =>
        outbox.DeadLetterAsync(mailId, error, cancellationToken);

    /// <inheritdoc />
    public Task<int> ReleaseExpiredLocksAsync(CancellationToken cancellationToken = default) =>
        outbox.ReleaseExpiredLocksAsync(cancellationToken);
}

/// <summary>送信待ちを定期的に送る（アプリの中の BackgroundService）。送信の本体は Core.Mail の <see cref="MailOutboxWorker"/>。</summary>
public sealed class MailSenderHostedService(MailOutboxWorker worker) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => worker.RunAsync(stoppingToken);
}

/// <summary>管理者の招待をメールで送る。</summary>
/// <remarks>
/// <para>
/// 本人へ直接送る（手渡しの途中で漏れる経路を減らす）。<b>画面へ URL を出すのはやめない</b>:
/// メールが送れない構成（設定していない・ログイン ID がメールアドレスでない）でも、招待は出せる。
/// 送れたかどうか（<c>mailSent</c>）を画面へ返すので、送れていなければ手で渡せる。
/// </para>
/// <para>
/// ⚠️ **招待の URL は、それだけで管理者になれる値。** 送信待ちの行では暗号化され、送れたら行ごと消える。
/// リンクは設定の公開 URL から作る（**要求の Host から組み立てない**: host header injection）。
/// </para>
/// </remarks>
public sealed class AdminInvitationMailer(
    IMailOutbox outbox,
    IMailPayloadProtector protector,
    RuntimeSettings settings,
    ILogger<AdminInvitationMailer> logger)
{
    /// <summary>画面へ出す招待の URL の経路（SPA が受ける）。</summary>
    public const string AcceptPath = "/admin/invitations/accept";

    /// <summary>招待のメールを積む。積めたら <c>true</c>。</summary>
    /// <param name="loginId">相手のログイン ID。<b>メールアドレスのときだけ送る。</b></param>
    /// <param name="token">招待のトークン。この 1 回しか受け取れない値。</param>
    /// <param name="expiresAt">期限。</param>
    /// <param name="language">招いた側が使っている言語。</param>
    public async Task<bool> TryEnqueueAsync(
        string loginId,
        string token,
        DateTimeOffset expiresAt,
        string? language,
        CancellationToken cancellationToken = default)
    {
        var options = settings.Current.Mail;
        if (!options.IsReady)
        {
            return false;
        }

        if (settings.Current.PublicBaseUrl is not { } baseUrl)
        {
            logger.LogWarning("招待メールを送れません（公開 URL が未設定）。画面の URL を手で渡してください");
            return false;
        }

        if (!MailAddress.TryCreate(loginId, out _))
        {
            // ログイン ID がメールアドレスとは限らない。宛先が無いだけで、異常ではない
            logger.LogInformation("ログイン ID がメールアドレスではないので、招待メールは送りません");
            return false;
        }

        try
        {
            var url = $"{baseUrl.TrimEnd('/')}{AcceptPath}?token={Uri.EscapeDataString(token)}";
            var texts = InvitationMailTexts.For(language);
            var mail = new OutgoingMail(
                loginId,
                texts.Subject,
                string.Format(CultureInfo.InvariantCulture, texts.Body, url, expiresAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));

            // ここで初めて暗号化する。招待の URL が平文で DB に載る経路を作らない
            return await outbox.EnqueueAsync(MailIdOf(token), (int)MailKind.AdminInvitation, subjectId: null, protector.Protect(mail), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 招待そのものはすでに出ている。メールを積めなかったことで失敗にしない
            logger.LogError(ex, "招待メールを積めませんでした。画面の URL を手で渡してください");
            return false;
        }
    }

    /// <summary>
    /// トークンから、送信待ちの識別子を決める。⚠️ **トークンそのものを識別子にしない**
    /// （送信待ちの行は管理画面から見える所にあり、招待の URL はそれだけで管理者になれる値）。出し直すたびに変わる。
    /// </summary>
    public static Guid MailIdOf(string token) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes("invitation:" + token)).AsSpan(0, 16));
}

/// <summary>招待メールの文面（7 言語）。平文で送る。</summary>
public static class InvitationMailTexts
{
    /// <summary>件名と本文。本文の <c>{0}</c> が URL、<c>{1}</c> が期限（UTC）。</summary>
    public sealed record Text(string Subject, string Body);

    private static readonly Dictionary<string, Text> ByLanguage = new(StringComparer.Ordinal)
    {
        ["ja"] = new(
            "カレンダー購読フィードの管理画面への招待",
            "カレンダー購読フィードの管理画面への招待が届いています。\n\n次の URL を開き、パスワードを決めてください。\n{0}\n\n期限: {1} (UTC)\n\nこのメールに心当たりが無ければ、URL を開かずに破棄してください。"),
        ["en"] = new(
            "You have been invited to the calendar feed admin",
            "You have been invited to the calendar feed admin screen.\n\nOpen the following URL and choose your password.\n{0}\n\nExpires: {1} (UTC)\n\nIf you were not expecting this, discard this message without opening the URL."),
        ["zh"] = new(
            "日历订阅源管理页面邀请",
            "您已收到日历订阅源管理页面的邀请。\n\n请打开以下 URL 并设置密码。\n{0}\n\n到期时间：{1} (UTC)\n\n如果您未曾预期收到此邮件，请勿打开 URL 并删除此邮件。"),
        ["de"] = new(
            "Sie wurden zur Verwaltung der Kalender-Feeds eingeladen",
            "Sie wurden zum Verwaltungsbildschirm für Kalender-Feeds eingeladen.\n\nÖffnen Sie die folgende URL und wählen Sie Ihr Passwort.\n{0}\n\nLäuft ab: {1} (UTC)\n\nWenn Sie dies nicht erwartet haben, löschen Sie diese Nachricht, ohne die URL zu öffnen."),
        ["ko"] = new(
            "캘린더 구독 피드 관리 화면 초대",
            "캘린더 구독 피드 관리 화면 초대가 도착했습니다.\n\n다음 URL을 열고 비밀번호를 정하세요.\n{0}\n\n만료: {1} (UTC)\n\n이 메일을 예상하지 못했다면 URL을 열지 말고 삭제하세요."),
        ["es"] = new(
            "Ha sido invitado a la administración de feeds de calendario",
            "Ha sido invitado a la pantalla de administración de feeds de calendario.\n\nAbra la siguiente URL y elija su contraseña.\n{0}\n\nCaduca: {1} (UTC)\n\nSi no esperaba este mensaje, descártelo sin abrir la URL."),
        ["vi"] = new(
            "Bạn được mời đến trang quản lý nguồn cấp lịch",
            "Bạn đã được mời đến trang quản lý nguồn cấp lịch.\n\nHãy mở URL sau và đặt mật khẩu.\n{0}\n\nHết hạn: {1} (UTC)\n\nNếu bạn không mong đợi email này, hãy xóa nó mà không mở URL."),
    };

    /// <summary>言語に合う文面。対応外は日本語。</summary>
    public static Text For(string? language) =>
        ByLanguage[Feeds.FeedLanguages.Normalize(language)];
}
