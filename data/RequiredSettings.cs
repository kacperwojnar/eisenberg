using Microsoft.Extensions.Configuration;

namespace Eisenberg.Data;

/// <summary>
/// The settings a process cannot run without. Every service is a real dependency: there is no local
/// stand-in, so a missing value stops the process at start with the full list of what is missing.
/// </summary>
public static class RequiredSettings
{
    public static void Check(IConfiguration configuration, string process, params string[] names)
    {
        var missing = names.Where(name => string.IsNullOrWhiteSpace(configuration[name])).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException($"{process} cannot start. Empty settings: {string.Join(", ", missing)}.");
    }
}
