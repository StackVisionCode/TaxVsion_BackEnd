using TaxVision.Sms.Domain.Messages;

namespace TaxVision.Sms.Tests.Domain;

/// <summary>Segmentos como los cobra el proveedor: GSM-7 160/153 (el escape cuenta doble) y UCS-2 70/67.</summary>
public sealed class SmsSegmentsTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(160, 1)]
    [InlineData(161, 2)]
    [InlineData(306, 2)]
    [InlineData(307, 3)]
    public void Gsm_text_uses_160_then_153_per_segment(int length, int segments) =>
        Assert.Equal(segments, SmsSegments.Count(new string('a', length)));

    [Fact]
    public void Extension_characters_take_two_septets() =>
        // 80 euros = 160 septetos: cabe justo en uno; uno más pasa a dos.
        Assert.Equal((1, 2), (SmsSegments.Count(new string('€', 80)), SmsSegments.Count(new string('€', 81))));

    [Fact]
    public void Spanish_letters_of_the_gsm_table_stay_in_gsm() =>
        Assert.Equal(1, SmsSegments.Count(new string('ñ', 160)));

    [Theory]
    [InlineData(70, 1)]
    [InlineData(71, 2)]
    [InlineData(134, 2)]
    [InlineData(135, 3)]
    public void Unicode_text_uses_70_then_67_per_segment(int length, int segments) =>
        Assert.Equal(segments, SmsSegments.Count("á" + new string('a', length - 1)));

    [Fact]
    public void An_emoji_counts_two_ucs2_units() =>
        // 35 emojis = 70 unidades UTF-16: un segmento; 36, dos.
        Assert.Equal(
            (1, 2),
            (
                SmsSegments.Count(string.Concat(Enumerable.Repeat("😀", 35))),
                SmsSegments.Count(string.Concat(Enumerable.Repeat("😀", 36)))
            )
        );
}
