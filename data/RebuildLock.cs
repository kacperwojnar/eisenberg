namespace Eisenberg.Data;

/// <summary>
/// A rebuild of one organization and one model takes a Postgres advisory lock for that pair.
/// Two organizations can rebuild at the same time. The same pair still runs one at a time.
/// </summary>
public static class RebuildLock
{
    public static long Key(Guid organizationId, Guid modelId)
    {
        var left = organizationId.ToByteArray();
        var right = modelId.ToByteArray();
        unchecked
        {
            long hash = 17;
            for (var i = 0; i < 16; i++)
                hash = hash * 31 + left[i] + right[i];
            return hash == long.MinValue ? 1 : hash;
        }
    }
}
