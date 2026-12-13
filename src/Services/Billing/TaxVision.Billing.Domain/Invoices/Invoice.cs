using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using TaxVision.Billing.Domain.Invoices.Events;
using TaxVision.Billing.Domain.ValueObjects;

namespace TaxVision.Billing.Domain.Invoices;

/// <summary>
/// Aggregate root del documento factura tenant→taxpayer. Dueño único de su ciclo de vida,
/// totales congelados, líneas y enlaces de pago. No conoce providers de pago, render de PDF,
/// envío de email ni el bus — solo junta domain events; drenarlos es del DbContext.
///
/// SCAFFOLD B1: la máquina de estados y las transiciones completas (Issue/MarkSent/RecordPayment/
/// Void/…) se implementan en la fase B2 (ver documents/architecture/billing/15_Billing_Implementation_Plan.md).
/// </summary>
public sealed class Invoice : AggregateRoot
{
    private readonly List<InvoiceLineItem> _lines = [];
    private readonly List<InvoicePaymentLink> _paymentLinks = [];
    private readonly List<InvoiceStatusChange> _statusChanges = [];
    private readonly List<InvoicePayment> _payments = [];

    public string? InvoiceNumber { get; private set; }
    public InvoiceStatus Status { get; private set; }

    public DateTime IssueDateUtc { get; private set; }
    public DateTime DueDateUtc { get; private set; }

    // Fechas legales congeladas al emitir (P6); null en las emitidas antes: el render usa el día UTC de siempre.
    public DateOnly? IssueDate { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public string? IssueTimeZoneId { get; private set; }
    public DateOnly? PaidDate { get; private set; }
    public DateTime? SentAtUtc { get; private set; }
    public DateTime? PaidAtUtc { get; private set; }

    private CustomerSnapshot _customer = null!;

    // El snapshot va como JSON opaco (no consultable). El setter mantiene en sync CustomerId (columna
    // escalar denormalizada) para poder filtrar/indexar facturas por cliente — todas las factories y Edit
    // pasan por acá, así que nunca queda desincronizado.
    public CustomerSnapshot Customer
    {
        get => _customer;
        private set
        {
            _customer = value;
            CustomerId = value?.CustomerId ?? Guid.Empty;
        }
    }

    /// <summary>Id del cliente maestro, denormalizado desde el snapshot para el filtro de visibilidad (P2).</summary>
    public Guid CustomerId { get; private set; }

    public IssuerSnapshot? Issuer { get; private set; }
    public Discount? Discount { get; private set; }

    public Money Subtotal { get; private set; } = null!;
    public Money TaxTotal { get; private set; } = null!;
    public Money DiscountTotal { get; private set; } = null!;
    public Money Total { get; private set; } = null!;
    public Money AmountPaid { get; private set; } = null!;
    public Money AmountDue { get; private set; } = null!;
    public string Currency { get; private set; } = "USD";

    public string? PoNumber { get; private set; }
    public string? Summary { get; private set; }
    public string? Notes { get; private set; }
    public PaymentMethod? PaymentMethod { get; private set; }

    /// <summary>Condiciones de cobro congeladas al crear el borrador (ajustes del tenant en ese momento).
    /// Null en facturas de antes de la F1 y en las de onboarding: el vencimiento usa el plazo histórico.</summary>
    public PaymentTerms? PaymentTerms { get; private set; }
    public string? PaymentInstructions { get; private set; }
    public string? InvoiceFooter { get; private set; }

    public Guid? PdfFileId { get; private set; }
    public Guid? PaidPdfFileId { get; private set; }

    /// <summary>Clave con que se generó <see cref="PdfFileId"/>. Null en PDF adjuntados antes de guardarla.</summary>
    public string? PdfKey { get; private set; }

    /// <summary>Documents no pudo dejar listo el PDF vigente. Se limpia al llegar el PDF o al pedirlo otra vez.</summary>
    public DateTime? PdfFailedAtUtc { get; private set; }

    /// <summary>Comprobante de pago: número de recibo + hash de verificación (SHA-256), generados al
    /// marcar la factura pagada. Null hasta que se paga. El hash es reproducible desde
    /// (tenant, factura, monto, moneda, método, fecha) → permite verificar el recibo.</summary>
    public string? ReceiptNumber { get; private set; }
    public string? ReceiptHash { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedBy { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? LastModifiedBy { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }

    /// <summary>Anulación (void): una factura ya emitida/pagada no se borra, se anula — queda registrada
    /// con fecha y motivo. El stock descontado al emitir se repone al anular (lo hace el handler).</summary>
    public DateTime? VoidedAtUtc { get; private set; }
    public string? VoidReason { get; private set; }

    /// <summary>Reemisión enlazada (item 6.3). Una factura emitida/pagada NO se muta para corregirla: se
    /// anula y se emite un reemplazo enlazado. <see cref="ReplacesInvoiceId"/> apunta de este reemplazo a
    /// la original; <see cref="ReplacedByInvoiceId"/> apunta de la original a su reemplazo. Referencia débil
    /// (sin FK), como el resto de enlaces del dominio.</summary>
    public Guid? ReplacesInvoiceId { get; private set; }
    public Guid? ReplacedByInvoiceId { get; private set; }

    /// <summary>Crédito arrastrado desde la factura original al reemplazarla (item 6.3): el pago ya cobrado
    /// se traslada al reemplazo y se aplica al EMITIRLO (<see cref="ApplyCarriedCredit"/>). 0 en facturas
    /// normales. En centavos de la moneda de la factura.</summary>
    public long CarriedCreditCents { get; private set; }

    /// <summary>Saldo que PaymentClient confirmó en el enlace. Si difiere de <see cref="AmountDue"/>, el
    /// job de reconciliación vuelve a pedir el enlace. Null = nunca confirmado.</summary>
    public Money? PaymentLinkSyncedDue { get; private set; }

    /// <summary>Versión (<see cref="UpdatedAtUtc"/>) cuyo stock Inventory ya reconcilió. Null = nunca.</summary>
    public DateTime? StockSyncedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public IReadOnlyCollection<InvoiceLineItem> Lines => _lines;
    public IReadOnlyCollection<InvoicePaymentLink> PaymentLinks => _paymentLinks;

    /// <summary>Rastro de auditoría de estado (item 6.2): append-only, una fila por transición.</summary>
    public IReadOnlyCollection<InvoiceStatusChange> StatusChanges => _statusChanges;

    /// <summary>Pagos aplicados; AmountPaid = suma de Amount.</summary>
    public IReadOnlyCollection<InvoicePayment> Payments => _payments;

    private Invoice() { }

    /// <summary>
    /// Fábrica del borrador (B2, Fase 1). Valida líneas/moneda, congela el snapshot del cliente y
    /// calcula los totales provisionales. Billing snapshotea montos ya calculados por el caller
    /// (no recalcula reglas fiscales; solo el impuesto por línea desde los basis points provistos).
    /// </summary>
    public static Result<Invoice> CreateDraft(
        Guid tenantId,
        Guid actorUserId,
        CustomerSnapshot customer,
        string currency,
        IReadOnlyList<DraftInvoiceLine> lines,
        string? notes,
        DateTime nowUtc,
        IssuerSnapshot? issuer = null,
        InvoiceTermsSnapshot? terms = null
    )
    {
        if (customer is null)
            return Result.Failure<Invoice>(new Error("Billing.Invoice.CustomerRequired", "Customer is required."));
        if (lines is null || lines.Count == 0)
            return Result.Failure<Invoice>(new Error("Billing.Invoice.NoLines", "An invoice needs at least one line."));

        var currencyCheck = Money.Create(0, currency);
        if (currencyCheck.IsFailure)
            return Result.Failure<Invoice>(currencyCheck.Error);
        var cur = currencyCheck.Value.Currency;

        var invoice = new Invoice
        {
            Status = InvoiceStatus.Draft,
            Currency = cur,
            Customer = customer,
            Issuer = issuer,
            Notes = notes,
            PaymentTerms = terms?.PaymentTerms,
            PaymentInstructions = terms?.PaymentInstructions,
            InvoiceFooter = terms?.InvoiceFooter,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            CreatedBy = actorUserId,
        };
        invoice.SetTenant(tenantId);

        var applied = invoice.RebuildLines(cur, lines);
        if (applied.IsFailure)
            return Result.Failure<Invoice>(applied.Error);

        invoice.AmountPaid = Money.Zero(cur);
        invoice.AmountDue = invoice.Total;

        invoice.RecordStatusChange(null, InvoiceStatus.Draft, StatusChangeTrigger.Created, null, actorUserId, nowUtc);
        return Result.Success(invoice);
    }

    /// <summary>Reemplaza las líneas y recalcula los totales congelados (subtotal/impuesto/total), con la
    /// MISMA aritmética que el borrador. No toca AmountPaid/AmountDue — el caller decide. Valida cada línea.</summary>
    private Result RebuildLines(string cur, IReadOnlyList<DraftInvoiceLine> lines)
    {
        // 1) Validar y calcular TODO primero (sin mutar nada): si una línea es inválida, no se toca el estado.
        var computed = new List<(string Desc, int Qty, long Unit, int Bps, long Tax, long Total, Guid? Cat)>(
            lines.Count
        );
        long subtotalCents = 0;
        long taxCents = 0;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Description))
                return Result.Failure(new Error("Billing.Invoice.LineDescription", "Line description is required."));
            if (line.Quantity <= 0)
                return Result.Failure(
                    new Error("Billing.Invoice.LineQuantity", "Line quantity must be greater than zero.")
                );
            if (line.UnitAmountCents < 0)
                return Result.Failure(new Error("Billing.Invoice.LineAmount", "Line unit amount cannot be negative."));
            if (line.TaxBasisPoints is < 0 or > 100_000)
                return Result.Failure(
                    new Error("Billing.Invoice.LineTax", "Tax basis points must be between 0 and 100000.")
                );

            var lineSubtotal = line.UnitAmountCents * line.Quantity;
            var lineTax = (long)
                Math.Round(lineSubtotal * (line.TaxBasisPoints / 10_000.0), MidpointRounding.AwayFromZero);
            var lineTotal = lineSubtotal + lineTax;
            computed.Add(
                (
                    line.Description.Trim(),
                    line.Quantity,
                    line.UnitAmountCents,
                    line.TaxBasisPoints,
                    lineTax,
                    lineTotal,
                    line.CatalogItemId
                )
            );
            subtotalCents += lineSubtotal;
            taxCents += lineTax;
        }

        // 2) Reconciliar EN SITU: actualizar las filas existentes por posición, agregar las nuevas y quitar
        //    las sobrantes. Editar cantidades/precios (mismo número de líneas) emite solo UPDATEs — nunca
        //    DELETE+INSERT de la colección owned, que dispara un falso conflicto de concurrencia en EF.
        for (var i = 0; i < computed.Count; i++)
        {
            var c = computed[i];
            var unit = Money.Create(c.Unit, cur).Value;
            var tax = Money.Create(c.Tax, cur).Value;
            var total = Money.Create(c.Total, cur).Value;
            if (i < _lines.Count)
                _lines[i].Update(c.Desc, c.Qty, unit, c.Bps, tax, total, c.Cat);
            else
                _lines.Add(new InvoiceLineItem(Id, c.Desc, c.Qty, unit, c.Bps, tax, total, c.Cat));
        }
        for (var i = _lines.Count - 1; i >= computed.Count; i--)
            _lines.RemoveAt(i);

        Subtotal = Money.Create(subtotalCents, cur).Value;
        TaxTotal = Money.Create(taxCents, cur).Value;
        DiscountTotal = Money.Zero(cur);
        Total = Money.Create(subtotalCents + taxCents, cur).Value;
        return Result.Success();
    }

    /// <summary>Ya emitida: descontó stock y tiene ancla de cobro y PDF, así que un cambio hay que reconciliarlo.</summary>
    public bool HasBeenIssued => Status is not InvoiceStatus.Draft;

    /// <summary>Edita cualquier factura salvo una anulada o borrada, incluso con pagos (orden del senior).
    /// Reemplaza cliente/moneda/líneas/notas y recalcula totales; conserva número y pagos aplicados. Con
    /// pagos no se puede cambiar la moneda. Si estaba cobrada (Paid/PartiallyPaid), el estado se recalcula
    /// contra el total nuevo: Paid emite recibo; PartiallyPaid (o Issued, sin pagos) anula el recibo.</summary>
    public Result Edit(
        CustomerSnapshot customer,
        string currency,
        IReadOnlyList<DraftInvoiceLine> lines,
        string? notes,
        DateTime nowUtc,
        Guid actorUserId
    )
    {
        // Edición libre por orden del senior (confirmada 2026-11-04): se edita CUALQUIER factura, incluso
        // pagada; solo se impide en una anulada o borrada (estados terminales). Los pagos aplicados se
        // conservan y el saldo se recalcula contra el nuevo total.
        if (DeletedAtUtc is not null)
            return Result.Failure(new Error("Billing.Invoice.Deleted", "A deleted invoice cannot be edited."));
        if (Status == InvoiceStatus.Voided)
            return Result.Failure(new Error("Billing.Invoice.NotEditable", "A voided invoice cannot be edited."));
        if (customer is null)
            return Result.Failure(new Error("Billing.Invoice.CustomerRequired", "Customer is required."));
        if (lines is null || lines.Count == 0)
            return Result.Failure(new Error("Billing.Invoice.NoLines", "An invoice needs at least one line."));

        var currencyCheck = Money.Create(0, currency);
        if (currencyCheck.IsFailure)
            return Result.Failure(currencyCheck.Error);
        var cur = currencyCheck.Value.Currency;

        var paidCents = AmountPaid.AmountCents; // preservar lo ya pagado

        // "100 USD pagados" no pueden pasar a ser "100 EUR pagados".
        if (paidCents > 0 && !string.Equals(cur, Currency, StringComparison.OrdinalIgnoreCase))
            return Result.Failure(
                new Error(
                    "Billing.Invoice.CurrencyLockedByPayments",
                    "The currency can't be changed because this invoice already has payments."
                )
            );

        Customer = customer;
        Currency = cur;
        Notes = notes;

        var applied = RebuildLines(cur, lines);
        if (applied.IsFailure)
            return applied;

        AmountPaid = Money.Create(paidCents, cur).Value;
        var dueCents = Total.AmountCents - paidCents;
        AmountDue = Money.Create(dueCents < 0 ? 0 : dueCents, cur).Value;
        UpdatedAtUtc = nowUtc;
        LastModifiedBy = actorUserId;
        RecalculatePaymentStatusAfterEdit(paidCents, nowUtc, actorUserId);
        return Result.Success();
    }

    /// <summary>Misma regla que <see cref="ApplyPayment"/>, solo para facturas ya cobradas (Paid/PartiallyPaid).</summary>
    private void RecalculatePaymentStatusAfterEdit(long paidCents, DateTime nowUtc, Guid actorUserId)
    {
        if (Status is not (InvoiceStatus.Paid or InvoiceStatus.PartiallyPaid))
            return;

        var from = Status;
        var to =
            paidCents >= Total.AmountCents ? InvoiceStatus.Paid
            : paidCents > 0 ? InvoiceStatus.PartiallyPaid
            : InvoiceStatus.Issued;
        if (to == from)
            return;

        Status = to;
        if (to == InvoiceStatus.Paid)
        {
            // El recibo lleva la fecha y el medio del último pago, como al cobrar.
            var last = _payments.Where(p => p.IsActive).OrderBy(p => p.PaidAtUtc).LastOrDefault();
            IssueReceipt(
                paidCents,
                last?.Method ?? PaymentMethod ?? ValueObjects.PaymentMethod.Other,
                last?.PaidAtUtc ?? nowUtc
            );
            RaisePaid(null);
        }
        else
        {
            // Ya no está pagada: el recibo no vale.
            PaidAtUtc = null;
            PaidDate = null;
            ReceiptNumber = null;
            ReceiptHash = null;
        }
        RecordStatusChange(from, to, StatusChangeTrigger.Edit, null, actorUserId, nowUtc);
    }

    private void IssueReceipt(long paidCents, ValueObjects.PaymentMethod method, DateTime paidAtUtc)
    {
        PaidAtUtc = paidAtUtc;
        // Día de pago en la zona congelada al emitir; sin zona (factura vieja), el render usa el día UTC.
        PaidDate = IssueTimeZoneId is { } zone ? CivilDate.Of(paidAtUtc, ResolvedTimeZone.Resolve(zone)) : null;
        PaymentMethod = method;
        ReceiptNumber = $"REC-{InvoiceNumber}";
        ReceiptHash = ComputeReceiptHash(paidCents, method, paidAtUtc);
    }

    /// <summary>Borrado (soft) de un BORRADOR únicamente. Una factura emitida no se borra: se anula
    /// (<see cref="Void"/>). Idempotente: reborrar es no-op.</summary>
    public Result SoftDeleteDraft(DateTime nowUtc, Guid actorUserId)
    {
        if (DeletedAtUtc is not null)
            return Result.Success();
        if (Status != InvoiceStatus.Draft)
            return Result.Failure(
                new Error("Billing.Invoice.NotDraft", $"Only a Draft invoice can be deleted (current: {Status}).")
            );
        // Borrador reabierto: ya tuvo número (y quizá cobros). Se anula para no dejar un hueco en la secuencia.
        if (InvoiceNumber is not null)
            return Result.Failure(
                new Error(
                    "Billing.Invoice.NumberedDraft",
                    "This invoice already has a number. Void it instead of deleting it."
                )
            );
        DeletedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
        LastModifiedBy = actorUserId;
        return Result.Success();
    }

    /// <summary>Anula una factura ya emitida/enviada/pagada: pasa a <see cref="InvoiceStatus.Voided"/> con
    /// fecha y motivo. El stock descontado al emitir lo repone el handler. Idempotente: reanular es no-op.</summary>
    public Result Void(string? reason, DateTime nowUtc, Guid actorUserId)
    {
        if (Status == InvoiceStatus.Voided)
            return Result.Success();
        if (DeletedAtUtc is not null)
            return Result.Failure(new Error("Billing.Invoice.Deleted", "A deleted invoice cannot be voided."));
        if (ReasonTooLong(reason) is { } tooLong)
            return Result.Failure(tooLong);
        if (
            Status
            is not (InvoiceStatus.Issued or InvoiceStatus.Sent or InvoiceStatus.PartiallyPaid or InvoiceStatus.Paid)
        )
            return Result.Failure(
                new Error("Billing.Invoice.NotVoidable", $"An invoice in status {Status} cannot be voided.")
            );
        var from = Status;
        Status = InvoiceStatus.Voided;
        VoidedAtUtc = nowUtc;
        VoidReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        UpdatedAtUtc = nowUtc;
        LastModifiedBy = actorUserId;
        RecordStatusChange(from, InvoiceStatus.Voided, StatusChangeTrigger.Void, reason, actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Condiciones congeladas en la factura; null si es anterior a la F1.</summary>
    public InvoiceTermsSnapshot? GetTermsSnapshot() =>
        PaymentTerms is { } terms ? new InvoiceTermsSnapshot(terms, PaymentInstructions, InvoiceFooter) : null;

    /// <summary>Vencimiento para una emisión en <paramref name="issueDateUtc"/>: según el plazo congelado
    /// (al recibirla = mismo día); sin plazo congelado, el histórico de <see cref="LegacyNetDays"/> días.</summary>
    public DateTime DueDateFor(DateTime issueDateUtc) =>
        issueDateUtc.AddDays(PaymentTerms is { } terms ? terms.NetDays() : LegacyNetDays);

    /// <summary>Plazo fijo que usaba la emisión antes de los ajustes de facturación.</summary>
    public const int LegacyNetDays = 30;

    /// <summary>Solo un borrador se emite. Se pregunta antes de reservar el número: uno gastado deja un hueco (BIL-16).</summary>
    public Result EnsureIssuable() =>
        Status == InvoiceStatus.Draft
            ? Result.Success()
            : Result.Failure(
                new Error("Billing.Invoice.NotDraft", $"Only a Draft invoice can be issued (current: {Status}).")
            );

    /// <summary>
    /// Emite con las fechas civiles de la oficina (P6): emisión y vencimiento se congelan en esa zona y el
    /// vencimiento es el final de ese día (P4).
    /// </summary>
    public Result Issue(InvoiceNumber invoiceNumber, DateTime nowUtc, ResolvedTimeZone officeZone, Guid actorUserId)
    {
        var issueDate = CivilDate.Of(nowUtc, officeZone);
        var dueDate = issueDate.AddDays(PaymentTerms is { } terms ? terms.NetDays() : LegacyNetDays);
        var issued = Issue(invoiceNumber, nowUtc, LocalDay.EndUtc(dueDate, officeZone), actorUserId);
        if (issued.IsFailure)
            return issued;

        IssueDate = issueDate;
        DueDate = dueDate;
        IssueTimeZoneId = officeZone.Id;
        return issued;
    }

    /// <summary>Emite el borrador: le asigna el número server-side y las fechas, y lo mueve a Issued.
    /// A partir de acá la factura es inmutable en montos.</summary>
    public Result Issue(InvoiceNumber invoiceNumber, DateTime nowUtc, DateTime dueDateUtc, Guid actorUserId)
    {
        var issuable = EnsureIssuable();
        if (issuable.IsFailure)
            return issuable;
        if (invoiceNumber is null)
            return Result.Failure(new Error("Billing.Invoice.NumberRequired", "Invoice number is required."));

        InvoiceNumber = invoiceNumber.Value;
        IssueDateUtc = nowUtc;
        DueDateUtc = dueDateUtc;
        Status = InvoiceStatus.Issued;
        UpdatedAtUtc = nowUtc;
        LastModifiedBy = actorUserId;
        RecordStatusChange(
            InvoiceStatus.Draft,
            InvoiceStatus.Issued,
            StatusChangeTrigger.Issue,
            null,
            actorUserId,
            nowUtc
        );
        // Guid.Empty = la emitió un proceso, no una persona.
        AddDomainEvent(
            new InvoiceIssuedDomainEvent(
                Id,
                TenantId,
                invoiceNumber.Value,
                CustomerId,
                Total.AmountCents,
                Currency,
                dueDateUtc,
                nowUtc,
                actorUserId == Guid.Empty ? null : actorUserId
            )
        );
        return Result.Success();
    }

    /// <summary>Clave del PDF para el estado actual. Cada versión distinta tiene la suya: la pagada, la anulada y cada
    /// saldo (BIL-PDF1). Con la misma clave, Documents devuelve el PDF que ya generó.</summary>
    public string PdfGenerationKey()
    {
        var payablePart = ActivePaymentLink is { } link ? link.ExternalPayableId.ToString("N") : "nolink";
        var statusPart = Status switch
        {
            InvoiceStatus.Paid => "paid",
            InvoiceStatus.Voided => "voided",
            _ => "v1",
        };
        // La pagada siempre debe 0.
        var balancePart = Status == InvoiceStatus.Paid ? string.Empty : $":due{AmountDue.AmountCents}";
        return $"invoice-pdf:{Id:N}:{statusPart}:{payablePart}{balancePart}";
    }

    /// <summary>Correlaciona el PDF generado por Documents (FileId de CloudStorage) con la factura. El orden de llegada
    /// no está garantizado: un PDF de un estado anterior no pisa al vigente (BIL-7), salvo que la factura no tenga
    /// ninguno. Sin clave (Documents aún sin copiarla) solo se protege la versión pagada.</summary>
    public void AttachPdf(Guid fileId, string? generationKey, DateTime nowUtc)
    {
        var isCurrent = generationKey == PdfGenerationKey();
        var isStale = generationKey is null
            ? Status == InvoiceStatus.Paid && PaidPdfFileId is not null
            : !isCurrent && PdfFileId is not null;
        if (isStale)
            return;

        if (isCurrent && Status == InvoiceStatus.Paid)
            PaidPdfFileId = fileId;

        PdfFileId = fileId;
        PdfKey = generationKey;
        if (isCurrent || generationKey is null)
            PdfFailedAtUtc = null;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>El PDF adjunto si muestra el estado y el saldo de ahora; null si es de una versión anterior. El enlace de
    /// cobro no cuenta: no cambia lo que se debe.</summary>
    public Guid? CurrentPdfFileId =>
        PdfKey is null || PdfVersion(PdfKey) == PdfVersion(PdfGenerationKey()) ? PdfFileId : null;

    // invoice-pdf:{id}:{estado}:{payable}[:due{saldo}] → estado y saldo.
    private static (string? Status, string? Balance) PdfVersion(string key)
    {
        var parts = key.Split(':');
        return (parts.ElementAtOrDefault(2), parts.ElementAtOrDefault(4));
    }

    /// <summary>Anota que no se pudo generar el PDF vigente. El fallo de una versión anterior no cuenta; sin clave, solo
    /// si la factura no tiene ningún PDF. Devuelve false si no cambió nada.</summary>
    public bool MarkPdfFailed(string? generationKey, DateTime nowUtc)
    {
        var concernsCurrent = generationKey is null ? PdfFileId is null : generationKey == PdfGenerationKey();
        if (!concernsCurrent || PdfFailedAtUtc is not null)
            return false;

        PdfFailedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
        return true;
    }

    /// <summary>Limpia el fallo para volver a pedir el PDF. False si no había fallo: no hay nada que reintentar.</summary>
    public bool RetryFailedPdf(DateTime nowUtc)
    {
        if (PdfFailedAtUtc is null)
            return false;

        PdfFailedAtUtc = null;
        UpdatedAtUtc = nowUtc;
        return true;
    }

    /// <summary>El enlace de cobro Active más reciente, si hay alguno. Se usa para reusar la URL estable
    /// en reintentos de generación del PDF en vez de asegurar un payable nuevo cada vez.</summary>
    public InvoicePaymentLink? ActivePaymentLink =>
        _paymentLinks
            .Where(l => l.Status == InvoicePaymentLinkStatus.Active)
            .OrderByDescending(l => l.CreatedAtUtc)
            .FirstOrDefault();

    /// <summary>Correlaciona la factura con su ancla estable de cobro en PaymentClient (PayableReference)
    /// y guarda la URL estable para el botón/QR del PDF. Idempotente por ExternalPayableId: reintentar
    /// con el mismo payable no duplica.</summary>
    public InvoicePaymentLink AttachPaymentLink(Guid externalPayableId, string checkoutUrl, DateTime nowUtc)
    {
        var existing = _paymentLinks.FirstOrDefault(l => l.ExternalPayableId == externalPayableId);
        if (existing is not null)
        {
            existing.RefreshCheckoutUrl(checkoutUrl);
            // Retirado al volver a borrador: la reemisión asegura el mismo payable y lo deja activo otra vez.
            existing.Reactivate();
            return existing;
        }

        // NO se muta la factura (UpdatedAtUtc/RowVersion): adjuntar un enlace hijo solo inserta esa fila.
        // Tocar el padre dispararía un UPDATE con chequeo de RowVersion que compite con el resto del
        // pipeline post-emisión (concurrencia optimista → 0 filas). El enlace es correlación, no muta la factura.
        var link = new InvoicePaymentLink(Id, externalPayableId, checkoutUrl, nowUtc);
        _paymentLinks.Add(link);
        return link;
    }

    /// <summary>Registra el saldo que PaymentClient confirmó. No cambia <see cref="UpdatedAtUtc"/>.</summary>
    public void MarkPaymentLinkSynced(Money due) => PaymentLinkSyncedDue = due;

    /// <summary>Registra la versión cuyo stock reconcilió Inventory. No cambia <see cref="UpdatedAtUtc"/>.</summary>
    public void MarkStockSynced(DateTime syncedVersionUtc) => StockSyncedAtUtc = syncedVersionUtc;

    /// <summary>Aplica un pago y lo SUMA a lo ya pagado. Idempotente por (Source, SourceReference): repetir
    /// el mismo pago es no-op. Sobre una factura Paid se registra igual, con el exceso en
    /// <see cref="InvoicePayment.ExceedsDueCents"/> (sobrepago visible). Paid si cubre el total; si no, PartiallyPaid.</summary>
    public Result ApplyPayment(
        InvoicePaymentSource source,
        string sourceReference,
        Money amount,
        ValueObjects.PaymentMethod method,
        DateTime paidAtUtc,
        Guid actorUserId,
        string auditTrigger = StatusChangeTrigger.Payment,
        string? auditReason = null
    )
    {
        if (string.IsNullOrWhiteSpace(sourceReference) || sourceReference.Length > InvoicePayment.ReferenceMaxLength)
            return Result.Failure(
                new Error(
                    "Billing.Invoice.InvalidPaymentReference",
                    $"A payment reference of up to {InvoicePayment.ReferenceMaxLength} characters is required."
                )
            );

        if (_payments.Any(p => p.Source == source && p.SourceReference == sourceReference))
            return Result.Success();

        if (
            Status
            is not (InvoiceStatus.Issued or InvoiceStatus.Sent or InvoiceStatus.PartiallyPaid or InvoiceStatus.Paid)
        )
            return Result.Failure(
                new Error("Billing.Invoice.NotPayable", $"Cannot pay an invoice in status {Status}.")
            );

        if (!string.Equals(amount.Currency, Currency, StringComparison.OrdinalIgnoreCase))
            return Result.Failure(
                new Error(
                    "Billing.Invoice.CurrencyMismatch",
                    $"Payment currency {amount.Currency} does not match invoice currency {Currency}."
                )
            );

        if (amount.AmountCents <= 0)
            return Result.Failure(
                new Error("Billing.Invoice.InvalidPaymentAmount", "Payment amount must be greater than zero.")
            );

        var from = Status;
        var paidCents = AmountPaid.AmountCents + amount.AmountCents;
        var totalCents = Total.AmountCents;
        var exceedsCents = Math.Min(amount.AmountCents, Math.Max(0, paidCents - totalCents));

        _payments.Add(
            new InvoicePayment(
                Id,
                TenantId,
                source,
                sourceReference,
                amount,
                method,
                paidAtUtc,
                actorUserId,
                exceedsCents
            )
        );
        AmountPaid = Money.Create(paidCents, Currency).Value;
        AmountDue = Money.Create(Math.Max(0, totalCents - paidCents), Currency).Value;
        Status = paidCents >= totalCents ? InvoiceStatus.Paid : InvoiceStatus.PartiallyPaid;
        if (Status == InvoiceStatus.Paid && from != InvoiceStatus.Paid)
            IssueReceipt(paidCents, method, paidAtUtc);
        PaymentMethod = method;
        UpdatedAtUtc = paidAtUtc;
        // Auditar solo si el estado efectivamente cambió (un pago parcial sobre otro parcial no transiciona).
        if (from != Status)
            RecordStatusChange(from, Status, auditTrigger, auditReason, actorUserId, paidAtUtc);
        if (Status == InvoiceStatus.Paid && from != InvoiceStatus.Paid)
            RaisePaid(source, source == InvoicePaymentSource.Manual && actorUserId != Guid.Empty ? actorUserId : null);
        return Result.Success();
    }

    /// <summary>
    /// PW-13: el proveedor de la oficina devolvió o disputó un cobro en línea. <paramref name="totalReversedCents"/> es el
    /// acumulado devuelto de ese cobro: lo devuelto deja de contar como pagado (la línea se revierte y, si queda algo, se
    /// registra el neto). Idempotente: el mismo acumulado no cambia nada. Devuelve si hubo cambio.
    /// </summary>
    public Result<bool> ReverseProviderPayment(
        string sourceReference,
        long totalReversedCents,
        string reason,
        DateTime nowUtc
    )
    {
        var original = _payments.FirstOrDefault(p =>
            p.Source == InvoicePaymentSource.Online && p.SourceReference == sourceReference
        );
        if (original is null)
            return Result.Failure<bool>(
                new Error("Billing.Invoice.PaymentNotFound", "The online payment is not on this invoice.")
            );

        var netPrefix = $"{sourceReference}:net:";
        var active = _payments
            .Where(p =>
                p.IsActive
                && p.Source == InvoicePaymentSource.Online
                && (
                    p.SourceReference == sourceReference
                    || p.SourceReference.StartsWith(netPrefix, StringComparison.Ordinal)
                )
            )
            .ToList();
        var activeCents = active.Sum(p => p.Amount.AmountCents);
        var keepCents = Math.Max(0, original.Amount.AmountCents - Math.Max(0, totalReversedCents));
        // Mismo acumulado (reentrega) o un aviso más viejo que lo ya aplicado: nada que hacer.
        if (activeCents <= keepCents)
            return Result.Success(false);

        var why = string.IsNullOrWhiteSpace(reason) ? "Reversed at the payment provider." : reason.Trim();
        if (why.Length > ReasonMaxLength)
            why = why[..ReasonMaxLength];
        foreach (var payment in active)
            payment.Reverse(why, nowUtc, Guid.Empty);
        if (keepCents > 0)
            _payments.Add(
                new InvoicePayment(
                    Id,
                    TenantId,
                    InvoicePaymentSource.Online,
                    $"{netPrefix}{totalReversedCents}",
                    Money.Create(keepCents, Currency).Value,
                    original.Method,
                    original.PaidAtUtc,
                    Guid.Empty,
                    0
                )
            );

        var from = Status;
        var paidCents = Math.Max(0, AmountPaid.AmountCents - (activeCents - keepCents));
        AmountPaid = Money.Create(paidCents, Currency).Value;
        AmountDue = Money.Create(Math.Max(0, Total.AmountCents - paidCents), Currency).Value;
        if (Status is InvoiceStatus.Paid or InvoiceStatus.PartiallyPaid && paidCents < Total.AmountCents)
        {
            Status =
                paidCents > 0 ? InvoiceStatus.PartiallyPaid
                : SentAtUtc is not null ? InvoiceStatus.Sent
                : InvoiceStatus.Issued;
            // Ya no está pagada: sin recibo ni PDF "pagado".
            PaidAtUtc = null;
            PaidDate = null;
            ReceiptNumber = null;
            ReceiptHash = null;
            PaidPdfFileId = null;
        }

        UpdatedAtUtc = nowUtc;
        if (from != Status)
            RecordStatusChange(from, Status, StatusChangeTrigger.ProviderReversal, why, Guid.Empty, nowUtc);
        return Result.Success(true);
    }

    private void RaisePaid(InvoicePaymentSource? source, Guid? recordedByUserId = null) =>
        AddDomainEvent(
            new InvoicePaidDomainEvent(
                Id,
                TenantId,
                InvoiceNumber,
                CustomerId,
                AmountPaid.AmountCents,
                Currency,
                PaymentMethod ?? ValueObjects.PaymentMethod.Other,
                PaidAtUtc,
                PaidPdfFileId,
                source,
                Customer.Name,
                recordedByUserId
            )
        );

    /// <summary>
    /// Cambio de estado MANUAL por un usuario autorizado (item 6.2). Solo permite transiciones legales
    /// (<see cref="InvoiceStatusTransitions"/>) — nunca any→any — y registra cada una en el rastro de
    /// auditoría. Las transiciones con efectos colaterales (emitir, cobrar, anular) tienen su propio
    /// comando y son rechazadas acá con un error que apunta a la acción correcta. Idempotente: cambiar al
    /// mismo estado es no-op sin auditar.
    /// </summary>
    public Result ChangeStatus(InvoiceStatus target, Guid actorUserId, string? reason, DateTime nowUtc)
    {
        if (DeletedAtUtc is not null)
            return Result.Failure(new Error("Billing.Invoice.Deleted", "A deleted invoice cannot change status."));
        if (Status == target)
            return Result.Success();
        if (ReasonTooLong(reason) is { } tooLong)
            return Result.Failure(tooLong);
        if (!InvoiceStatusTransitions.IsLegal(Status, target))
            return Result.Failure(
                new Error(
                    "Billing.Invoice.IllegalTransition",
                    $"Cannot change an invoice from {Status} to {target}. "
                        + "Use Issue, Record payment or Void for those transitions."
                )
            );

        var from = Status;
        Status = target;
        if (target == InvoiceStatus.Sent)
            SentAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
        LastModifiedBy = actorUserId;
        RecordStatusChange(from, target, StatusChangeTrigger.ManualChange, reason, actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Tope del motivo que escribe la oficina (anular, reemitir, cambiar o corregir estado). Es el de la columna
    /// más corta que lo guarda (<c>InvoicePayments.ReversalReason</c>).</summary>
    public const int ReasonMaxLength = 500;

    private static Error? ReasonTooLong(string? reason) =>
        reason is not null && reason.Trim().Length > ReasonMaxLength
            ? new Error("Billing.Invoice.ReasonTooLong", $"The reason cannot exceed {ReasonMaxLength} characters.")
            : null;

    /// <summary>Estados a los que la oficina puede llevar una factura a mano. <c>PartiallyPaid</c> no: es consecuencia de
    /// los pagos, no una etiqueta que se elija.</summary>
    public static bool IsOverridableTarget(InvoiceStatus target) =>
        target
            is InvoiceStatus.Draft
                or InvoiceStatus.Issued
                or InvoiceStatus.Sent
                or InvoiceStatus.Paid
                or InvoiceStatus.Voided;

    /// <summary>
    /// CORRECCIÓN de estado a gusto de la oficina (cualquier estado → Draft/Issued/Sent/Paid/Voided), con motivo
    /// obligatorio y auditada. Es la salida de escape de la matriz legal de <see cref="ChangeStatus"/>; mantiene
    /// coherentes los datos que cuelgan del estado:
    /// <list type="bullet">
    /// <item>A Draft/Issued/Sent (volver a "sin cobrar"): los pagos vigentes se REVIERTEN —siguen en el historial, con
    /// quién y por qué—, el saldo vuelve al total y el recibo deja de valer. Un cobro online no se devuelve solo: el
    /// resultado lo avisa para que la oficina lo reembolse en el proveedor.</item>
    /// <item>A Draft: se conserva el número (la reemisión lo reutiliza) y los enlaces de cobro se retiran.</item>
    /// <item>A Paid: si queda saldo se registra un pago manual por ese saldo (recibo y aviso de "pagada" salen como
    /// siempre); si no queda, se marca pagada.</item>
    /// <item>A Voided: igual que anular — los pagos se conservan.</item>
    /// <item>Sale de Voided: se limpia la fecha y el motivo de anulación.</item>
    /// </list>
    /// Una factura que nunca se emitió no tiene número: se emite, no se "corrige". Idempotente: mismo estado = no-op.
    /// </summary>
    public Result<StatusOverrideOutcome> OverrideStatus(
        InvoiceStatus target,
        string? reason,
        DateTime nowUtc,
        Guid actorUserId
    )
    {
        if (DeletedAtUtc is not null)
            return Result.Failure<StatusOverrideOutcome>(
                new Error("Billing.Invoice.Deleted", "A deleted invoice cannot change status.")
            );

        var why = reason?.Trim();
        if (string.IsNullOrEmpty(why) || why.Length < 3)
            return Result.Failure<StatusOverrideOutcome>(
                new Error("Billing.Invoice.ReasonRequired", "A reason of at least 3 characters is required.")
            );
        if (ReasonTooLong(why) is { } tooLong)
            return Result.Failure<StatusOverrideOutcome>(tooLong);

        if (!IsOverridableTarget(target))
            return Result.Failure<StatusOverrideOutcome>(
                new Error(
                    "Billing.Invoice.StatusNotSettable",
                    $"An invoice can't be set to {target} by hand: that status follows from its payments."
                )
            );

        if (Status == target)
            return Result.Success(StatusOverrideOutcome.NoChange);

        // Su crédito ya pasó al reemplazo: revivirla dejaría dos facturas cobradas con el mismo dinero.
        if (ReplacedByInvoiceId is not null)
            return Result.Failure<StatusOverrideOutcome>(
                new Error(
                    "Billing.Invoice.Replaced",
                    "This invoice was replaced by another one. Correct the replacement instead."
                )
            );

        if (InvoiceNumber is null)
            return Result.Failure<StatusOverrideOutcome>(
                new Error(
                    "Billing.Invoice.NeverIssued",
                    "This draft was never issued and has no number. Issue it first."
                )
            );

        var from = Status;
        var reversed = new List<InvoicePayment>();
        var paymentRecorded = false;

        if (from == InvoiceStatus.Voided)
        {
            VoidedAtUtc = null;
            VoidReason = null;
        }

        // Volver a "sin cobrar": los pagos vigentes se revierten y lo pagado vuelve a cero.
        if (target is InvoiceStatus.Draft or InvoiceStatus.Issued or InvoiceStatus.Sent)
        {
            // Factura anterior a la tabla de pagos: lo pagado sin fila entra como pago Legacy para que quede en el historial.
            var untrackedCents =
                AmountPaid.AmountCents - _payments.Where(p => p.IsActive).Sum(p => p.Amount.AmountCents);
            if (untrackedCents > 0)
                _payments.Add(
                    new InvoicePayment(
                        Id,
                        TenantId,
                        InvoicePaymentSource.Legacy,
                        $"legacy:{Guid.NewGuid():N}",
                        Money.Create(untrackedCents, Currency).Value,
                        PaymentMethod ?? ValueObjects.PaymentMethod.Other,
                        PaidAtUtc ?? UpdatedAtUtc,
                        Guid.Empty,
                        0
                    )
                );

            foreach (var payment in _payments.Where(p => p.IsActive))
            {
                payment.Reverse(why, nowUtc, actorUserId);
                reversed.Add(payment);
            }

            ResetPaidState();
        }

        switch (target)
        {
            case InvoiceStatus.Draft:
                SentAtUtc = null;
                foreach (var link in _paymentLinks)
                    link.Supersede(nowUtc);
                PaymentLinkSyncedDue = null;
                break;
            case InvoiceStatus.Issued:
                SentAtUtc = null;
                break;
            case InvoiceStatus.Sent:
                SentAtUtc = nowUtc;
                break;
            case InvoiceStatus.Voided:
                VoidedAtUtc = nowUtc;
                VoidReason = why;
                break;
        }

        if (target == InvoiceStatus.Paid)
        {
            // Una factura que estaba en borrador o anulada pasa primero por "emitida": ApplyPayment solo cobra estados cobrables.
            if (from is InvoiceStatus.Draft or InvoiceStatus.Voided)
            {
                Status = InvoiceStatus.Issued;
                RecordStatusChange(
                    from,
                    InvoiceStatus.Issued,
                    StatusChangeTrigger.StatusOverride,
                    why,
                    actorUserId,
                    nowUtc
                );
                from = InvoiceStatus.Issued;
            }

            var dueCents = Math.Max(0, Total.AmountCents - AmountPaid.AmountCents);
            if (dueCents > 0)
            {
                var applied = ApplyPayment(
                    InvoicePaymentSource.Manual,
                    $"status-override:{Guid.NewGuid():N}",
                    Money.Create(dueCents, Currency).Value,
                    ValueObjects.PaymentMethod.Other,
                    nowUtc,
                    actorUserId,
                    StatusChangeTrigger.StatusOverride,
                    why
                );
                if (applied.IsFailure)
                    return Result.Failure<StatusOverrideOutcome>(applied.Error);
                paymentRecorded = true;
            }
            else
            {
                // Ya está cubierta por sus pagos: solo falta la etiqueta, el recibo y el aviso.
                var paidCents = AmountPaid.AmountCents;
                var last = _payments.Where(p => p.IsActive).OrderBy(p => p.PaidAtUtc).LastOrDefault();
                Status = InvoiceStatus.Paid;
                IssueReceipt(
                    paidCents,
                    last?.Method ?? PaymentMethod ?? ValueObjects.PaymentMethod.Other,
                    last?.PaidAtUtc ?? nowUtc
                );
                RecordStatusChange(
                    from,
                    InvoiceStatus.Paid,
                    StatusChangeTrigger.StatusOverride,
                    why,
                    actorUserId,
                    nowUtc
                );
                RaisePaid(last?.Source);
            }
        }
        else
        {
            Status = target;
            RecordStatusChange(from, target, StatusChangeTrigger.StatusOverride, why, actorUserId, nowUtc);
        }

        UpdatedAtUtc = nowUtc;
        LastModifiedBy = actorUserId;
        return Result.Success(new StatusOverrideOutcome(true, reversed, paymentRecorded));
    }

    /// <summary>Deja la factura sin cobrar: lo pagado a cero, saldo = total, y sin recibo ni PDF "pagado".</summary>
    private void ResetPaidState()
    {
        AmountPaid = Money.Zero(Currency);
        AmountDue = Total;
        PaidAtUtc = null;
        PaidDate = null;
        ReceiptNumber = null;
        ReceiptHash = null;
        PaidPdfFileId = null;
    }

    /// <summary>Motivo de la anulación cuando la reemisión no trae uno.</summary>
    public const string DefaultReissueReason = "Replaced by a corrected invoice.";

    /// <summary>Reemisión (item 6.3): borrador con copia fiel de cliente, moneda, líneas (con su CatalogItemId,
    /// para rehacer el stock al emitir), notas, emisor y condiciones de cobro.</summary>
    public Result<Invoice> CreateReplacementDraft(Guid actorUserId, DateTime nowUtc) =>
        CreateDraft(
            TenantId,
            actorUserId,
            Customer,
            Currency,
            [
                .. _lines.Select(l => new DraftInvoiceLine(
                    l.Description,
                    l.Quantity,
                    l.UnitAmount.AmountCents,
                    l.TaxBasisPoints,
                    l.CatalogItemId
                )),
            ],
            Notes,
            nowUtc,
            Issuer,
            GetTermsSnapshot()
        );

    /// <summary>Reemisión (item 6.3): enlaza esta factura con <paramref name="replacement"/>, le arrastra lo
    /// cobrado como crédito y anula esta. Devuelve el motivo de la anulación. <see cref="AmountPaid"/> es la
    /// suma de <see cref="Payments"/>, y también cubre las facturas previas a esa tabla.</summary>
    public Result<string> ReissueAs(Invoice replacement, string? reason, DateTime nowUtc, Guid actorUserId)
    {
        // Antes de enlazar: un motivo inválido no debe dejar el reemplazo a medio marcar.
        if (ReasonTooLong(reason) is { } tooLong)
            return Result.Failure<string>(tooLong);

        var linked = replacement.LinkAsReplacementFor(Id, AmountPaid.AmountCents, nowUtc);
        if (linked.IsFailure)
            return Result.Failure<string>(linked.Error);

        var marked = MarkReplacedBy(replacement.Id, nowUtc);
        if (marked.IsFailure)
            return Result.Failure<string>(marked.Error);

        var voidReason = string.IsNullOrWhiteSpace(reason) ? DefaultReissueReason : reason.Trim();
        var voided = Void(voidReason, nowUtc, actorUserId);
        return voided.IsFailure ? Result.Failure<string>(voided.Error) : Result.Success(voidReason);
    }

    /// <summary>Marca esta factura como reemplazada. No permite reemplazar un borrador (se edita o se borra) ni una
    /// ya reemplazada.</summary>
    private Result MarkReplacedBy(Guid replacementId, DateTime nowUtc)
    {
        if (DeletedAtUtc is not null)
            return Result.Failure(new Error("Billing.Invoice.Deleted", "A deleted invoice cannot be reissued."));
        if (Status == InvoiceStatus.Draft)
            return Result.Failure(
                new Error("Billing.Invoice.NotReissuable", "A draft invoice is edited or deleted, not reissued.")
            );
        if (ReplacedByInvoiceId is not null)
            return Result.Failure(
                new Error("Billing.Invoice.AlreadyReplaced", "This invoice was already replaced by another one.")
            );

        ReplacedByInvoiceId = replacementId;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>Reemisión (item 6.3), lado REEMPLAZO: enlaza este borrador con la original a la que sustituye
    /// y arrastra el crédito (el pago ya cobrado) que se aplicará al emitirlo.</summary>
    public Result LinkAsReplacementFor(Guid originalInvoiceId, long carriedCreditCents, DateTime nowUtc)
    {
        if (Status != InvoiceStatus.Draft)
            return Result.Failure(
                new Error("Billing.Invoice.NotDraft", "Only a draft can be linked as a replacement.")
            );
        ReplacesInvoiceId = originalInvoiceId;
        CarriedCreditCents = carriedCreditCents < 0 ? 0 : carriedCreditCents;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>Aplica el crédito arrastrado (item 6.3) tras emitir el reemplazo: traslada el pago ya
    /// cobrado a la factura nueva → queda Paid si cubre el total, o PartiallyPaid si el total nuevo es
    /// mayor (queda saldo por cobrar con el link nuevo). No-op si no hay crédito. Se registra como pago
    /// <see cref="InvoicePaymentSource.CarriedCredit"/> con referencia a la factura original.</summary>
    public Result ApplyCarriedCredit(DateTime nowUtc)
    {
        if (CarriedCreditCents <= 0)
            return Result.Success();
        var credit = Money.Create(CarriedCreditCents, Currency).Value;
        CarriedCreditCents = 0;
        return ApplyPayment(
            InvoicePaymentSource.CarriedCredit,
            (ReplacesInvoiceId ?? Id).ToString(),
            credit,
            ValueObjects.PaymentMethod.Other,
            nowUtc,
            Guid.Empty
        );
    }

    /// <summary>Anexa una fila al rastro de auditoría de estado. Lo llaman los métodos de transición
    /// (fábrica, Issue, ApplyPayment, Void, ChangeStatus) — así el historial queda completo en el dominio.</summary>
    private void RecordStatusChange(
        InvoiceStatus? from,
        InvoiceStatus to,
        string trigger,
        string? reason,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        _statusChanges.Add(new InvoiceStatusChange(Id, from, to, trigger, reason, actorUserId, nowUtc));
        // Cada fila de auditoría lleva su aviso: la lista de la oficina se actualiza sin recargar.
        AddDomainEvent(
            new InvoiceStatusChangedDomainEvent(Id, TenantId, InvoiceNumber, from, to, trigger, actorUserId, nowUtc)
        );
    }

    /// <summary>
    /// PB-07: el cliente se borró. La factura se conserva con importes, número y líneas, pero el snapshot del cliente
    /// queda solo con su id y el nombre de reemplazo. El texto libre (notas, motivos) se vacía y las líneas dejan de
    /// nombrarlo. Devuelve false si ya estaba así (reintento).
    /// </summary>
    public bool EraseCustomerData(string erasedName)
    {
        var changed = false;
        if (Customer.Name != erasedName)
        {
            var redactor = CustomerTextRedactor.For(Customer, erasedName);
            foreach (var line in _lines)
                changed |= line.RedactDescription(redactor);
        }

        if (Notes is not null || Summary is not null || VoidReason is not null)
        {
            Notes = null;
            Summary = null;
            VoidReason = null;
            changed = true;
        }
        foreach (var change in _statusChanges)
            changed |= change.ClearReason();
        foreach (var payment in _payments)
            changed |= payment.ClearReversalReason();

        var erased = new CustomerSnapshot(CustomerId, erasedName, null, null, null, null);
        if (Customer != erased)
        {
            Customer = erased;
            changed = true;
        }
        return changed;
    }

    /// <summary>Hash de verificación del recibo (SHA-256 hex). Reproducible: cualquiera con los mismos
    /// datos del pago obtiene el mismo hash → sirve para verificar que el recibo no fue alterado.</summary>
    private string ComputeReceiptHash(long amountCents, ValueObjects.PaymentMethod method, DateTime paidAtUtc)
    {
        // El Kind no entra al hash: una fecha leída de la base viene sin "Z" (TZ05-H7).
        var utc =
            paidAtUtc.Kind == DateTimeKind.Local
                ? paidAtUtc.ToUniversalTime()
                : DateTime.SpecifyKind(paidAtUtc, DateTimeKind.Utc);
        var canonical = $"{TenantId:N}|{Id:N}|{InvoiceNumber}|{amountCents}|{Currency}|{method}|{utc:O}";
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(bytes);
    }
}

/// <summary>Línea de entrada para crear un borrador. El impuesto se deriva de los basis points;
/// Billing no recalcula reglas fiscales, solo el prorrateo aritmético.</summary>
public sealed record DraftInvoiceLine(
    string Description,
    int Quantity,
    long UnitAmountCents,
    int TaxBasisPoints,
    Guid? CatalogItemId = null
);
