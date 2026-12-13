using System.Net;
using BuildingBlocks.Infrastructure.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Sms.Application;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Domain.Providers;
using TaxVision.Sms.Infrastructure.Providers;
using TaxVision.Sms.Infrastructure.Providers.Infobip;
using TaxVision.Sms.Infrastructure.Providers.Twilio;
using TaxVision.Sms.Tests.Fakes;

namespace TaxVision.Sms.Tests.Providers;

// CA-05 (D-88): el número de códigos se guarda junto al proveedor y los adapters lo usan solo cuando se les pide.
public sealed class SmsCodeLineProviderTests
{
    private const string Shared = "+15550001111";
    private const string Codes = "+15550009999";

    private sealed class CapturingHandler(string response, HttpStatusCode status = HttpStatusCode.OK)
        : HttpMessageHandler
    {
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Content is not null)
                LastBody = await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(response) };
        }
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler);
    }

    private static TwilioSmsProvider Twilio(HttpMessageHandler handler, string? codes = Codes) =>
        new(
            new SingleClientFactory(handler),
            Options.Create(
                new SmsProvidersOptions
                {
                    Providers =
                    {
                        ["twilio"] = new SmsProviderConfig
                        {
                            BaseUrl = "https://api.twilio.test",
                            SenderId = Shared,
                            CodesSenderId = codes,
                            Auth = new SmsAuthConfig { Type = "basic", Credential = "AC123:token" },
                        },
                    },
                }
            ),
            new HttpResiliencePipelineRegistry(),
            NullLogger<TwilioSmsProvider>.Instance
        );

    private static InfobipSmsProvider Infobip(HttpMessageHandler handler) =>
        new(
            new SingleClientFactory(handler),
            Options.Create(
                new SmsProvidersOptions
                {
                    Providers =
                    {
                        ["infobip"] = new SmsProviderConfig
                        {
                            BaseUrl = "https://vyg8je.api.infobip.test",
                            SendPath = "/sms/2/text/advanced",
                            SenderId = "15550001111",
                            CodesSenderId = "15550009999",
                            Auth = new SmsAuthConfig { Type = "app", Credential = "key" },
                        },
                    },
                }
            ),
            new HttpResiliencePipelineRegistry(),
            NullLogger<InfobipSmsProvider>.Instance
        );

    private static SmsSendRequest Send(string? senderId) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "+18095550000", "hola", [], "corr", "idem", null, senderId);

    private const string TwilioAccepted = "{\"sid\":\"SM1\",\"status\":\"queued\",\"error_code\":null}";

    [Fact]
    public async Task Twilio_sends_from_the_number_the_request_asks_for()
    {
        var handler = new CapturingHandler(TwilioAccepted, HttpStatusCode.Created);

        await Twilio(handler).SendAsync(Send(Codes));

        Assert.Contains("From=%2B15550009999", handler.LastBody);
    }

    [Fact]
    public async Task Twilio_without_a_requested_number_sends_from_the_shared_number()
    {
        var handler = new CapturingHandler(TwilioAccepted, HttpStatusCode.Created);

        await Twilio(handler).SendAsync(Send(null));

        Assert.Contains("From=%2B15550001111", handler.LastBody);
    }

    [Theory]
    [InlineData("%2B15550009999", true)]
    [InlineData("%2B15550001111", false)]
    public void Twilio_tells_when_a_reply_reached_the_code_number(string to, bool expected)
    {
        var result = Twilio(new CapturingHandler(TwilioAccepted))
            .ParseInbound($"From=%2B18095551234&To={to}&Body=STOP&MessageSid=SM9");

        Assert.Equal(expected, result.Value.ToCodeLine);
    }

    [Fact]
    public void Twilio_without_a_code_number_never_marks_a_reply_as_code_line()
    {
        var result = Twilio(new CapturingHandler(TwilioAccepted), codes: null)
            .ParseInbound("From=%2B18095551234&To=%2B15550009999&Body=STOP&MessageSid=SM9");

        Assert.False(result.Value.ToCodeLine);
    }

    [Fact]
    public async Task Infobip_sends_from_the_requested_number_and_reads_replies_to_it()
    {
        var handler = new CapturingHandler(
            "{\"messages\":[{\"to\":\"+18095550000\",\"status\":{\"groupId\":1,\"groupName\":\"PENDING\",\"name\":\"PENDING_ACCEPTED\"},\"messageId\":\"ibx-1\"}]}"
        );
        var provider = Infobip(handler);

        await provider.SendAsync(Send("15550009999"));
        var inbound = provider.ParseInbound(
            "{\"results\":[{\"from\":\"+18095551234\",\"to\":\"15550009999\",\"text\":\"STOP\",\"messageId\":\"mo-1\"}]}"
        );

        Assert.Contains("\"from\":\"15550009999\"", handler.LastBody);
        Assert.True(inbound.Value.ToCodeLine);
    }

    [Fact]
    public void Every_console_provider_has_an_optional_code_number_field()
    {
        Assert.All(
            SmsProviderDefinitions.All,
            definition =>
            {
                var field = definition.Find(SmsProviderFields.CodesSenderId);
                Assert.NotNull(field);
                Assert.False(field.Required);
                Assert.False(field.IsSecret);
            }
        );
    }

    [Fact]
    public void Router_offers_the_code_line_only_for_providers_with_a_code_number()
    {
        var twilio = new FakeSmsProvider { Code = "twilio" };
        var infobip = new FakeSmsProvider { Code = "infobip" };
        var router = new SmsProviderRouter(
            new MapSmsAdapterFactory(
                new Dictionary<string, ISmsProvider> { ["twilio"] = twilio, ["infobip"] = infobip }
            ),
            Options.Create(new SmsOptions { ProviderOrder = ["infobip", "twilio"] }),
            code => code == "twilio" ? Codes : null
        );

        var route = Assert.Single(router.ResolveCodeLine());

        Assert.Same(twilio, route.Provider);
        Assert.Equal(Codes, route.SenderId);
    }
}
