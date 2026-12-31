using System.Net;
using System.Net.Mail;
using EventBooking.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace EventBooking.Infrastructure.Email;

/// <summary>
/// "Email" section. Works with any SMTP service: Gmail (smtp.gmail.com, port 587, an App Password),
/// Brevo, Mailgun, Zoho... Leave Host empty to turn email off (messages are then only logged).
/// </summary>
public sealed class EmailSettings
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public bool EnableSsl { get; set; } = true;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = "no-reply@bash-event.app";
    public string FromName { get; set; } = "Bash Event";

    /// <summary>Local development only: write the whole email (with its link) to the log when no SMTP is set.</summary>
    public bool LogMessageBodies { get; set; }

    public bool Enabled => !string.IsNullOrWhiteSpace(Host);
}

internal sealed class SmtpEmailSender(EmailSettings settings, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string textBody, string htmlBody, CancellationToken ct)
    {
        using var message = new MailMessage
        {
            From = new MailAddress(settings.FromAddress, settings.FromName),
            Subject = subject,
            Body = textBody,
            IsBodyHtml = false
        };
        message.To.Add(to);
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(htmlBody, null, "text/html"));

        using var client = new SmtpClient(settings.Host, settings.Port)
        {
            EnableSsl = settings.EnableSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Credentials = string.IsNullOrEmpty(settings.Username) ? null : new NetworkCredential(settings.Username, settings.Password)
        };

        try
        {
            await client.SendMailAsync(message, ct);
        }
        catch (SmtpException ex)
        {
            // Don't tell the visitor (the answer must not reveal whether the account exists) - log it.
            logger.LogError(ex, "Could not send email '{Subject}'", subject);
        }
    }
}

/// <summary>Used when no SMTP server is configured: nothing is sent.</summary>
internal sealed class LogOnlyEmailSender(EmailSettings settings, ILogger<LogOnlyEmailSender> logger) : IEmailSender
{
    public Task SendAsync(string to, string subject, string textBody, string htmlBody, CancellationToken ct)
    {
        if (settings.LogMessageBodies)
            logger.LogWarning("Email is not configured. Would have sent '{Subject}':\n{Body}", subject, textBody);
        else
            logger.LogWarning("Email is not configured (set Email:Host). '{Subject}' was not sent.", subject);
        return Task.CompletedTask;
    }
}
