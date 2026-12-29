using System.Net;
using System.Net.Mail;
using System.Text.Json;

namespace BloomYear.Infrastructure;

public interface IMailer { Task SendAsync(string to, string subject, string html, CancellationToken ct = default); }

public class SmtpOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? User { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "no-reply@localhost";
    public bool EnableSsl { get; set; } = true;
}

public class SmtpMailer(SmtpOptions o) : IMailer
{
    public async Task SendAsync(string to, string subject, string html, CancellationToken ct = default)
    {
        using var client = new SmtpClient(o.Host, o.Port) { EnableSsl = o.EnableSsl };
        if (!string.IsNullOrEmpty(o.User)) client.Credentials = new NetworkCredential(o.User, o.Password);
        using var message = new MailMessage(new MailAddress(o.From, "BloomYear"), new MailAddress(to)) { Subject = subject, Body = html, IsBodyHtml = true };
        await client.SendMailAsync(message, ct);
    }
}

public record StoredMail(string To, string Subject, string Html, DateTime SentAt);

/// <summary>Development only: nothing is sent. Messages are kept on disk and shown at /DevMail.</summary>
public class DevMailer(IWebHostEnvironment env) : IMailer
{
    private string Folder => Path.Combine(env.ContentRootPath, "App_Data", "mail");
    public async Task SendAsync(string to, string subject, string html, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Folder);
        await File.WriteAllTextAsync(Path.Combine(Folder, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.json"), JsonSerializer.Serialize(new StoredMail(to, subject, html, DateTime.UtcNow)), ct);
    }
    public List<StoredMail> Latest(int n = 30) => !Directory.Exists(Folder) ? [] :
        Directory.GetFiles(Folder, "*.json").OrderDescending().Take(n).Select(f => JsonSerializer.Deserialize<StoredMail>(File.ReadAllText(f))!).ToList();
}
