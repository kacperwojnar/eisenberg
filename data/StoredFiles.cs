using Azure.Storage.Blobs;

namespace Eisenberg.Data;

/// <summary>
/// File bytes and run artifacts live in Azure Blob Storage, in the "files" container. A stored
/// location is "blob:{name}". BLOB_CONNECTION_STRING is checked when api and worker start.
/// </summary>
public static class StoredFiles
{
    private const string Container = "files";
    private const string Prefix = "blob:";

    public static Task<string> SaveAsync(string connectionString, Guid id, Stream content, CancellationToken cancellationToken = default) =>
        SaveAsync(connectionString, id.ToString(), content, cancellationToken);

    /// <summary>Saves under a relative name such as "runs/{run}/0001.jpg" and returns the stored location.</summary>
    public static async Task<string> SaveAsync(string connectionString, string name, Stream content, CancellationToken cancellationToken = default)
    {
        var relative = name.Replace('\\', '/').TrimStart('/');
        if (relative.Length == 0 || relative.Split('/').Any(part => part is "" or "." or ".."))
            throw new ArgumentException("The stored name is not a plain relative path.", nameof(name));

        var container = new BlobContainerClient(connectionString, Container);
        await container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        await container.GetBlobClient(relative).UploadAsync(content, overwrite: true, cancellationToken: cancellationToken);
        return Prefix + relative;
    }

    public static async Task<Stream> OpenReadAsync(string connectionString, string location, CancellationToken cancellationToken = default)
    {
        var memory = new MemoryStream();
        await Blob(connectionString, location).DownloadToAsync(memory, cancellationToken);
        memory.Position = 0;
        return memory;
    }

    public static async Task<bool> ExistsAsync(string connectionString, string location, CancellationToken cancellationToken = default) =>
        (await Blob(connectionString, location).ExistsAsync(cancellationToken)).Value;

    public static async Task DeleteAsync(string connectionString, string location, CancellationToken cancellationToken = default) =>
        await Blob(connectionString, location).DeleteIfExistsAsync(cancellationToken: cancellationToken);

    private static BlobClient Blob(string connectionString, string location)
    {
        if (!location.StartsWith(Prefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"\"{location}\" is not a Blob Storage location.");
        return new BlobContainerClient(connectionString, Container).GetBlobClient(location[Prefix.Length..]);
    }
}
