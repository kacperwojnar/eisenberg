using System.IdentityModel.Tokens.Jwt;
using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

/// <summary>
/// Who is calling. With both Entra values set, a bearer token from Microsoft Entra External ID is required
/// and its email must belong to a user. Otherwise, and only while DEVELOPMENT_AUTH is true, the
/// X-Dev-User header selects the seeded admin or the seeded user.
/// </summary>
static class Auth
{
    private static readonly string[] Open = ["/auth", "/health"];

    public static AppUser Current(HttpContext http) => (AppUser)http.Items["user"]!;

    public static bool IsAdmin(HttpContext http) => Current(http).Role == "admin";

    public static bool IsUser(HttpContext http) => Current(http).Role == "user";

    public static bool DevelopmentEnabled(IConfiguration config) =>
        string.Equals(config["DEVELOPMENT_AUTH"], "true", StringComparison.OrdinalIgnoreCase);

    public static string NormalizeEmail(string? email) => (email ?? "").Trim().ToLowerInvariant();

    public static void UseEisenbergAuth(this WebApplication app) => app.Use(async (context, next) =>
    {
        if (HttpMethods.IsOptions(context.Request.Method) || Open.Any(path => context.Request.Path.StartsWithSegments(path)))
        {
            await next();
            return;
        }
        var config = context.RequestServices.GetRequiredService<IConfiguration>();
        var tenant = config["ENTRA_TENANT_ID"];
        var clientId = config["ENTRA_API_CLIENT_ID"];
        var db = context.RequestServices.GetRequiredService<EisenbergDb>();
        if (!string.IsNullOrWhiteSpace(tenant) && !string.IsNullOrWhiteSpace(clientId))
        {
            var header = context.Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                await Refuse(context, StatusCodes.Status401Unauthorized, "Sign in.");
                return;
            }
            var email = await EntraTokens.EmailAsync(header["Bearer ".Length..].Trim(), tenant, clientId, context.RequestAborted);
            if (email is null)
            {
                await Refuse(context, StatusCodes.Status401Unauthorized, "The sign-in token was rejected or has expired. Sign in again.");
                return;
            }
            var normalized = NormalizeEmail(email);
            var user = await db.Users.Include(u => u.Memberships).SingleOrDefaultAsync(u => u.Email.ToLower() == normalized, context.RequestAborted);
            if (user is null)
            {
                await Refuse(context, StatusCodes.Status403Forbidden, "This account is not a user of eisenberg. Ask an admin to add it.");
                return;
            }
            context.Items["user"] = user;
            await next();
            return;
        }

        if (!DevelopmentEnabled(config))
        {
            await Refuse(context, StatusCodes.Status401Unauthorized, "Entra External ID is not connected, and development login is off.");
            return;
        }
        var devEmail = context.Request.Headers["X-Dev-User"].ToString() switch
        {
            "admin" => Seed.AdminEmail,
            "user" => Seed.UserEmail,
            _ => null
        };
        if (devEmail is null)
        {
            await Refuse(context, StatusCodes.Status401Unauthorized, "Select the seeded admin or user.");
            return;
        }
        var devUser = await db.Users.Include(u => u.Memberships).SingleOrDefaultAsync(u => u.Email == devEmail, context.RequestAborted);
        if (devUser is null)
        {
            await Refuse(context, StatusCodes.Status401Unauthorized, "The seeded account is missing. Restart the API to seed it again.");
            return;
        }
        context.Items["user"] = devUser;
        await next();
    });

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
