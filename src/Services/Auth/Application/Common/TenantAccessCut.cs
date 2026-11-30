using TaxVision.Auth.Domain.Sessions;

namespace TaxVision.Auth.Application.Common;

/// <summary>Corte de una oficina entera: cuántas sesiones revocó la base y cuáles estaban vivas.</summary>
public sealed record TenantAccessCut(int Revoked, IReadOnlyList<UserSession> Sessions);
