using BuildingBlocks.Web.Observability;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Observability;

/// <summary>Nada de lo que abre un enlace compartido queda escrito en los logs.</summary>
public sealed class ShareLinkSecretRedactionTests
{
    [Theory]
    [InlineData("/storage/public/tok-1", "/storage/public/***")]
    [InlineData("/storage/public/tok-1/unlock", "/storage/public/***/unlock")]
    [InlineData(
        "http://localhost:5330/storage/public/tok-1/folder?email=a%40b.com&grant=tok-1&unlock=17.tok-1&folderId=9",
        "http://localhost:5330/storage/public/***/folder?email=***&grant=***&unlock=***&folderId=9"
    )]
    [InlineData("http://h/storage/public/tok-1?password=tok-1", "http://h/storage/public/***?password=***")]
    public void Share_link_secrets_are_masked(string path, string expected)
    {
        var rendered = Render(path);

        Assert.DoesNotContain("tok-1", rendered);
        Assert.DoesNotContain("a%40b.com", rendered);
        Assert.Contains(expected, rendered);
    }

    [Theory]
    [InlineData("/storage/files/42?email=x")]
    [InlineData("/auth/password/forgot")]
    public void Other_paths_stay_as_they_are(string path) => Assert.Contains(path, Render(path));

    private static string Render(string path)
    {
        var sink = new CollectingSink();
        using (var logger = new LoggerConfiguration().RedactShareLinkSecrets().WriteTo.Sink(sink).CreateLogger())
            logger.Information("Proxying to {targetUrl}", path);
        return Assert.Single(sink.Events).RenderMessage();
    }

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
