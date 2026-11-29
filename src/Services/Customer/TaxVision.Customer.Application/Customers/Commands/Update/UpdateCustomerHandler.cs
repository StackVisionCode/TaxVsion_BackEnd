using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Customers;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Customers.ValueObjects;
using CustomerEntity = TaxVision.Customer.Domain.Customers.Customer;

namespace TaxVision.Customer.Application.Customers.Commands.Update;

public static class UpdateCustomerHandler
{
    public static async Task<Result<CustomerResponse>> Handle(
        UpdateCustomerCommand cmd,
        ICustomerRepository repository,
        ICustomerDuplicateDetector duplicates,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var customer = await repository.GetByIdAsync(cmd.TenantId, cmd.CustomerId, ct);
        if (
            customer is null
            // Visibilidad por asignación: un cliente que no le toca se comporta como inexistente,
            // igual que en la lectura. Un 403 confirmaría que ese id existe.
            || !CustomerAccessPolicy.CanAccess(customer, cmd.ModifiedByUserId, cmd.CallerCanViewAllCustomers)
        )
            return Result.Failure<CustomerResponse>(new Error("Customer.NotFound", "Customer not found."));

        var voResult = BuildContactValueObjects(cmd);
        if (voResult.IsFailure)
            return Result.Failure<CustomerResponse>(voResult.Error);

        // Editar es la otra puerta: sin esto, mover el correo de un cliente al de otro deja dos clientes
        // con el mismo. Se mira solo el correo —no nombre ni telefono— porque es lo que la base va a
        // exigir, y porque bloquear una edicion por un homonimo seria peor que el problema.
        if (voResult.Value.Email is { } email)
        {
            var emailTaken = await duplicates.FindDuplicateAsync(
                cmd.TenantId,
                new CustomerDuplicateCandidate(email.Value, null, null, null),
                excludeCustomerId: customer.Id,
                ct
            );

            if (emailTaken is not null)
                return Result.Failure<CustomerResponse>(CustomerDuplicateErrors.EmailAlreadyInUse);
        }

        var applyResult = ApplyChanges(customer, cmd, voResult.Value);
        if (applyResult.IsFailure)
            return Result.Failure<CustomerResponse>(applyResult.Error);

        // CustomerUpdated sale del evento de dominio.
        await unitOfWork.SaveChangesAsync(ct);

        return Result.Success(MapToResponse(customer));
    }

    // ============== Fase 1: construir value objects de contacto (email/phone) ==============

    // E-1: Email null = el request no lo trae y se conserva el actual (el email no se quita).
    private sealed record ContactValueObjects(EmailAddress? Email, PhoneNumber? Phone);

    private static Result<ContactValueObjects> BuildContactValueObjects(UpdateCustomerCommand cmd)
    {
        EmailAddress? email = null;
        if (!string.IsNullOrWhiteSpace(cmd.PrimaryEmail))
        {
            var emailResult = EmailAddress.Create(cmd.PrimaryEmail);
            if (emailResult.IsFailure)
                return Result.Failure<ContactValueObjects>(emailResult.Error);
            email = emailResult.Value;
        }

        PhoneNumber? phone = null;
        if (!string.IsNullOrWhiteSpace(cmd.PrimaryPhone))
        {
            var phoneResult = PhoneNumber.Create(cmd.PrimaryPhone);
            if (phoneResult.IsFailure)
                return Result.Failure<ContactValueObjects>(phoneResult.Error);
            phone = phoneResult.Value;
        }

        return Result.Success(new ContactValueObjects(email, phone));
    }

    // ============== Fase 2: aplicar cambios al aggregate ==============

    // DP-05: sin idioma se conserva el actual; una ficha vieja en Pt/Fr se edita sin cambiarlo, pero no se pasa a Pt/Fr.
    private static Result ChangeLanguage(CustomerEntity customer, UpdateCustomerCommand cmd)
    {
        if (cmd.Language is not { } language || language == customer.Language)
            return Result.Success();
        return CustomerLanguages.IsSelectable(language)
            ? customer.ChangeLanguage(language, cmd.ModifiedByUserId)
            : Result.Failure(CustomerLanguages.NotSupported(language));
    }

    private static Result ApplyChanges(CustomerEntity customer, UpdateCustomerCommand cmd, ContactValueObjects vo)
    {
        var results = new List<Result>
        {
            ChangeLanguage(customer, cmd),
            customer.ChangeOccupation(cmd.OccupationId, cmd.ModifiedByUserId),
        };
        // El email primero: si llega, cuenta como contacto antes de quitar el teléfono.
        if (vo.Email is not null)
            results.Add(customer.ChangePrimaryEmail(vo.Email, cmd.ModifiedByUserId));
        results.Add(customer.ChangePrimaryPhone(vo.Phone, cmd.ModifiedByUserId));

        // ContactPolicy es aditivo (T7.2): si el request no viene con los flags, se preservan.
        if (cmd.EmailEnabled.HasValue || cmd.SmsEnabled.HasValue)
            results.Add(
                customer.ChangeContactPolicy(
                    cmd.EmailEnabled ?? customer.ContactPolicy.EmailEnabled,
                    cmd.SmsEnabled ?? customer.ContactPolicy.SmsEnabled,
                    cmd.ModifiedByUserId
                )
            );

        foreach (var r in results)
            if (r.IsFailure)
                return r;

        var identityResult = ApplyIdentityChanges(customer, cmd);
        if (identityResult.IsFailure)
            return identityResult;

        if (cmd.DateOfBirth.HasValue)
            return customer.ChangeDateOfBirth(cmd.DateOfBirth, cmd.ModifiedByUserId);

        return Result.Success();
    }

    // ============== Fase 3: aplicar cambios de identidad (name / business) ==============

    private static Result ApplyIdentityChanges(CustomerEntity customer, UpdateCustomerCommand cmd)
    {
        if (customer.Kind == CustomerKind.Individual && HasPersonalNameChanges(cmd))
            return ApplyPersonalNameChange(customer, cmd);

        if (customer.Kind == CustomerKind.Business && HasBusinessIdentityChanges(cmd))
            return ApplyBusinessIdentityChange(customer, cmd);

        return Result.Success();
    }

    private static bool HasPersonalNameChanges(UpdateCustomerCommand cmd) =>
        !string.IsNullOrWhiteSpace(cmd.FirstName)
        || !string.IsNullOrWhiteSpace(cmd.LastName)
        || !string.IsNullOrWhiteSpace(cmd.MiddleName)
        || !string.IsNullOrWhiteSpace(cmd.Prefix)
        || !string.IsNullOrWhiteSpace(cmd.Suffix);

    private static bool HasBusinessIdentityChanges(UpdateCustomerCommand cmd) =>
        !string.IsNullOrWhiteSpace(cmd.LegalName)
        || !string.IsNullOrWhiteSpace(cmd.Dba)
        || cmd.BusinessStructure.HasValue
        || cmd.FormationDate.HasValue
        || cmd.PrincipalBusinessActivityId.HasValue;

    private static Result ApplyPersonalNameChange(CustomerEntity customer, UpdateCustomerCommand cmd)
    {
        // Fusionar: campos vacios del comando conservan el valor actual del aggregate
        var current = customer.PersonalName;
        var nameResult = PersonalName.Create(
            firstName: cmd.FirstName ?? current?.FirstName ?? string.Empty,
            lastName: cmd.LastName ?? current?.LastName ?? string.Empty,
            middleName: cmd.MiddleName ?? current?.MiddleName,
            prefix: cmd.Prefix ?? current?.Prefix,
            suffix: cmd.Suffix ?? current?.Suffix
        );
        if (nameResult.IsFailure)
            return nameResult;

        return customer.ChangePersonalName(nameResult.Value, cmd.ModifiedByUserId);
    }

    private static Result ApplyBusinessIdentityChange(CustomerEntity customer, UpdateCustomerCommand cmd)
    {
        var current = customer.BusinessIdentity;
        var bizResult = BusinessIdentity.Create(
            legalName: cmd.LegalName ?? current?.LegalName ?? string.Empty,
            structure: cmd.BusinessStructure ?? current?.Structure ?? Domain.Customers.BusinessStructure.Other,
            dba: cmd.Dba ?? current?.Dba,
            formationDate: cmd.FormationDate ?? current?.FormationDate,
            principalBusinessActivityId: cmd.PrincipalBusinessActivityId ?? current?.PrincipalBusinessActivityId
        );
        if (bizResult.IsFailure)
            return bizResult;

        return customer.ChangeBusinessIdentity(bizResult.Value, cmd.ModifiedByUserId);
    }

    // ============== Mapeo ==============

    private static CustomerResponse MapToResponse(CustomerEntity c) =>
        new(
            c.Id,
            c.TenantId,
            c.Kind,
            c.Status,
            c.DisplayName,
            c.PrimaryEmail?.Value,
            c.PrimaryPhone?.E164Value,
            c.Language,
            c.OccupationId,
            OccupationName: null,
            c.BusinessIdentity?.PrincipalBusinessActivityId,
            PrincipalBusinessActivityName: null,
            c.CreatedAtUtc,
            c.AssignedPreparerUserId,
            AvatarFileId: c.ProfilePictureFileId
        );
}
