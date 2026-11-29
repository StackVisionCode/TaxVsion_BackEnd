using TaxVision.Tenant.Domain.ValueObjects;

namespace TaxVision.Tenant.Tests.Domain;

// i18n: los límites del perfil viajan en `params`; el mensaje no cambia.
public sealed class TenantProfileErrorsTests
{
    [Fact]
    public void RetentionYears_sends_its_range()
    {
        Assert.Equal("Retention must be between 3 and 20 years.", RecordRetentionYears.OutOfRange.Message);
        Assert.Equal(3, RecordRetentionYears.OutOfRange.Params?["min"]);
        Assert.Equal(20, RecordRetentionYears.OutOfRange.Params?["max"]);
    }

    [Fact]
    public void Address_sends_its_three_limits()
    {
        var error = OfficeAddress.TooLong;

        Assert.Equal(200, error.Params?["lineMaxLength"]);
        Assert.Equal(100, error.Params?["cityMaxLength"]);
        Assert.Equal(60, error.Params?["countryMaxLength"]);
    }

    [Fact]
    public void Closures_send_the_maximum()
    {
        Assert.Equal("An office can list up to 60 closures.", OfficeClosures.TooMany.Message);
        Assert.Equal(60, OfficeClosures.TooMany.Params?["maxCount"]);
    }

    [Fact]
    public void Names_send_their_maximum_length()
    {
        Assert.Equal(200, DoingBusinessAsName.TooLong.Params?["maxLength"]);
        Assert.Equal(200, OfficeLegalName.TooLong.Params?["maxLength"]);
    }
}
