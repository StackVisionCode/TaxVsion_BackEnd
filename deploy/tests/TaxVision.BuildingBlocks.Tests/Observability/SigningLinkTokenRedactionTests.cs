using BuildingBlocks.Web.Observability;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Observability;

/// <summary>SP-19 (D-98): el token de un enlace de firma no queda escrito en los logs.</summary>
public sealed class SigningLinkTokenRedactionTests
{
    private const string Token = "eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiIxIn0.c2lnbmF0dXJl";

    [Theory]
    [InlineData("/signature/public/" + Token, "/signature/public/***")]
    [InlineData("/signature/public/" + Token + "/verify-audit", "/signature/public/***/verify-audit")]
    [InlineData("/sign/" + Token, "/sign/***")]
    [InlineData("/verify/" + Token, "/verify/***")]
    [InlineData(
        "http://signature-service:8080/signature/public/" + Token + "/document?page=1",
        "http://signature-service:8080/signature/public/***/document?page=1"
    )]
    public void Signing_link_tokens_are_masked(string path, string expected)
    {
        var rendered = Render("HTTP {RequestMethod} {RequestPath} responded", "GET", path);

        Assert.DoesNotContain(Token, rendered);
        Assert.Contains(expected, rendered);
    }

    [Theory]
    [InlineData("/clients/42/documents")]
    [InlineData("/auth/verify-email")]
    [InlineData("/signature/requests/0b6f0c3e-4b7a-4c1e-9d55-2a1f0c3e4b7a")]
    public void Other_paths_stay_as_they_are(string path)
    {
        Assert.Contains(path, Render("HTTP {RequestMethod} {RequestPath} responded", "GET", path));
    }

    private static string Render(string template, params object[] values)
    {
        var sink = new CollectingSink();
        using (var logger = new LoggerConfiguration().RedactSigningLinkTokens().WriteTo.Sink(sink).CreateLogger())
            logger.Information(template, values);
        return Assert.Single(sink.Events).RenderMessage();
    }

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
