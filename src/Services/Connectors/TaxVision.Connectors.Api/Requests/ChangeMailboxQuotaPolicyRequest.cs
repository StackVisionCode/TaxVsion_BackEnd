namespace TaxVision.Connectors.Api.Requests;

/// <summary>PlatformAdmin cambia el modo del tope de buzones (<c>Off</c>, <c>Measure</c>, <c>Enforce</c>) con motivo.</summary>
/// <para>SCR-PC: <c>AutomatedDailyCap</c> (1 a 10000) cambia el tope diario de automáticos por buzón; lo que no viene
/// no cambia.</para>
public sealed record ChangeMailboxQuotaPolicyRequest(string? Mode, string? Reason, int? AutomatedDailyCap = null);
