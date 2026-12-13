using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Documents.Infrastructure.Rendering;
using Xunit;

namespace TaxVision.Documents.Tests.Integration;

/// <summary>
/// SP-08 con Chromium real: aunque una plantilla dejara pasar HTML, el navegador que imprime el PDF no
/// puede pedir nada a la red (servicios internos incluidos) ni ejecutar scripts.
/// </summary>
public sealed class PdfNetworkIsolationIntegrationTests
{
    [Fact]
    public async Task Pdf_engine_does_not_reach_the_network()
    {
        using var beacon = Beacon.Start();
        var html = $"""
            <!DOCTYPE html><html><head><link rel="stylesheet" href="{beacon.Url}css"></head>
            <body><img src="{beacon.Url}img.png"><iframe src="{beacon.Url}frame"></iframe><p>ok</p></body></html>
            """;

        await using var converter = NewConverter();
        var result = await converter.ConvertAsync(html);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, beacon.Hits);
    }

    [Fact]
    public async Task Pdf_engine_does_not_run_scripts()
    {
        using var beacon = Beacon.Start();
        var html = $"""
            <!DOCTYPE html><html><head></head><body>
            <script>var i = new Image(); i.src = "{beacon.Url}js";</script><p>ok</p></body></html>
            """;

        await using var converter = NewConverter();
        var result = await converter.ConvertAsync(html);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, beacon.Hits);
    }

    private static PlaywrightHtmlToPdfConverter NewConverter() =>
        new(Options.Create(new DocumentsPdfOptions()), NullLogger<PlaywrightHtmlToPdfConverter>.Instance);

    /// <summary>Servidor HTTP mínimo que cuenta cada petición que le llega.</summary>
    private sealed class Beacon : IDisposable
    {
        private readonly HttpListener _listener = new();
        private int _hits;

        public string Url { get; private init; } = "";
        public int Hits => Volatile.Read(ref _hits);

        public static Beacon Start()
        {
            var port = FreePort();
            var beacon = new Beacon { Url = $"http://127.0.0.1:{port}/" };
            beacon._listener.Prefixes.Add(beacon.Url);
            beacon._listener.Start();
            _ = beacon.ServeAsync();
            return beacon;
        }

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync();
                }
                catch (Exception)
                {
                    return;
                }

                Interlocked.Increment(ref _hits);
                var body = Encoding.UTF8.GetBytes("x");
                ctx.Response.OutputStream.Write(body);
                ctx.Response.Close();
            }
        }

        private static int FreePort()
        {
            var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            var port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            return port;
        }

        public void Dispose() => _listener.Close();
    }
}
