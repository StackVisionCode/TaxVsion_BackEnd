using TaxVision.Campaigns.Domain.Offices;

namespace TaxVision.Campaigns.Tests.Domain;

/// <summary>Copia local del perfil de la oficina para el pie y el Reply-To de las campañas.</summary>
public sealed class OfficeFooterRefTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);

    private readonly OfficeFooterRef _office = OfficeFooterRef.Create(Guid.NewGuid());

    // La copia anterior a ReplyToEmail ya tenía la versión vigente: sin esto, reanunciar no la completaba.
    [Fact]
    public void Announcing_the_same_profile_again_fills_the_missing_reply_to()
    {
        _office.Apply(3, "Smith Tax", "1 Main St", Now);

        Assert.True(_office.Apply(3, "Smith Tax", "1 Main St", Now.AddDays(1), "office@smith.test"));
        Assert.Equal("office@smith.test", _office.ReplyToEmail);
    }

    [Fact]
    public void Announcing_the_same_data_again_changes_nothing()
    {
        _office.Apply(3, "Smith Tax", "1 Main St", Now, "office@smith.test");

        Assert.False(_office.Apply(3, "Smith Tax", "1 Main St", Now.AddDays(1), "office@smith.test"));
        Assert.Equal(Now, _office.UpdatedAtUtc);
    }

    [Fact]
    public void An_older_profile_never_overwrites_the_current_one()
    {
        _office.Apply(3, "Smith Tax", "1 Main St", Now, "office@smith.test");

        Assert.False(_office.Apply(2, "Old name", "Old address", Now.AddDays(1), "old@smith.test"));
        Assert.Equal("office@smith.test", _office.ReplyToEmail);
    }
}
