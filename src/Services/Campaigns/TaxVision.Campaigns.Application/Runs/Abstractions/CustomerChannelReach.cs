namespace TaxVision.Campaigns.Application.Runs.Abstractions;

/// <summary>Motivo por el que Push o In-App no le llegaría al cliente; null = le llegaría.</summary>
public sealed record CustomerChannelReach(string? PushReason, string? InAppReason);
