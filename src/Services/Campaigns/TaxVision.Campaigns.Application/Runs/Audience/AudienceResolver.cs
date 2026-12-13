using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.Contacts.Abstractions;
using TaxVision.Campaigns.Domain;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.Runs.Audience;

/// <summary>Una entrada de audiencia manual (dirección/número suelto, no un contacto guardado).</summary>
public sealed record ManualAudienceEntry(string? Email, string? PhoneE164);

/// <summary>
/// Resuelve una <c>AudienceSpec</c> (ContactLists + Manual — Customer llega en una fase posterior) a
/// unidades <see cref="RunRecipientDraft"/> (una por contacto/canal) para un run
/// (<c>Domain_Design.md §6/§7.5</c>). NO materializa audiencia dentro de la campaña (el snapshot stale
/// es anti-patrón legado): resuelve por ejecución. Reglas de este slice:
/// <list type="bullet">
///   <item>Solo los canales activos de la campaña.</item>
///   <item>Push e In-App: una unidad por cliente (<c>CustomerId</c>); sin cliente → <c>Skipped(no_customer_account)</c>.</item>
///   <item>Exclusiones registradas como <c>Skipped</c> con motivo: <c>opted_out</c>, <c>customer_archived</c>
///   (contacto de lista de un cliente archivado, en todos los canales) y <c>no_destination</c>.</item>
///   <item><b>Dedupe</b> por <c>(canal, destino normalizado)</c>; en Push/In-App el destino es el cliente.</item>
/// </list>
/// SIN dinero.
/// </summary>
public static class AudienceResolver
{
    /// <summary>
    /// Calcula el alcance de la fuente "Clients" para un run/preview: si incluir clientes y a cuáles acotar.
    /// <list type="bullet">
    ///   <item><paramref name="selectedCustomerIds"/> no vacío ⇒ se incluyen SOLO esos (selección explícita
    ///   del usuario), además intersectado con la visibilidad por asignación si aplica.</item>
    ///   <item>vacío + <paramref name="includeCustomers"/> ⇒ TODOS los activos (acotados por asignación si el
    ///   actor no ve todo).</item>
    ///   <item>vacío + no include ⇒ no se incluye la fuente Clients.</item>
    /// </list>
    /// Devuelve <c>Restrict=null</c> = sin restricción (todos); un set = solo esos; set vacío = ninguno.
    /// </summary>
    public static async Task<(bool Include, IReadOnlySet<Guid>? Restrict)> ResolveCustomerScopeAsync(
        Guid tenantId,
        Guid actorUserId,
        bool includeCustomers,
        IReadOnlyCollection<Guid>? selectedCustomerIds,
        bool canViewAllCustomers,
        bool visibilityEnabled,
        ICampaignCustomerAssignmentReader assignmentReader,
        CancellationToken ct = default
    )
    {
        var selected = selectedCustomerIds is { Count: > 0 } ? selectedCustomerIds.ToHashSet() : null;
        var include = includeCustomers || selected is not null;
        if (!include)
            return (false, null);

        HashSet<Guid>? assigned = null;
        if (visibilityEnabled && !canViewAllCustomers)
            assigned = (await assignmentReader.GetAssignedCustomerIdsAsync(tenantId, actorUserId, ct)).ToHashSet();

        IReadOnlySet<Guid>? restrict = (selected, assigned) switch
        {
            (not null, not null) => selected.Where(assigned.Contains).ToHashSet(),
            (not null, null) => selected,
            (null, not null) => assigned,
            _ => null,
        };
        return (true, restrict);
    }

    /// <summary>
    /// Falla con <see cref="CampaignRunErrors.AudienceIncomplete"/> si se pidió la fuente "Clients" o hay que mirar
    /// clientes archivados y el directorio no se leyó completo (fail-closed: no se envía a una parte).
    /// </summary>
    public static async Task<Result<IReadOnlyList<RunRecipientDraft>>> ResolveAsync(
        Guid tenantId,
        CampaignChannel channels,
        IReadOnlyCollection<Guid> contactListIds,
        IReadOnlyCollection<ManualAudienceEntry> manual,
        IContactRepository contacts,
        IContactListRepository lists,
        bool includeCustomers = false,
        ICustomerAudienceClient? customerClient = null,
        // Visibilidad por asignación (P2): si no es null, la fuente "Clients" se acota a estos ids (los
        // clientes asignados al actor). null = sin restricción (customers.view_all / flag off / run agendado).
        IReadOnlySet<Guid>? restrictCustomerIds = null,
        CancellationToken ct = default
    )
    {
        var activeChannels = Enum.GetValues<CampaignChannel>()
            .Where(c => c != CampaignChannel.None && channels.HasFlag(c))
            .ToList();
        var set = new AudienceUnitSet();

        // 1) Contactos de las listas (unión; un contacto puede estar en varias listas → set de ids).
        var members = await LoadListMembersAsync(tenantId, contactListIds, contacts, lists, ct);
        var archived = await LoadArchivedAsync(tenantId, members, customerClient, ct);
        if (archived.IsFailure)
            return Result.Failure<IReadOnlyList<RunRecipientDraft>>(archived.Error);
        foreach (var contact in members)
        foreach (var channel in activeChannels)
            AddContact(set, contact, channel, archived.Value);

        // 2) Clientes (directorio de Customer, M2M). Fuente AudienceSpec.Clients, sin opt-out por canal.
        if (includeCustomers && customerClient is not null)
        {
            var directory = await customerClient.GetActiveCustomersAsync(tenantId, ct);
            if (!directory.IsComplete)
                return Result.Failure<IReadOnlyList<RunRecipientDraft>>(CampaignRunErrors.AudienceIncomplete);

            foreach (var customer in directory.Members)
            {
                // Visibilidad por asignación (P2): si hay restricción, solo clientes asignados al actor.
                if (restrictCustomerIds is not null && !restrictCustomerIds.Contains(customer.CustomerId))
                    continue;
                foreach (var channel in activeChannels)
                    AddCustomer(set, customer, channel);
            }
        }

        // 3) Audiencia manual (no son contactos guardados → id generado por entrada, nunca "manual").
        foreach (var entry in manual)
            AddManual(set, entry, activeChannels);

        return Result.Success(set.Units);
    }

    private static bool IsCustomerChannel(CampaignChannel channel) =>
        channel is CampaignChannel.Push or CampaignChannel.InApp;

    private static async Task<IReadOnlyList<Contact>> LoadListMembersAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> contactListIds,
        IContactRepository contacts,
        IContactListRepository lists,
        CancellationToken ct
    )
    {
        if (contactListIds.Count == 0)
            return [];
        var memberIds = await lists.GetMemberContactIdsAsync(tenantId, contactListIds, ct);
        return memberIds.Count == 0 ? [] : await contacts.GetManyByIdsAsync(tenantId, memberIds, ct);
    }

    // Solo se consulta si algún contacto de las listas es cliente.
    private static async Task<Result<IReadOnlySet<Guid>>> LoadArchivedAsync(
        Guid tenantId,
        IReadOnlyList<Contact> members,
        ICustomerAudienceClient? customerClient,
        CancellationToken ct
    )
    {
        if (customerClient is null || !members.Any(c => c.CustomerRef is not null))
            return Result.Success<IReadOnlySet<Guid>>(new HashSet<Guid>());

        var lookup = await customerClient.GetArchivedCustomerIdsAsync(tenantId, ct);
        return lookup.IsComplete
            ? Result.Success(lookup.Ids)
            : Result.Failure<IReadOnlySet<Guid>>(CampaignRunErrors.AudienceIncomplete);
    }

    private static void AddContact(
        AudienceUnitSet set,
        Contact contact,
        CampaignChannel channel,
        IReadOnlySet<Guid> archived
    )
    {
        // CA-02: si el contacto es un cliente, la unidad va con el id del cliente (con él se busca su preferencia).
        var identity = (contact.CustomerRef ?? contact.Id).ToString("N");
        var unit = new RunRecipientDraft(identity, channel, contact.Email, contact.PhoneE164, contact.Name);
        var destination = contact.DestinationFor(channel);
        var skipReason =
            contact.CustomerRef is { } customerRef && archived.Contains(customerRef) ? "customer_archived"
            : contact.IsOptedOut(channel) ? "opted_out"
            : string.IsNullOrWhiteSpace(destination) ? MissingDestinationReason(channel)
            // CA-04 (D-74): correo y SMS solo a quien se suscribió con prueba.
            : !contact.IsSubscribed(channel) ? NotSubscribedReason
            : null;

        if (skipReason is not null)
            set.Skip(identity, unit, skipReason);
        else if (IsCustomerChannel(channel))
            set.Add(destination!, unit with { ContactRef = destination! }); // Push/In-App: la unidad es el cliente
        else
            set.Add(destination!, unit);
    }

    private static void AddCustomer(AudienceUnitSet set, CustomerAudienceMember customer, CampaignChannel channel)
    {
        // El directorio de Customer puede traer el teléfono en formato de presentación
        // ("+1 (829) 592-4420") o el email con mayúsculas → normalizar para dedupe/entrega.
        var email = EmailAddress.Normalize(customer.Email);
        var phone = PhoneE164.Normalize(customer.PhoneE164);
        var customerRef = customer.CustomerId.ToString("N");
        var destination = channel switch
        {
            CampaignChannel.Email => email,
            CampaignChannel.Sms or CampaignChannel.WhatsApp => phone,
            CampaignChannel.Push or CampaignChannel.InApp => customerRef,
            _ => null,
        };
        var unit = new RunRecipientDraft(
            customerRef,
            channel,
            email,
            phone,
            customer.DisplayName,
            Region: customer.Region
        );
        if (string.IsNullOrWhiteSpace(destination))
            set.Skip(customerRef, unit, "no_destination");
        else
            set.Add(destination, unit);
    }

    private static void AddManual(
        AudienceUnitSet set,
        ManualAudienceEntry entry,
        IReadOnlyList<CampaignChannel> activeChannels
    )
    {
        var email = EmailAddress.Normalize(entry.Email);
        var phone = PhoneE164.Normalize(entry.PhoneE164); // null si no es E.164 → no genera unidad SMS
        if (email is null && phone is null)
            return;

        var contactRef = Guid.NewGuid().ToString("N");
        foreach (var channel in activeChannels)
        {
            var destination = channel switch
            {
                CampaignChannel.Email => email,
                CampaignChannel.Sms or CampaignChannel.WhatsApp => phone,
                _ => null,
            };
            var unit = new RunRecipientDraft(contactRef, channel, email, phone);
            if (string.IsNullOrWhiteSpace(destination))
                set.Skip(email ?? phone!, unit, MissingDestinationReason(channel));
            else
                set.Add(destination, unit);
        }
    }

    public const string NotSubscribedReason = "not_subscribed";

    // Sin cliente no hay cuenta de portal a la que mandar Push/In-App.
    private static string MissingDestinationReason(CampaignChannel channel) =>
        IsCustomerChannel(channel) ? "no_customer_account" : "no_destination";
}
