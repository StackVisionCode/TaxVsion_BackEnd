using TaxVision.Sms.Application.Platform.Providers;
using TaxVision.Sms.Domain.Providers;

namespace TaxVision.Sms.Tests.Fakes;

internal sealed class FakeSmsProviderAccounts : ISmsProviderAccountRepository
{
    public List<SmsProviderAccount> Items { get; } = [];
    public SmsRoutingPolicy? Routing { get; private set; }

    public Task<IReadOnlyList<SmsProviderAccount>> ListAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SmsProviderAccount>>(Items);

    public Task<SmsProviderAccount?> GetAsync(string code, CancellationToken ct) =>
        Task.FromResult(Items.FirstOrDefault(account => account.Code == code));

    public Task AddAsync(SmsProviderAccount account, CancellationToken ct)
    {
        Items.Add(account);
        return Task.CompletedTask;
    }

    public Task<SmsRoutingPolicy?> GetRoutingAsync(CancellationToken ct) => Task.FromResult(Routing);

    public Task AddRoutingAsync(SmsRoutingPolicy policy, CancellationToken ct)
    {
        Routing = policy;
        return Task.CompletedTask;
    }
}

/// <summary>"Cifra" en base64: basta para ver que nunca se guarda el texto plano.</summary>
internal sealed class FakeSmsProviderCipher : ISmsProviderSecretCipher
{
    public bool IsAvailable { get; set; } = true;

    public string Protect(string plaintext) => Convert.ToBase64String(plaintext.Select(c => (byte)c).ToArray());

    public bool TryUnprotect(string stored, out string plaintext)
    {
        plaintext = new string(Convert.FromBase64String(stored).Select(b => (char)b).ToArray());
        return true;
    }
}
