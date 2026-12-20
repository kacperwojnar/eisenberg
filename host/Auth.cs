using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

/// <summary>
/// Who is calling. A bearer token from Microsoft Entra External ID is required, and its email must
/// belong to a user. The API refuses to start without ENTRA_TENANT_ID and ENTRA_API_CLIENT_ID.
/// </summary>
public static class Auth
{
    private static readonly string[] Open = ["/auth", "/health"];

    public static AppUser Current(HttpContext http) => (AppUser)http.Items["user"]!;

    public static bool IsAdmin(HttpContext http) => Current(http).Role == "admin";

    public static bool IsUser(HttpContext http) => Current(http).Role == "user";

    public static string NormalizeEmail(string? email) => (email ?? "").Trim().ToLowerInvariant();

    public static void UseEisenbergAuth(this WebApplication app, bool directory = true) => app.Use(async (context, next) =>
    {
        if (HttpMethods.IsOptions(context.Request.Method) || Open.Any(path => context.Request.Path.StartsWithSegments(path)))
        {
            await next();
            return;
        }
        var config = context.RequestServices.GetRequiredService<IConfiguration>();
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            await Refuse(context, StatusCodes.Status401Unauthorized, "Sign in.");
            return;
        }
        AppUser? user;
        if (directory)
        {
            var db = context.RequestServices.GetRequiredService<IdentityDb>();
            var email = await EntraTokens.EmailAsync(header["Bearer ".Length..].Trim(), config["ENTRA_TENANT_ID"]!, config["ENTRA_API_CLIENT_ID"]!, context.RequestAborted);
            if (email is null)
            {
                await Refuse(context, StatusCodes.Status401Unauthorized, "The sign-in token was rejected or has expired. Sign in again.");
                return;
            }
            var normalized = NormalizeEmail(email);
            user = await db.Users.Include(u => u.Memberships).SingleOrDefaultAsync(u => u.Email.ToLower() == normalized, context.RequestAborted);
            if (user is null)
            {
                await Refuse(context, StatusCodes.Status403Forbidden, "This account is not a user of eisenberg. Ask an admin to add it.");
                return;
            }
            if (user.Disabled)
            {
                await Refuse(context, StatusCodes.Status403Forbidden, "This account is disabled. Ask an admin to enable it.");
                return;
            }
        }
        else
        {
            var loaded = await LoadFromIdentity(context, config, header);
            if (loaded is null) return;
            user = loaded;
        }
        context.Items["user"] = user;
        await next();
    });

    private static async Task<AppUser?> LoadFromIdentity(HttpContext context, IConfiguration config, string header)
    {
        var identity = (config["IDENTITY_URL"] ?? "http://identity:5101").TrimEnd('/');
        var http = context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, identity + "/me");
        request.Headers.TryAddWithoutValidation("Authorization", header);
        var correlation = context.Request.Headers["X-Correlation-Id"].ToString();
        if (!string.IsNullOrWhiteSpace(correlation))
            request.Headers.TryAddWithoutValidation("X-Correlation-Id", correlation);
        var traceParent = TraceScope.TraceParent;
        if (!string.IsNullOrWhiteSpace(traceParent))
            request.Headers.TryAddWithoutValidation("traceparent", traceParent);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, context.RequestAborted);
        }
        catch (Exception)
        {
            await Refuse(context, StatusCodes.Status503ServiceUnavailable, "The identity service is not reachable.");
            return null;
        }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(context.RequestAborted);
            if (!response.IsSuccessStatusCode)
            {
                await Refuse(context, (int)response.StatusCode, string.IsNullOrWhiteSpace(text) ? "Sign in." : text);
                return null;
            }
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            var user = new AppUser
            {
                Id = root.GetProperty("id").GetGuid(),
                Email = root.GetProperty("email").GetString() ?? "",
                Role = root.GetProperty("role").GetString() ?? "user"
            };
            if (root.TryGetProperty("memberships", out var memberships) && memberships.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in memberships.EnumerateArray())
                {
                    user.Memberships.Add(new Membership
                    {
                        UserId = user.Id,
                        OrganizationId = row.GetProperty("organizationId").GetGuid(),
                        CanUpload = !row.TryGetProperty("canUpload", out var upload) || upload.GetBoolean(),
                        CanEdit = !row.TryGetProperty("canEdit", out var edit) || edit.GetBoolean(),
                        CanFill = !row.TryGetProperty("canFill", out var fill) || fill.GetBoolean()
                    });
                }
            }
            return user;
        }
    }

    private static async Task Refuse(HttpContext context, int status, string text)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync(text);
    }
}

static class EntraTokens
{
    private static readonly HttpClient Http = new();
    private static readonly Lock Gate = new();
    private static ConfigurationManager<OpenIdConnectConfiguration>? _configuration;
    private static string? _authority;

    public static async Task<string?> EmailAsync(string token, string tenant, string clientId, CancellationToken cancellationToken)
    {
        var authority = $"https://{tenant}.ciamlogin.com/{tenant}/v2.0";
        ConfigurationManager<OpenIdConnectConfiguration> manager;
        lock (Gate)
        {
            if (_configuration is null || _authority != authority)
            {
                _authority = authority;
                _configuration = new ConfigurationManager<OpenIdConnectConfiguration>(
                    authority + "/.well-known/openid-configuration",
                    new OpenIdConnectConfigurationRetriever(),
                    new HttpDocumentRetriever(Http));
            }
            manager = _configuration;
        }
        OpenIdConnectConfiguration configuration;
        try
        {
            configuration = await manager.GetConfigurationAsync(cancellationToken);
        }
        catch (Exception)
        {
            return null;
        }
        // Keep the token's own claim names, so "email" stays "email" instead of the long SOAP-era name.
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        try
        {
            var principal = handler.ValidateToken(token, new TokenValidationParameters
            {
                ValidIssuer = configuration.Issuer,
                // The website signs in with the same app registration, so its id token names the client id;
                // an access token for an exposed API names api://{client id}.
                ValidAudiences = [clientId, $"api://{clientId}"],
                IssuerSigningKeys = configuration.SigningKeys,
                ClockSkew = TimeSpan.FromMinutes(2)
            }, out _);
            return principal.FindFirst("email")?.Value
                ?? principal.FindFirst("emails")?.Value
                ?? principal.FindFirst("preferred_username")?.Value;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
