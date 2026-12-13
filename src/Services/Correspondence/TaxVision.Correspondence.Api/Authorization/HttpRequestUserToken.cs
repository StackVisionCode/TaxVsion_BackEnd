using TaxVision.Correspondence.Application.Abstractions;

namespace TaxVision.Correspondence.Api.Authorization;

/// <summary>Bearer del pedido HTTP en curso (mismo criterio que Notification y FinancialInsights).</summary>
internal sealed class HttpRequestUserToken(IHttpContextAccessor accessor) : IRequestUserToken
{
    private const string Prefix = "Bearer ";

    public string? Current
    {
        get
        {
            var header = accessor.HttpContext?.Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(header) || !header.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                return null;
            return header[Prefix.Length..].Trim();
        }
    }
}
