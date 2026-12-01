using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Worker.Documents;

/// <summary>
/// Reads a stored file and indexes it, then asks for the organization's records to be rebuilt. The records
/// themselves are built by the rebuild queue, one build at a time, so two uploads never write the same
/// records side by side. A failed Content Understanding read is tried again later through a scheduled
/// message instead of hammering the service.
/// </summary>
sealed class FileUploadedConsumer(EisenbergDb db, IConfiguration configuration, IHttpClientFactory httpFactory, DocumentIndex index, ILogger<FileUploadedConsumer> logger) : IConsumer<FileUploaded>
{
    public const int MaxReadAttempts = 3;

    private TimeSpan ReadRetryDelay() =>
        TimeSpan.FromMinutes(double.TryParse(configuration["FILE_READ_RETRY_MINUTES"], System.Globalization.CultureInfo.InvariantCulture, out var minutes) && minutes > 0 ? minutes : 60);

    public async Task Consume(ConsumeContext<FileUploaded> context)
    {
        var fileId = context.Message.FileId;
        var cancellationToken = context.CancellationToken;
        var file = await db.Files.SingleOrDefaultAsync(f => f.Id == fileId, cancellationToken);
        if (file is null)
            return;

        file.Status = "processing";
        file.StatusText = "Reading the document.";
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            var localRead = false;
            if (string.IsNullOrWhiteSpace(file.Reading))
            {
                var global = await db.GlobalContentUnderstanding.SingleAsync(cancellationToken);
                var uploader = await db.Users.SingleOrDefaultAsync(user => user.Id == file.UploadedByUserId, cancellationToken);
                var enabled = ContentUnderstandingRules.IsEnabled(global.Enabled, uploader?.ContentUnderstandingEnabled, file.ContentUnderstandingEnabled);
                if (!enabled)
                {
                    file.Status = "stored";
                    file.StatusText = "Reading is off for this file.";
                    await db.SaveChangesAsync(cancellationToken);
                    return;
                }
                if (ContentUnderstandingConfigured())
                {
                    try
                    {
                        file.Reading = await ReadAsync(file.StorageLocation, cancellationToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && context.Message.Attempt < MaxReadAttempts)
                    {
                        var delay = ReadRetryDelay();
                        logger.LogWarning(ex, "Reading {FileId} failed (attempt {Attempt}); trying again in {Delay}", fileId, context.Message.Attempt, delay);
                        file.Status = "stored";
                        file.StatusText = $"Reading failed ({Short(ex.Message)}). Trying again at {DateTimeOffset.UtcNow + delay:HH:mm} UTC, attempt {context.Message.Attempt + 1} of {MaxReadAttempts}.";
                        await db.SaveChangesAsync(cancellationToken);
                        await context.SchedulePublish(delay, new FileUploaded(fileId, context.Message.Attempt + 1), cancellationToken);
                        return;
                    }
                }
                else
                {
                    file.Reading = await TryLocalTextAsync(file, cancellationToken);
                    localRead = file.Reading is not null;
                    if (!localRead)
                    {
                        file.Status = "stored";
                        file.StatusText = "Content Understanding is not connected, and this file is not plain text.";
                        await db.SaveChangesAsync(cancellationToken);
                        return;
                    }
                }
            }

            if (index.CanWrite)
            {
                await index.WriteAsync(file, cancellationToken);
                file.Status = "ready";
                file.StatusText = localRead ? "Read locally and indexed." : "Read and indexed.";
            }
            else
            {
                file.Status = "stored";
                file.StatusText = localRead
                    ? "Read locally. Content Understanding is not connected. Indexing did not run because Foundry or Qdrant is not connected."
                    : "Read. Indexing did not run because Foundry or Qdrant is not connected.";
            }
            await db.SaveChangesAsync(cancellationToken);

            foreach (var request in await Rebuilds.ForOrganizationAsync(db, file.OrganizationId, cancellationToken))
                await context.Publish(request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Processing {FileId} failed", fileId);
            file.Status = "failed";
            file.StatusText = Short(ex.Message, 300);
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    private static string Short(string text, int length = 120) => text.Length > length ? text[..length] : text;

    private async Task<string?> TryLocalTextAsync(StoredFile file, CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(file.OriginalFileName).ToLowerInvariant();
        if (extension is ".pdf" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".tif" or ".tiff" or ".heic"
            or ".zip" or ".docx" or ".xlsx" or ".pptx" or ".doc" or ".xls" or ".ppt" or ".odt" or ".rtf")
            return null;
        await using var stream = await StoredFiles.OpenReadAsync(configuration["BLOB_CONNECTION_STRING"], file.StorageLocation, cancellationToken);
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, cancellationToken);
        var bytes = memory.ToArray();
        if (bytes.Length == 0 || bytes.Length > 1_000_000 || bytes.Contains((byte)0))
            return null;
        try
        {
            var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes).Trim().TrimStart('﻿');
            if (text.Length == 0) return null;
            return JsonSerializer.Serialize(new
            {
                text,
                segments = new[] { new { page = 1, text, location = "local text" } }
            });
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private bool ContentUnderstandingConfigured() =>
        !string.IsNullOrWhiteSpace(configuration["CONTENT_UNDERSTANDING_ENDPOINT"]) &&
        !string.IsNullOrWhiteSpace(configuration["CONTENT_UNDERSTANDING_API_KEY"]);

    private async Task<string> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var http = httpFactory.CreateClient();
        http.Timeout = TimeSpan.FromMinutes(5);
        var endpoint = configuration["CONTENT_UNDERSTANDING_ENDPOINT"]!.TrimEnd('/');
        var analyze = endpoint.Contains("/analyzers/", StringComparison.OrdinalIgnoreCase)
            ? endpoint
            : endpoint + "/contentunderstanding/analyzers/prebuilt-document:analyze?api-version=2025-05-01-preview";
        await using var stream = await StoredFiles.OpenReadAsync(configuration["BLOB_CONNECTION_STRING"], path, cancellationToken);
        using var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Post, analyze);
        request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", configuration["CONTENT_UNDERSTANDING_API_KEY"]);
        request.Content = content;
        using var response = await http.SendAsync(request, cancellationToken);
        if ((int)response.StatusCode == 202 && response.Headers.TryGetValues("Operation-Location", out var locations))
            return ToReading(await PollAsync(http, locations.First(), cancellationToken));
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Content Understanding returned " + (int)response.StatusCode);
        return ToReading(body);
    }

    private async Task<string> PollAsync(HttpClient http, string operation, CancellationToken cancellationToken)
    {
        // Up to ten minutes: long documents take a while in standard mode.
        for (var attempt = 0; attempt < 300; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, operation);
            request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", configuration["CONTENT_UNDERSTANDING_API_KEY"]);
            using var response = await http.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("Content Understanding returned " + (int)response.StatusCode);
            using var document = JsonDocument.Parse(body);
            var status = document.RootElement.TryGetProperty("status", out var value) ? value.GetString() : null;
            if (string.Equals(status, "Failed", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Content Understanding failed.");
            if (string.Equals(status, "Succeeded", StringComparison.OrdinalIgnoreCase))
                return body;
        }
        throw new InvalidOperationException("Content Understanding did not finish.");
    }

    public static string ToReading(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement.TryGetProperty("result", out var result) ? result : document.RootElement;
            if (!root.TryGetProperty("contents", out var contents) || contents.ValueKind != JsonValueKind.Array) return body;
            var segments = new List<object>();
            var text = new StringBuilder();
            foreach (var content in contents.EnumerateArray())
            {
                if (content.TryGetProperty("markdown", out var markdown) && markdown.ValueKind == JsonValueKind.String)
                    text.AppendLine(markdown.GetString());
                if (!content.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array) continue;
                foreach (var page in pages.EnumerateArray())
                {
                    var pageNumber = page.TryGetProperty("pageNumber", out var number) && number.TryGetInt32(out var parsed) ? parsed : segments.Count + 1;
                    var words = new StringBuilder();
                    string? location = null;
                    if (page.TryGetProperty("words", out var wordList) && wordList.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var word in wordList.EnumerateArray())
                        {
                            if (word.TryGetProperty("content", out var wordText))
                                words.Append(wordText.GetString()).Append(' ');
                            if (location is null && word.TryGetProperty("source", out var source))
                                location = source.ValueKind == JsonValueKind.String ? source.GetString() : source.GetRawText();
                        }
                    }
                    var pageText = words.Length > 0
                        ? words.ToString().Trim()
                        : page.TryGetProperty("content", out var pageContent) && pageContent.ValueKind == JsonValueKind.String ? pageContent.GetString() ?? "" : "";
                    if (pageText.Length == 0) continue;
                    segments.Add(new { page = pageNumber, text = pageText, location });
                }
            }
            if (segments.Count == 0 && text.Length == 0) return body;
            return JsonSerializer.Serialize(new { text = text.ToString().Trim(), segments });
        }
        catch (JsonException)
        {
            return body;
        }
    }
}

/// <summary>
/// A file is gone: its fragments leave the index, and every form published to the organization is
/// rebuilt from the readings that are left. With no readings left, the generated records are removed.
/// </summary>
sealed class FileDeletedConsumer(EisenbergDb db, DocumentIndex index, ILogger<FileDeletedConsumer> logger) : IConsumer<FileDeleted>
{
    public async Task Consume(ConsumeContext<FileDeleted> context)
    {
        var message = context.Message;
        try
        {
            await index.DeleteAsync(message.FileId, context.CancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The records still have to follow the delete; a stale fragment only costs a search hit.
            logger.LogWarning(ex, "Removing the fragments of {FileId} from the index failed", message.FileId);
        }
        foreach (var request in await Rebuilds.ForOrganizationAsync(db, message.OrganizationId, context.CancellationToken))
            await context.Publish(request, context.CancellationToken);
        await db.SaveChangesAsync(context.CancellationToken);
    }
}
