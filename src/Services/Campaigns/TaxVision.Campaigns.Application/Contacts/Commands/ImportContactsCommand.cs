using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.Consent.Abstractions;
using TaxVision.Campaigns.Application.Contacts.Abstractions;
using TaxVision.Campaigns.Domain;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;
using TaxVision.Campaigns.Domain.Contacts;

namespace TaxVision.Campaigns.Application.Contacts.Commands;

/// <summary>
/// Importa contactos (CSV) a una lista existente (<c>Domain_Design.md §6</c>). Formato por línea:
/// <c>name,email,phone</c> (email y/o teléfono; el nombre es opcional). Dedupe por email/teléfono
/// normalizados: si el contacto ya existe (en la BD o antes en el mismo lote) se reusa; si no, se crea
/// con source <see cref="ContactSource.Import"/>. Cada contacto se agrega como miembro de la lista.
/// Parser CSV mínimo (sin comas embebidas ni comillas complejas) — suficiente para el slice.
/// </summary>
public sealed record ImportContactsCommand(
    Guid TenantId,
    Guid ContactListId,
    string CsvContent,
    string? CallerBearerToken = null,
    // CA-04: quien importa da fe de la prueba de los canales elegidos; sin ella, los contactos nacen sin suscripción.
    ImportConsent? Consent = null
);

/// <summary>Prueba de consentimiento de una importación: canales, texto mostrado y quién la da.</summary>
public sealed record ImportConsent(Guid ActorUserId, CampaignChannel Channels, ConsentProof Proof);

public static class ImportContactsHandler
{
    // La prueba se valida antes del lote; cada contacto se suscribe a los canales para los que tiene destino.
    private static Result ValidateConsent(ImportContactsCommand command)
    {
        if (command.Consent is not { } consent)
            return Result.Success();
        if (consent.Channels == CampaignChannel.None || (consent.Channels & ~ConsentChannels) != 0)
            return Result.Failure(MarketingConsentErrors.ChannelInvalid);
        // Misma validación que cada prueba (texto, fuente, actor) con un destino de muestra.
        var probe = MarketingConsent.Record(
            command.TenantId,
            CampaignChannel.Email,
            "probe@import.invalid",
            null,
            consent.Proof,
            consent.ActorUserId,
            DateTime.UtcNow
        );
        return probe.IsFailure ? Result.Failure(probe.Error) : Result.Success();
    }

    private const CampaignChannel ConsentChannels = CampaignChannel.Email | CampaignChannel.Sms;

    private static async Task SubscribeAsync(
        Contact contact,
        ImportConsent consent,
        IMarketingConsentRepository consents,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var channels = CampaignChannel.None;
        if (consent.Channels.HasFlag(CampaignChannel.Email) && contact.Email is not null)
            channels |= CampaignChannel.Email;
        if (consent.Channels.HasFlag(CampaignChannel.Sms) && contact.PhoneE164 is not null)
            channels |= CampaignChannel.Sms;
        if (channels == CampaignChannel.None)
            return;
        var proofs = contact.Subscribe(channels, consent.Proof, consent.ActorUserId, nowUtc);
        if (proofs.IsSuccess)
            await consents.AddRangeAsync(proofs.Value, ct);
    }

    public static async Task<Result<ImportContactsResponse>> Handle(
        ImportContactsCommand command,
        IContactListRepository lists,
        IContactRepository contacts,
        ICustomerDirectoryClient customerDirectory,
        IMarketingConsentRepository consents,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var list = await lists.GetByIdAsync(command.TenantId, command.ContactListId, ct);
        if (list is null)
            return Result.Failure<ImportContactsResponse>(ContactListErrors.NotFound);
        var consentCheck = ValidateConsent(command);
        if (consentCheck.IsFailure)
            return Result.Failure<ImportContactsResponse>(consentCheck.Error);
        var nowUtc = clock.GetUtcNow().UtcDateTime;

        int created = 0,
            reused = 0,
            invalid = 0,
            membersAdded = 0,
            noEmailRows = 0;

        // Dedupe dentro del lote: destino normalizado → Contact ya materializado en esta importación
        // (FindByDestination no ve las inserciones aún no guardadas).
        var batch = new Dictionary<string, Contact>(StringComparer.Ordinal);

        // Etapa C — filas distintas por email a provisionar como clientes DESPUÉS de guardar (así un fallo
        // del servicio Customer no revierte el import local). Clave = email normalizado; valor = nombre+teléfono.
        var toProvision = new Dictionary<string, (string? Name, string? Phone)>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, email, phone) in ParseRows(command.CsvContent))
        {
            // Import tolerante: un teléfono no-E.164 se descarta (se conserva el email) en vez de tumbar la fila.
            var e164 = PhoneE164.Normalize(phone);
            var draft = Contact.Create(command.TenantId, name, email, e164, ContactSource.Import);
            if (draft.IsFailure)
            {
                invalid++;
                continue;
            }
            var normalized = draft.Value; // usa el email/teléfono ya normalizados por el dominio

            if (normalized.Email is not null)
            {
                if (!toProvision.ContainsKey(normalized.Email))
                    toProvision[normalized.Email] = (name, normalized.PhoneE164);
            }
            else
            {
                // Contacto solo-teléfono: Customer exige PrimaryEmail, así que no puede volverse cliente.
                noEmailRows++;
            }

            var contact = FindInBatch(batch, normalized);
            if (contact is null)
            {
                contact = await contacts.FindByDestinationAsync(
                    command.TenantId,
                    normalized.Email,
                    normalized.PhoneE164,
                    ct
                );
                if (contact is null)
                {
                    contact = normalized;
                    await contacts.AddAsync(contact, ct);
                    created++;
                }
                else
                {
                    reused++;
                }
                IndexInBatch(batch, contact);
            }
            else
            {
                reused++;
            }

            if (command.Consent is { } consent)
                await SubscribeAsync(contact, consent, consents, nowUtc, ct);

            var before = list.Members.Count;
            list.AddMember(contact.Id);
            if (list.Members.Count > before)
                membersAdded++;
        }

        await unitOfWork.SaveChangesAsync(ct);

        // Etapa C — provisionar como clientes (on-behalf-of). Fuera de la transacción local: si Customer
        // falla, el import ya quedó guardado y solo se refleja en el resumen.
        int custCreated = 0,
            custExisting = 0,
            custFailed = 0;
        bool permissionDenied = false;

        foreach (var (email, info) in toProvision)
        {
            var provision = await customerDirectory.CreateIndividualAsync(
                command.TenantId,
                command.CallerBearerToken,
                info.Name,
                email,
                info.Phone,
                ct
            );
            switch (provision.Outcome)
            {
                case CustomerProvisionOutcome.Created:
                    custCreated++;
                    break;
                case CustomerProvisionOutcome.AlreadyExisted:
                    custExisting++;
                    break;
                case CustomerProvisionOutcome.Forbidden:
                    // El usuario no puede crear clientes: cortamos — todas las filas fallarían igual.
                    permissionDenied = true;
                    break;
                default:
                    custFailed++;
                    break;
            }

            if (permissionDenied)
                break;
        }

        return Result.Success(
            new ImportContactsResponse(
                created,
                reused,
                invalid,
                membersAdded,
                CustomersCreated: custCreated,
                CustomersExisting: custExisting,
                CustomersSkippedNoEmail: noEmailRows,
                CustomersFailed: custFailed,
                CustomerPermissionDenied: permissionDenied
            )
        );
    }

    private static Contact? FindInBatch(Dictionary<string, Contact> batch, Contact c)
    {
        if (c.Email is not null && batch.TryGetValue("e:" + c.Email, out var byEmail))
            return byEmail;
        if (c.PhoneE164 is not null && batch.TryGetValue("p:" + c.PhoneE164, out var byPhone))
            return byPhone;
        return null;
    }

    private static void IndexInBatch(Dictionary<string, Contact> batch, Contact c)
    {
        if (c.Email is not null)
            batch["e:" + c.Email] = c;
        if (c.PhoneE164 is not null)
            batch["p:" + c.PhoneE164] = c;
    }

    private static IEnumerable<(string? Name, string? Email, string? Phone)> ParseRows(string csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
            yield break;

        var lines = csv.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var first = true;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;

            var cols = line.Split(',');
            var name = Field(cols, 0);
            var email = Field(cols, 1);
            var phone = Field(cols, 2);

            // Salta una fila de encabezado ("name,email,phone" en cualquier orden/caso).
            if (first)
            {
                first = false;
                if (LooksLikeHeader(name, email, phone))
                    continue;
            }

            yield return (name, email, phone);
        }
    }

    private static bool LooksLikeHeader(string? a, string? b, string? c)
    {
        var joined = string.Join(",", a, b, c).ToLowerInvariant();
        return joined.Contains("email")
            || joined.Contains("name")
            || joined.Contains("phone")
            || joined.Contains("tel");
    }

    private static string? Field(string[] cols, int i)
    {
        if (i >= cols.Length)
            return null;
        var v = cols[i].Trim().Trim('"').Trim();
        return v.Length == 0 ? null : v;
    }
}
