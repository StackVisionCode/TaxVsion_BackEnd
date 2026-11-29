using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Results;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Results;

// Datos del mensaje en `params`: opcionales, aditivos y fuera de la igualdad del record.
public sealed class ErrorParamsTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private sealed record ErrorDto(string? Code, string? Message);

    [Fact]
    public void An_error_without_params_serializes_exactly_as_before()
    {
        var json = JsonSerializer.Serialize(new Error("Test.Failed", "Nope."), Web);

        Assert.Equal("{\"code\":\"Test.Failed\",\"message\":\"Nope.\"}", json);
    }

    [Fact]
    public void An_error_with_params_adds_the_params_object()
    {
        var error = new Error("Task.TooManyChildren", "A task cannot have more than 20 direct subtasks.").WithParams(
            ("max", 20)
        );

        var json = JsonSerializer.Serialize(error, Web);

        Assert.Equal(
            "{\"code\":\"Task.TooManyChildren\",\"message\":\"A task cannot have more than 20 direct subtasks.\","
                + "\"params\":{\"max\":20}}",
            json
        );
    }

    [Fact]
    public void WithParams_keeps_code_message_and_the_other_optional_fields()
    {
        var error = new Error("Test.Throttled", "Wait.") { Reason = "why" }
            .WithRetryAfter(TimeSpan.FromSeconds(3))
            .WithParams(("deficitMicros", 1500L), ("currency", "USD"));

        Assert.Equal("Test.Throttled", error.Code);
        Assert.Equal("Wait.", error.Message);
        Assert.Equal("why", error.Reason);
        Assert.Equal(3, error.RetryAfterSeconds);
        Assert.Equal(1500L, error.Params!["deficitMicros"]);
        Assert.Equal("USD", error.Params["currency"]);
    }

    [Fact]
    public void Two_errors_with_the_same_params_are_equal()
    {
        var first = new Error("Task.TooManyChildren", "Too many.").WithParams(("max", 20));
        var second = new Error("Task.TooManyChildren", "Too many.").WithParams(("max", 20));

        Assert.Equal(first, second);
        Assert.True(first == second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void Params_do_not_take_part_in_equality()
    {
        var plain = new Error("Task.TooManyChildren", "Too many.");
        var withParams = plain.WithParams(("max", 20));

        Assert.True(plain == withParams);
        Assert.Equal(plain.GetHashCode(), withParams.GetHashCode());
    }

    [Fact]
    public void The_other_members_still_take_part_in_equality()
    {
        var error = new Error("Test.Failed", "Nope.");

        Assert.NotEqual(error, new Error("Test.Failed", "Other."));
        Assert.NotEqual(error, new Error("Test.Other", "Nope."));
        Assert.NotEqual(error, error with { Reason = "why" });
        Assert.NotEqual(error, error.WithRetryAfter(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Error_None_is_untouched()
    {
        Assert.Null(Error.None.Params);
        Assert.Equal(new Error(string.Empty, string.Empty), Error.None);
        Assert.True(Result.Success().IsSuccess);
        Assert.Equal("{\"code\":\"\",\"message\":\"\"}", JsonSerializer.Serialize(Error.None, Web));
    }

    [Fact]
    public void A_failure_result_accepts_an_error_with_params()
    {
        var result = Result.Failure(new Error("Task.TooManyChildren", "Too many.").WithParams(("max", 20)));

        Assert.True(result.IsFailure);
        Assert.True(result.Error == new Error("Task.TooManyChildren", "Too many."));
    }

    [Fact]
    public async Task A_m2m_client_ErrorDto_reads_a_body_with_params()
    {
        var body = JsonSerializer.Serialize(new Error("Test.Failed", "Nope.").WithParams(("max", 3)), Web);
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        var dto = await content.ReadFromJsonAsync<ErrorDto>(Web);

        Assert.Equal(new ErrorDto("Test.Failed", "Nope."), dto);
    }
}
