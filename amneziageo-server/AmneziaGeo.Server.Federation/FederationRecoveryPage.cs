using System.Security.Cryptography;
using System.Text;

namespace AmneziaGeo.Server.Api.Federation;

internal static class FederationRecoveryPage
{
    private static readonly (string Html, string Policy) Page = Load();

    internal static IResult Write(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.IsHttps)
        {
            return Results.NotFound();
        }

        http.Response.Headers["Content-Security-Policy"] = Page.Policy;
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers["X-Frame-Options"] = "DENY";
        return Results.Content(Page.Html, "text/html", Encoding.UTF8);
    }

    private static (string Html, string Policy) Load()
    {
        var styles = Read("FederationRecoveryPage.css");
        var script = Read("FederationRecoveryPage.js");
        var html = Read("FederationRecoveryPage.html")
            .Replace("{{deviceStyles}}", styles, StringComparison.Ordinal)
            .Replace("{{deviceScript}}", script, StringComparison.Ordinal);
        var policy = "default-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'; connect-src 'self'; "
            + "style-src " + Hash(styles) + "; script-src " + Hash(script);
        return (html, policy);
    }

    private static string Read(string name)
    {
        using var stream = typeof(FederationRecoveryPage).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("The recovery page resource is missing: " + name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    private static string Hash(string content) => "'sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(content))) + "'";
}
