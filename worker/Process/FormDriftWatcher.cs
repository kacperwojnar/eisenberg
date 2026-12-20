using System.Security.Cryptography;
using System.Text;
using Eisenberg.Contracts;
using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Worker.Process;

/// <summary>
/// Checks the public address of each published form. A changed page becomes an admin notice.
/// A page that needs a sign-in, or that cannot be fetched, is left alone: the extension still
/// reports a change when a user opens the form.
/// </summary>
sealed class FormDriftWatcher(IServiceProvider services, IHttpClientFactory httpFactory, ILogger<FormDriftWatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Checking published forms failed");
            }
            await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
        }
    }

    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EisenbergDb>();
        var bus = scope.ServiceProvider.GetRequiredService<MassTransit.IPublishEndpoint>();
        var forms = await db.Forms
            .Where(form => form.ArchivedAt == null && form.PublishedModelId != null)
            .ToListAsync(cancellationToken);
        var http = httpFactory.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(20);
        foreach (var form in forms)
        {
            var fingerprint = await FingerprintAsync(http, form.Address, cancellationToken);
            form.PageCheckedAt = DateTimeOffset.UtcNow;
            if (fingerprint is null) continue;
            if (form.PageFingerprint is not null && form.PageFingerprint != fingerprint)
            {
                await bus.Publish(new AdminNotice(Guid.NewGuid(), "form-page-changed",
                    $"The public page of {form.Address} changed since the last check. Start a new interpretation if the form itself changed.",
                    form.Id, null, null), cancellationToken);
            }
            form.PageFingerprint = fingerprint;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task<string?> FingerprintAsync(HttpClient http, string address, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(address, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (body.Length == 0) return null;
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(body.Length > 200_000 ? body[..200_000] : body));
            return Convert.ToHexString(hash);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }
}
