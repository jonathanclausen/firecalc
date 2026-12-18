using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace FireCalc.Api.Auth;

/// <summary>Where sign-in codes are sent from. Empty <see cref="SmtpHost"/> means codes are switched off.</summary>
public class EmailOptions
{
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 587;
    public string SmtpUser { get; set; } = "";
    public string SmtpPassword { get; set; } = "";
    /// <summary>For example <c>Stonks &lt;login@concensur.dk&gt;</c>. Defaults to the SMTP user.</summary>
    public string From { get; set; } = "";
    /// <summary>Encrypt the connection (TLS on 465, STARTTLS otherwise). Off only for a local test server.</summary>
    public bool UseTls { get; set; } = true;

    public bool Configured => SmtpHost.Length > 0 && (From.Length > 0 || SmtpUser.Length > 0);
}

public record EmailMessage(string To, string Subject, string Text, string Html);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct);
}

/// <summary>Sends mail through an ordinary SMTP account (STARTTLS on 587, or TLS on 465).</summary>
public class SmtpEmailSender(EmailOptions options) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        var mail = new MimeMessage();
        mail.From.Add(MailboxAddress.Parse(options.From.Length > 0 ? options.From : options.SmtpUser));
        mail.To.Add(MailboxAddress.Parse(message.To));
        mail.Subject = message.Subject;
        mail.Body = new BodyBuilder { TextBody = message.Text, HtmlBody = message.Html }.ToMessageBody();

        using var smtp = new SmtpClient();
        smtp.Timeout = 15_000;
        await smtp.ConnectAsync(options.SmtpHost, options.SmtpPort,
            !options.UseTls ? SecureSocketOptions.None
            : options.SmtpPort == 465 ? SecureSocketOptions.SslOnConnect
            : SecureSocketOptions.StartTls, ct);
        if (options.SmtpUser.Length > 0) await smtp.AuthenticateAsync(options.SmtpUser, options.SmtpPassword, ct);
        await smtp.SendAsync(new MailKit.SendRequest(mail), ct);
        await smtp.DisconnectAsync(true, ct);
    }
}
