namespace TaxVision.Campaigns.Application.Contacts.Abstractions;

/// <summary>
/// Clientes archivados de la oficina. <see cref="IsComplete"/> = false si la lectura se cortó: no sirve para decidir
/// a quién excluir.
/// </summary>
public sealed record CustomerArchiveLookup(IReadOnlySet<Guid> Ids, bool IsComplete);
