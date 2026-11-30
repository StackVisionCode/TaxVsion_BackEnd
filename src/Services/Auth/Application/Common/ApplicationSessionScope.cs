using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Common;

/// <summary>Las sesiones de una aplicación: canal y actores dueños (el portal y el CRM comparten canal web).</summary>
public sealed record ApplicationSessionScope(SessionChannel Channel, IReadOnlyList<UserActorType> Actors);
