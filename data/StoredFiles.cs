using Azure.Storage.Blobs;

namespace Eisenberg.Data;

/// <summary>
/// File bytes: Azure Blob Storage when a connection string is set, otherwise a local folder. A stored
/// location is either "blob:{name}" or a local path, so a row keeps working when the other service reads it.
/// </summary>
public static class StoredFiles
{
    private const string Container = "files";

    /// <summary>
    /// The local folder for bytes while Blob is not connected: FILE_STORAGE_ROOT, or data/files at the
    /// repository root when api and worker run with dotnet run from their own folders.
    /// </summary>
    public static string Root(string? configured) =>
        Path.GetFullPath(string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Directory.GetCurrentDirectory(), "..", "data", "files")
            : configured);

    public static Task<string> SaveAsync(string? connectionString, string root, Guid id, Stream content, CancellationToken cancellationToken = default) =>
        SaveAsync(connectionString, root, id.ToString(), content, cancellationToken);

    /// <summary>Saves under a relative name such as "runs/{run}/0001.jpg" and returns the stored location.</summary>
    public static async Task<string> SaveAsync(string? connectionString, string root, string name, Stream content, CancellationToken cancellationToken = default)
    {
        var relative = name.Replace('\\', '/').TrimStart('/');
        if (relative.Length == 0 || relative.Split('/').Any(part => part is "" or "." or ".."))
            throw new ArgumentException("The stored name is not a plain relative path.", nameof(name));

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            var path = Path.GetFullPath(Path.Combine(root, relative));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var file = File.Create(path);
            await content.CopyToAsync(file, cancellationToken);
            return path;
        }

        var container = new BlobContainerClient(connectionString, Container);
        await container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        await container.GetBlobClient(relative).UploadAsync(content, overwrite: true, cancellationToken: cancellationToken);
        return "blob:" + relative;
    }

    public static bool IsBlob(string location) => location.StartsWith("blob:", StringComparison.Ordinal);

    public static async Task<Stream> OpenReadAsync(string? connectionString, string location, CancellationToken cancellationToken = default)
    {
        if (!IsBlob(location))
            return File.OpenRead(location);
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("The file is in Blob Storage, but BLOB_CONNECTION_STRING is empty.");

        var container = new BlobContainerClient(connectionString, Container);
        var memory = new MemoryStream();
        await container.GetBlobClient(location["blob:".Length..]).DownloadToAsync(memory, cancellationToken);
        memory.Position = 0;
        return memory;
    }

    public static async Task<bool> ExistsAsync(string? connectionString, string location, CancellationToken cancellationToken = default)
    {
        if (!IsBlob(location))
            return File.Exists(location);
        if (string.IsNullOrWhiteSpace(connectionString))
            return false;
        var container = new BlobContainerClient(connectionString, Container);
        return (await container.GetBlobClient(location["blob:".Length..]).ExistsAsync(cancellationToken)).Value;
    }

    public static async Task DeleteAsync(string? connectionString, string location, CancellationToken cancellationToken = default)
    {
        if (!IsBlob(location))
        {
            if (File.Exists(location)) File.Delete(location);
            return;
        }

        if (string.IsNullOrWhiteSpace(connectionString)) return;
        var container = new BlobContainerClient(connectionString, Container);
        await container.GetBlobClient(location["blob:".Length..]).DeleteIfExistsAsync(cancellationToken: cancellationToken);
    }
}
