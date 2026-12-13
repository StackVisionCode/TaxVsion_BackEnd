namespace BuildingBlocks.Authorization;

public static class FinancialInsightsPermissions
{
    public const string Import = "financial.import";
    public const string View = "financial.view";
    public const string PortalImport = "financial.portal.import";
    public const string MovementsEdit = "financial.movements.edit";
    public const string MovementsEditAmounts = "financial.movements.edit_amounts";

    // SP-35: bajar el CSV de movimientos tiene permiso propio.
    public const string MovementsExport = "financial.movements.export";
}
