using Eisenberg.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

/// <summary>File bytes in Azure Blob Storage.</summary>
public sealed class FileStore(IConfiguration configuration)
{
    private readonly string _connection = configuration["BLOB_CONNECTION_STRING"]!;

    public async Task<string> SaveAsync(Guid id, IFormFile file)
    {
        await using var stream = file.OpenReadStream();
        return await StoredFiles.SaveAsync(_connection, id, stream);
    }

    public Task DeleteAsync(string location) => StoredFiles.DeleteAsync(_connection, location);

    public async Task<Stream?> OpenAsync(string location, CancellationToken cancellationToken)
    {
        if (!await StoredFiles.ExistsAsync(_connection, location, cancellationToken))
            return null;
        return await StoredFiles.OpenReadAsync(_connection, location, cancellationToken);
    }
}
