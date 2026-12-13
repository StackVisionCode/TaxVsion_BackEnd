using BuildingBlocks.Platform;

namespace TaxVision.Scribe.Tests;

/// <summary>Marca de plataforma fija para los tests (en producción sale de Tenant).</summary>
internal static class TestPlatform
{
    public static IPlatformSettings Settings { get; } = new Fixed();

    /// <summary>La misma marca con una dirección postal configurada.</summary>
    public static IPlatformSettings With(PlatformPostalAddress address) =>
        new WithAddress(Settings.Current with { Contact = new PlatformContactInfo(null, null, address) });

    private sealed class WithAddress(PlatformSettingsSnapshot current) : IPlatformSettings
    {
        public PlatformSettingsSnapshot Current { get; } = current;
    }

    private sealed class Fixed : IPlatformSettings
    {
        public PlatformSettingsSnapshot Current { get; } =
            new(
                1,
                "TaxOffix",
                "TaxOffix LLC",
                "taxoffix.io",
                "api.taxoffix.io",
                "support@taxoffix.io",
                "billing@taxoffix.io"
            );
    }
}
