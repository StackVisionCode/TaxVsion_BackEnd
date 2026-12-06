namespace TaxVision.Documents.Infrastructure.Rendering;

/// <summary>
/// Catálogo de plantillas EMBEBIDAS para el primer slice E2E. La decisión de diseño es "plantillas en
/// BD versionada" (DocumentTemplateVersions); ese aggregate + su seeding llegan en una fase posterior.
/// Mientras tanto, el slice resuelve billing.invoice.v1 desde acá para poder generar de punta a punta
/// sin bloquear en la capa de plantillas. La clave/versión coinciden con lo que se persistirá en BD.
/// </summary>
internal static class EmbeddedDocumentTemplates
{
    public static bool TryGet(string templateKey, int version, out string source)
    {
        if (string.Equals(templateKey, "billing.invoice.v1", StringComparison.OrdinalIgnoreCase) && version == 1)
        {
            source = InvoiceV1;
            return true;
        }

        if (string.Equals(templateKey, "saas.receipt.v1", StringComparison.OrdinalIgnoreCase) && version == 1)
        {
            source = SaaSReceiptV1;
            return true;
        }

        if (string.Equals(templateKey, "onboarding.receipt.v1", StringComparison.OrdinalIgnoreCase) && version == 1)
        {
            source = OnboardingReceiptV1;
            return true;
        }

        if (
            string.Equals(templateKey, "client_form.submission_summary.v1", StringComparison.OrdinalIgnoreCase)
            && version == 1
        )
        {
            source = ClientFormSummaryV1;
            return true;
        }

        source = string.Empty;
        return false;
    }

    // Liquid (Fluid). Los datos llegan bajo la variable "invoice" (ver ProcessInvoiceGenerationHandler).
    // Teléfono/correo/web del emisor y los ajustes de facturación (plazo, instrucciones): el "and" cubre
    // datos viejos sin la clave (nil), que != "" daría true. Las instrucciones se escapan (texto del tenant).
    // HTML autocontenido, apto para impresión A4; sin recursos externos (CSP del motor: nada de red/FS).
    private const string InvoiceV1 = """
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <title>Invoice {{ invoice.number }}</title>
          <style>
            :root { --brand: {{ invoice.brandColor }}; }
            * { box-sizing: border-box; }
            body { font-family: 'Helvetica Neue', Arial, sans-serif; color: #1f2933; margin: 0; padding: 32px; font-size: 12px; }
            .header { display: flex; justify-content: space-between; align-items: flex-start; border-bottom: 2px solid var(--brand); padding-bottom: 16px; }
            .header h1 { margin: 0; font-size: 26px; color: var(--brand); letter-spacing: 1px; }
            .logo { max-height: 56px; max-width: 220px; margin-bottom: 8px; display: block; }
            .meta { text-align: right; font-size: 12px; }
            .meta strong { font-size: 14px; }
            .parties { display: flex; justify-content: space-between; margin: 24px 0; gap: 24px; }
            .party { width: 48%; }
            .party h2 { font-size: 11px; text-transform: uppercase; color: #6b7280; margin: 0 0 6px; letter-spacing: .5px; }
            .party p { margin: 2px 0; }
            table { width: 100%; border-collapse: collapse; margin-top: 8px; }
            th { text-align: left; background: #f3f4f6; padding: 8px; font-size: 11px; text-transform: uppercase; color: #374151; }
            td { padding: 8px; border-bottom: 1px solid #e5e7eb; }
            td.num, th.num { text-align: right; }
            .totals { margin-top: 16px; width: 260px; margin-left: auto; }
            .totals div { display: flex; justify-content: space-between; padding: 4px 0; }
            .totals .grand { border-top: 2px solid var(--brand); margin-top: 6px; padding-top: 8px; font-size: 15px; font-weight: bold; color: var(--brand); }
            .notes { margin-top: 28px; font-size: 11px; color: #6b7280; }
            .footer { margin-top: 40px; text-align: center; font-size: 10px; color: #9ca3af; }
            .instructions { margin-top: 24px; padding: 12px 16px; border: 1px solid #e5e7eb; border-radius: 8px; }
            .instructions h3 { margin: 0 0 6px; font-size: 11px; text-transform: uppercase; color: #6b7280; letter-spacing: .5px; }
            .instructions p { margin: 0; white-space: pre-line; }
            /* Marca de agua: capa detrás del contenido, rotada, semitransparente. Chromium la imprime
               en el PDF tal cual. El color/texto salen del estado que manda Billing. */
            .watermark { position: fixed; top: 50%; left: 50%; transform: translate(-50%, -50%) rotate(-30deg);
              font-size: 120px; font-weight: 800; letter-spacing: 6px; opacity: .12; z-index: 0;
              pointer-events: none; text-transform: uppercase; }
            .watermark.paid { color: #16a34a; }
            .watermark.overdue { color: #dc2626; }
            .watermark.cancelled { color: #6b7280; }
            body > *:not(.watermark) { position: relative; z-index: 1; }
            .badge { display: inline-block; padding: 3px 10px; border-radius: 999px; font-size: 11px;
              font-weight: 700; text-transform: uppercase; letter-spacing: .5px; }
            .badge.paid { background: #dcfce7; color: #15803d; }
            .badge.overdue { background: #fee2e2; color: #b91c1c; }
            .badge.pending { background: #fef9c3; color: #a16207; }
            .badge.cancelled { background: #f3f4f6; color: #4b5563; }
            .paid-note { margin-top: 16px; color: #15803d; font-weight: 600; font-size: 12px; }
            .receipt { margin-top: 12px; padding: 14px 16px; border: 1px solid #bbf7d0; background: #f0fdf4; border-radius: 8px; }
            .receipt-title { font-size: 12px; font-weight: 700; color: #15803d; margin-bottom: 8px; text-transform: uppercase; letter-spacing: 0.04em; }
            .receipt-row { display: flex; justify-content: space-between; gap: 12px; font-size: 11px; padding: 3px 0; }
            .receipt-row span { color: #6b7280; }
            .receipt-row code { font-family: monospace; font-size: 9.5px; color: #166534; word-break: break-all; text-align: right; }
            .pay { margin-top: 24px; padding: 16px; border: 1px solid #bfdbfe; background: #eff6ff; border-radius: 8px; }
            .pay h3 { margin: 0 0 8px; font-size: 13px; color: #1e40af; }
            .pay { display: flex; gap: 16px; align-items: center; }
            .pay .pay-body { flex: 1; }
            .pay-btn { display: inline-block; background: var(--brand); color: #fff; text-decoration: none;
              padding: 10px 22px; border-radius: 6px; font-weight: 700; font-size: 13px; }
            .pay-url { margin-top: 8px; font-size: 10px; color: #3b82f6; word-break: break-all; }
            .pay-qr { width: 104px; height: 104px; flex-shrink: 0; }
            .pay-qr img { width: 104px; height: 104px; display: block; }
            .pay-qr span { display: block; text-align: center; font-size: 9px; color: #6b7280; margin-top: 2px; }
          </style>
        </head>
        <body>
          {% if invoice.status == "Paid" %}<div class="watermark paid">Paid</div>
          {% elsif invoice.status == "Voided" %}<div class="watermark cancelled">Void</div>
          {% elsif invoice.status == "Overdue" %}<div class="watermark overdue">Overdue</div>{% endif %}

          <div class="header">
            <div>
              {% if invoice.logo != "" %}<img class="logo" src="{{ invoice.logo }}" alt="{{ invoice.displayName }}" />{% endif %}
              <h1>INVOICE</h1>
              <p>{{ invoice.displayName }}</p>
            </div>
            <div class="meta">
              <strong>No. {{ invoice.number }}</strong><br />
              Issued: {{ invoice.issueDate }}<br />
              {% if invoice.dueDate != "" %}Due: {{ invoice.dueDate }}<br />{% endif %}
              {% if invoice.paymentTerms and invoice.paymentTerms != "" %}Terms: {{ invoice.paymentTerms }}<br />{% endif %}
              Tax year: {{ invoice.taxYear }}<br />
              {% if invoice.status == "Paid" %}<span class="badge paid">Paid</span>
              {% elsif invoice.status == "Voided" %}<span class="badge cancelled">Void</span>
              {% elsif invoice.status == "PartiallyPaid" %}<span class="badge pending">Partially paid</span>
              {% elsif invoice.status == "Overdue" %}<span class="badge overdue">Overdue</span>
              {% else %}<span class="badge pending">Pending</span>{% endif %}
            </div>
          </div>

          <div class="parties">
            <div class="party">
              <h2>From</h2>
              <p><strong>{{ invoice.issuer.name }}</strong></p>
              {% if invoice.issuer.taxId != "" %}<p>Tax ID: {{ invoice.issuer.taxId }}</p>{% endif %}
              {% if invoice.issuer.address != "" %}<p>{{ invoice.issuer.address }}</p>{% endif %}
              {% if invoice.issuer.phone and invoice.issuer.phone != "" %}<p>{{ invoice.issuer.phone }}</p>{% endif %}
              {% if invoice.issuer.email and invoice.issuer.email != "" %}<p>{{ invoice.issuer.email }}</p>{% endif %}
              {% if invoice.issuer.website and invoice.issuer.website != "" %}<p>{{ invoice.issuer.website }}</p>{% endif %}
            </div>
            <div class="party">
              <h2>Bill to</h2>
              <p><strong>{{ invoice.customer.name }}</strong></p>
              {% if invoice.customer.taxId != "" %}<p>Tax ID: {{ invoice.customer.taxId }}</p>{% endif %}
              {% if invoice.customer.address != "" %}<p>{{ invoice.customer.address }}</p>{% endif %}
            </div>
          </div>

          <table>
            <thead>
              <tr>
                <th>Description</th>
                <th class="num">Qty</th>
                <th class="num">Price</th>
                <th class="num">Amount</th>
              </tr>
            </thead>
            <tbody>
              {% for line in invoice.lines %}
              <tr>
                <td>{{ line.description }}</td>
                <td class="num">{{ line.quantity }}</td>
                <td class="num">{{ line.unitPrice }} {{ invoice.currency }}</td>
                <td class="num">{{ line.amount }} {{ invoice.currency }}</td>
              </tr>
              {% endfor %}
            </tbody>
          </table>

          <div class="totals">
            <div><span>Subtotal</span><span>{{ invoice.subtotal }} {{ invoice.currency }}</span></div>
            <div><span>Tax</span><span>{{ invoice.taxAmount }} {{ invoice.currency }}</span></div>
            {% for adj in invoice.adjustments %}
            <div><span>{{ adj.label }}</span><span>-{{ adj.amount }} {{ invoice.currency }}</span></div>
            {% endfor %}
            <div class="grand"><span>Total</span><span>{{ invoice.total }} {{ invoice.currency }}</span></div>
            {% if invoice.hasPayments %}
            <div><span>Paid</span><span>{{ invoice.amountPaid }} {{ invoice.currency }}</span></div>
            <div class="grand"><span>Balance due</span><span>{{ invoice.amountDue }} {{ invoice.currency }}</span></div>
            {% endif %}
          </div>

          {% if invoice.settlementType == "FullyCoveredByCode" %}
          <div class="paid-note">✓ Fully covered by code — no payment required.</div>
          {% endif %}

          {% if invoice.status == "Paid" %}
          <div class="paid-note">✓ Invoice paid{% if invoice.paidDate != "" %} on {{ invoice.paidDate }}{% endif %}. No action required.</div>
          {% if invoice.receiptNumber != "" %}
          <div class="receipt">
            <div class="receipt-title">Payment receipt</div>
            <div class="receipt-row"><span>Receipt no.</span><strong>{{ invoice.receiptNumber }}</strong></div>
            <div class="receipt-row"><span>Verification hash (SHA-256)</span><code>{{ invoice.receiptHash }}</code></div>
          </div>
          {% endif %}
          {% elsif invoice.paymentUrl != "" %}
          <div class="pay">
            <div class="pay-body">
              <h3>Pay this invoice</h3>
              <a class="pay-btn" href="{{ invoice.paymentUrl }}">Pay {{ invoice.total }} {{ invoice.currency }}</a>
              <div class="pay-url">{{ invoice.paymentUrl }}</div>
            </div>
            {% if invoice.paymentQr != "" %}<div class="pay-qr"><img src="{{ invoice.paymentQr }}" alt="Payment QR" /><span>Scan to pay</span></div>{% endif %}
          </div>
          {% endif %}

          {% if invoice.paymentInstructions and invoice.paymentInstructions != "" and invoice.status != "Paid" and invoice.status != "Voided" %}
          <div class="instructions">
            <h3>Payment instructions</h3>
            <p>{{ invoice.paymentInstructions | escape }}</p>
          </div>
          {% endif %}

          {% if invoice.notes != "" %}<div class="notes">{{ invoice.notes }}</div>{% endif %}

          <div class="footer">{{ invoice.footer }}</div>
        </body>
        </html>
        """;

    // PayFlow (Fase 10). Datos bajo la variable "receipt" (ver ProcessOnboardingReceiptGenerationHandler).
    // Emisor = la plataforma (issuer.*, config PlatformIssuer). El logo (issuer.logo) es el system header
    // logo que administra el PlatformAdmin en Scribe — la misma marca que usan los correos.
    /// <summary>Recibo de una compra SaaS de un tenant existente. Mismo diseño que el de onboarding —
    /// le factura a la oficina en vez de a una persona, y el concepto es lo que se cobró.</summary>
    private const string SaaSReceiptV1 = """
        <!DOCTYPE html>
        <html lang="{{ receipt.language }}">
        <head>
          <meta charset="utf-8" />
          <title>{{ receipt.text.title }} {{ receipt.transactionReferenceMask }}</title>
          <style>
            :root {
              --brand: #0074d4; --brand-dark: #0a2540; --ink: #1f2933; --muted: #64748b;
              --line: #e6eaf0; --ok: #15803d; --ok-bg: #f0fdf4; --ok-border: #bbf7d0;
            }
            * { box-sizing: border-box; }
            body { font-family: 'Helvetica Neue', Arial, sans-serif; color: var(--ink); margin: 0; padding: 40px 44px; font-size: 12px; -webkit-print-color-adjust: exact; print-color-adjust: exact; }

            .top { display: flex; justify-content: space-between; align-items: flex-start; padding-bottom: 20px; }
            .brand { display: flex; align-items: center; gap: 12px; }
            .brand .logo { max-height: 44px; max-width: 180px; display: block; }
            .brand .wordmark { font-size: 18px; font-weight: 800; letter-spacing: .2px; color: var(--brand-dark); line-height: 1.1; }
            .doc-meta { text-align: right; }
            .doc-meta .kicker { font-size: 10px; font-weight: 700; letter-spacing: .16em; text-transform: uppercase; color: var(--brand); }
            .doc-meta h1 { margin: 2px 0 8px; font-size: 22px; font-weight: 800; color: var(--brand-dark); letter-spacing: .3px; }
            .doc-meta .ref { font-size: 11px; color: var(--muted); }
            .doc-meta .ref b { color: var(--ink); font-weight: 600; }
            .accent { height: 4px; border-radius: 3px; background: linear-gradient(90deg, var(--brand) 0%, #4aa3e8 60%, #bfe0f7 100%); }

            .paid { margin: 22px 0 26px; display: flex; align-items: center; gap: 12px; padding: 14px 18px; background: var(--ok-bg); border: 1px solid var(--ok-border); border-radius: 12px; }
            .paid .check { width: 30px; height: 30px; border-radius: 999px; background: var(--ok); color: #fff; display: flex; align-items: center; justify-content: center; font-size: 16px; font-weight: 800; flex-shrink: 0; }
            .paid .txt strong { display: block; color: var(--ok); font-size: 13px; }
            .paid .txt span { color: #3f6b4f; font-size: 11px; }
            .paid .amt { margin-left: auto; text-align: right; }
            .paid .amt .n { font-size: 22px; font-weight: 800; color: var(--brand-dark); letter-spacing: .2px; }
            .paid .amt .c { font-size: 10.5px; color: var(--muted); text-transform: uppercase; letter-spacing: .08em; }

            .parties { display: flex; gap: 28px; margin-bottom: 26px; }
            .party { flex: 1; }
            .party h2 { font-size: 9.5px; text-transform: uppercase; letter-spacing: .1em; color: var(--muted); margin: 0 0 8px; font-weight: 700; }
            .party .name { font-size: 13px; font-weight: 700; color: var(--brand-dark); }
            .party p { margin: 3px 0; color: #47546a; line-height: 1.5; }
            .party .sub { color: var(--muted); font-size: 10.5px; }

            table { width: 100%; border-collapse: collapse; margin-bottom: 4px; }
            thead th { text-align: left; font-size: 9.5px; text-transform: uppercase; letter-spacing: .08em; color: var(--muted); font-weight: 700; padding: 0 0 10px; border-bottom: 1.5px solid var(--brand-dark); }
            thead th.num { text-align: right; }
            tbody td { padding: 14px 0; border-bottom: 1px solid var(--line); vertical-align: top; }
            tbody td.num { text-align: right; font-variant-numeric: tabular-nums; }
            .item-name { font-weight: 700; color: var(--brand-dark); font-size: 12.5px; }
            .item-desc { color: var(--muted); font-size: 10.5px; margin-top: 3px; }

            .totals { width: 260px; margin-left: auto; margin-top: 14px; }
            .totals .r { display: flex; justify-content: space-between; gap: 16px; padding: 5px 0; color: #47546a; }
            .totals .r span:last-child { white-space: nowrap; }
            .totals .grand { margin-top: 8px; padding-top: 12px; border-top: 2px solid var(--brand-dark); font-size: 15px; font-weight: 800; color: var(--brand-dark); }
            .totals .grand .g { font-variant-numeric: tabular-nums; }

            .details { margin-top: 30px; border: 1px solid var(--line); border-radius: 12px; overflow: hidden; }
            .details .h { background: #f7f9fc; padding: 10px 16px; font-size: 9.5px; text-transform: uppercase; letter-spacing: .1em; color: var(--muted); font-weight: 700; border-bottom: 1px solid var(--line); }
            .details .grid { display: flex; flex-wrap: wrap; }
            .details .cell { width: 50%; padding: 12px 16px; border-bottom: 1px solid var(--line); }
            .details .cell:nth-child(odd) { border-right: 1px solid var(--line); }
            .details .cell .k { font-size: 10px; color: var(--muted); margin-bottom: 3px; }
            .details .cell .v { font-size: 12px; color: var(--ink); font-weight: 600; }
            .details .cell .v code { font-family: 'SF Mono', Consolas, monospace; font-size: 10.5px; color: var(--brand-dark); word-break: break-all; }

            .foot { margin-top: 36px; padding-top: 18px; border-top: 1px solid var(--line); display: flex; justify-content: space-between; align-items: flex-end; gap: 24px; }
            .foot .legal { font-size: 9.5px; color: var(--muted); line-height: 1.6; max-width: 64%; }
            .foot .legal b { color: #47546a; }
            .foot .verify { text-align: right; font-size: 9px; color: var(--muted); }
            .foot .verify .hash { font-family: 'SF Mono', Consolas, monospace; color: #94a3b8; word-break: break-all; max-width: 190px; display: inline-block; }
          </style>
        </head>
        <body>
          <div class="top">
            <div class="brand">
              {% if receipt.issuer.logo != "" %}<img class="logo" src="{{ receipt.issuer.logo }}" alt="{{ receipt.issuer.name }}" />{% else %}<div class="wordmark">{{ receipt.issuer.name }}</div>{% endif %}
            </div>
            <div class="doc-meta">
              <div class="kicker">{{ receipt.text.kicker }}</div>
              <h1>{{ receipt.text.paid }}</h1>
              <div class="ref"><b>{{ receipt.text.ref }}</b> {{ receipt.transactionReferenceMask }}</div>
              <div class="ref"><b>{{ receipt.text.date }}</b> {{ receipt.paidAt }}</div>
            </div>
          </div>
          <div class="accent"></div>

          <div class="paid">
            <div class="check">&#10003;</div>
            <div class="txt">
              <strong>{{ receipt.text.confirmed }}</strong>
              <span>{{ receipt.text.proof }}</span>
            </div>
            <div class="amt">
              <div class="n">{{ receipt.price }}</div>
              <div class="c">{{ receipt.currency }}</div>
            </div>
          </div>

          <div class="parties">
            <div class="party">
              <h2>{{ receipt.text.billedTo }}</h2>
              {% if receipt.billedTo.legalName != "" %}
              <div class="name">{{ receipt.billedTo.legalName }}</div>
              {% if receipt.officeName != "" and receipt.officeName != receipt.billedTo.legalName %}<p>{{ receipt.text.dba }} {{ receipt.officeName }}</p>{% endif %}
              {% else %}
              <div class="name">{{ receipt.officeName }}</div>
              {% endif %}
              {% if receipt.billedTo.ein != "" %}<p>{{ receipt.text.ein }} {{ receipt.billedTo.ein }}</p>{% endif %}
              {% if receipt.billedTo.address != "" %}<p>{{ receipt.billedTo.address }}</p>{% endif %}
              <p class="sub">{{ receipt.text.office }}</p>
            </div>
            <div class="party">
              <h2>{{ receipt.text.issuedBy }}</h2>
              <div class="name">{{ receipt.issuer.name }}</div>
              {% if receipt.issuer.taxId != "" %}<p>{{ receipt.issuer.taxId }}</p>{% endif %}
              {% if receipt.issuer.addressLine1 != "" %}<p>{{ receipt.issuer.addressLine1 }}, {{ receipt.issuer.city }}, {{ receipt.issuer.state }} {{ receipt.issuer.postalCode }}, {{ receipt.issuer.country }}</p>{% endif %}
              <p class="sub">{{ receipt.issuer.email }}{% if receipt.issuer.phone != "" %} &middot; {{ receipt.issuer.phone }}{% endif %}{% if receipt.issuer.website != "" %} &middot; {{ receipt.issuer.website }}{% endif %}</p>
            </div>
          </div>

          {% if receipt.hasDiscounts %}{% assign subtotal = receipt.subtotal %}{% else %}{% assign subtotal = receipt.price %}{% endif %}
          <table>
            <thead>
              <tr>
                <th>{{ receipt.text.description }}</th>
                <th class="num">{{ receipt.text.qty }}</th>
                <th class="num">{{ receipt.text.unitPrice }}</th>
                <th class="num">{{ receipt.text.amount }}</th>
              </tr>
            </thead>
            <tbody>
              {% if receipt.hasLines %}
              {% for line in receipt.lines %}
              <tr>
                <td>
                  <div class="item-name">{{ line.description }}</div>
                  {% if line.detail != "" %}<div class="item-desc">{{ line.detail }}</div>{% endif %}
                  {% if line.discount != "" %}<div class="item-desc">{{ receipt.text.discount }} &minus;{{ line.discount }} {{ receipt.currency }}</div>{% endif %}
                </td>
                <td class="num">{{ line.quantity }}</td>
                <td class="num">{{ line.unitPrice }} {{ receipt.currency }}</td>
                <td class="num">{{ line.amount }} {{ receipt.currency }}</td>
              </tr>
              {% endfor %}
              {% else %}
              <tr>
                <td>
                  <div class="item-name">{{ receipt.description }}</div>
                  {% if receipt.secondaryDescription != "" %}<div class="item-desc">{{ receipt.secondaryDescription }}</div>{% endif %}
                </td>
                <td class="num">{% if receipt.quantity != "" %}{{ receipt.quantity }}{% else %}1{% endif %}</td>
                <td class="num">{% if receipt.unitPrice != "" %}{{ receipt.unitPrice }} {{ receipt.currency }}{% else %}{{ subtotal }} {{ receipt.currency }}{% endif %}</td>
                <td class="num">{{ subtotal }} {{ receipt.currency }}</td>
              </tr>
              {% endif %}
            </tbody>
          </table>

          <div class="totals">
            <div class="r"><span>{{ receipt.text.subtotal }}</span><span>{{ subtotal }} {{ receipt.currency }}</span></div>
            {% if receipt.hasDiscounts %}{% for discount in receipt.discounts %}
            <div class="r"><span>{{ discount.label }}</span><span>&minus;{{ discount.amount }} {{ receipt.currency }}</span></div>
            {% endfor %}{% endif %}
            <div class="r grand"><span>{{ receipt.text.totalPaid }}</span><span class="g">{{ receipt.price }} {{ receipt.currency }}</span></div>
          </div>

          <div class="details">
            <div class="h">{{ receipt.text.paymentDetails }}</div>
            <div class="grid">
              <div class="cell"><div class="k">{{ receipt.text.paymentDate }}</div><div class="v">{{ receipt.paidAt }}</div></div>
              <div class="cell"><div class="k">{{ receipt.text.transactionReference }}</div><div class="v"><code>{{ receipt.transactionReferenceMask }}</code></div></div>
              <div class="cell"><div class="k">{{ receipt.text.status }}</div><div class="v" style="color:#15803d;">{{ receipt.text.statusConfirmed }}</div></div>
            </div>
          </div>

          <div class="foot">
            <div class="legal">
              <b>{{ receipt.issuer.name }}</b> {{ receipt.text.legal }}{% if receipt.issuer.email != "" %} {{ receipt.text.questions }} {{ receipt.issuer.email }}.{% endif %}
            </div>
            <div class="verify">
              {{ receipt.text.transactionRef }}<br />
              <span class="hash">{{ receipt.transactionReferenceMask }}</span>
            </div>
          </div>
        </body>
        </html>
        """;

    // Submission Summary (P-11). Datos bajo "summary" (ver ProcessClientFormSummaryGenerationHandler).
    // NO es un certificado ni una firma legal: el pie lo dice. Branding del tenant (logo/color/nombre).
    private const string ClientFormSummaryV1 = """
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <title>Submission summary — {{ summary.title }}</title>
          <style>
            :root { --brand: {{ summary.brandColor }}; --ink: #1f2933; --muted: #64748b; --line: #e6eaf0; }
            * { box-sizing: border-box; }
            body { font-family: 'Helvetica Neue', Arial, sans-serif; color: var(--ink); margin: 0; padding: 36px 40px; font-size: 12px; -webkit-print-color-adjust: exact; print-color-adjust: exact; }
            .top { display: flex; justify-content: space-between; align-items: flex-start; padding-bottom: 16px; }
            .brand { display: flex; align-items: center; gap: 12px; }
            .brand .logo { max-height: 44px; max-width: 180px; display: block; }
            .brand .wordmark { font-size: 16px; font-weight: 800; color: var(--brand); }
            .doc-meta { text-align: right; }
            .doc-meta .kicker { font-size: 10px; font-weight: 700; letter-spacing: .14em; text-transform: uppercase; color: var(--brand); }
            .doc-meta h1 { margin: 2px 0 6px; font-size: 20px; font-weight: 800; color: var(--ink); }
            .doc-meta .ref { font-size: 11px; color: var(--muted); }
            .accent { height: 4px; border-radius: 3px; background: var(--brand); opacity: .85; }
            .heading { margin: 18px 0 4px; }
            .heading h2 { margin: 0; font-size: 15px; color: var(--ink); }
            .heading .who { color: var(--muted); font-size: 11px; margin-top: 2px; }
            .page { margin-top: 20px; }
            .page > h3 { font-size: 13px; color: var(--brand); margin: 0 0 6px; border-bottom: 1px solid var(--line); padding-bottom: 4px; }
            .section { margin: 12px 0 4px; }
            .section > h4 { font-size: 11px; text-transform: uppercase; letter-spacing: .06em; color: var(--muted); margin: 0 0 6px; }
            table.qa { width: 100%; border-collapse: collapse; margin-bottom: 6px; }
            table.qa td { padding: 6px 8px; border-bottom: 1px solid var(--line); vertical-align: top; }
            table.qa td.q { width: 42%; color: var(--muted); }
            table.qa td.a { color: var(--ink); font-weight: 600; }
            .row { margin: 6px 0 6px 10px; padding: 6px 10px; border-left: 2px solid var(--line); }
            .row .row-label { font-size: 11px; font-weight: 700; color: var(--ink); margin-bottom: 4px; }
            .attachments { margin-top: 20px; }
            .attachments h3 { font-size: 13px; color: var(--brand); margin: 0 0 6px; border-bottom: 1px solid var(--line); padding-bottom: 4px; }
            .attachments ul { margin: 0; padding-left: 18px; }
            .attachments li { padding: 2px 0; }
            .attachments .label { color: var(--muted); }
            .foot { margin-top: 32px; padding-top: 14px; border-top: 1px solid var(--line); font-size: 9.5px; color: var(--muted); line-height: 1.6; }
            /* P-18: caja de firma en su propia ultima pagina. Medidas en mm = ClientFormSignatureAnchor. */
            .sign-page { page-break-before: always; position: relative; height: 100mm; }
            .sign-page h3 { font-size: 13px; color: var(--brand); margin: 0 0 6px; }
            .sign-note { color: var(--muted); font-size: 11px; margin: 0; }
            .sign-box { position: absolute; top: 50mm; left: 0; width: 80mm; height: 24mm; border: 1px dashed var(--line); border-radius: 4px; display: flex; flex-direction: column; justify-content: flex-end; padding: 8px 10px; }
            .sign-line { border-top: 1px solid var(--ink); }
            .sign-caption { font-size: 9.5px; color: var(--muted); margin-top: 4px; }
          </style>
        </head>
        <body>
          <div class="top">
            <div class="brand">
              {% if summary.logo != "" %}<img class="logo" src="{{ summary.logo }}" alt="{{ summary.displayName }}" />{% else %}<div class="wordmark">{{ summary.displayName }}</div>{% endif %}
            </div>
            <div class="doc-meta">
              <div class="kicker">Submission summary</div>
              <h1>{{ summary.title }}</h1>
              {% if summary.completedAt != "" %}<div class="ref">Completed {{ summary.completedAt }}</div>{% endif %}
            </div>
          </div>
          <div class="accent"></div>

          <div class="heading">
            <h2>{{ summary.title }}</h2>
            {% if summary.customerName != "" %}<div class="who">{{ summary.customerName }}</div>{% endif %}
          </div>

          {% for page in summary.pages %}
          <div class="page">
            {% if page.title != "" %}<h3>{{ page.title }}</h3>{% endif %}
            {% for section in page.sections %}
            <div class="section">
              {% if section.title != "" %}<h4>{{ section.title }}</h4>{% endif %}
              {% if section.items.size > 0 %}
              <table class="qa">
                {% for item in section.items %}
                <tr><td class="q">{{ item.label }}</td><td class="a">{{ item.value }}</td></tr>
                {% endfor %}
              </table>
              {% endif %}
              {% for row in section.rows %}
              <div class="row">
                <div class="row-label">{{ row.label }}</div>
                <table class="qa">
                  {% for item in row.items %}
                  <tr><td class="q">{{ item.label }}</td><td class="a">{{ item.value }}</td></tr>
                  {% endfor %}
                </table>
              </div>
              {% endfor %}
            </div>
            {% endfor %}
          </div>
          {% endfor %}

          {% if summary.hasAttachments %}
          <div class="attachments">
            <h3>Attachments</h3>
            <ul>
              {% for a in summary.attachments %}
              <li><span class="label">{{ a.label }}:</span> {{ a.fileName }}</li>
              {% endfor %}
            </ul>
          </div>
          {% endif %}

          <div class="foot">
            Revision {{ summary.revisionNumber }} &middot; Generated on {{ summary.generatedOn }} &middot; This is a copy of the information submitted; it is not a signed or certified document.
          </div>

          {% if summary.showSignatureBox %}
          <div class="sign-page">
            <h3>Signature</h3>
            <p class="sign-note">Sign this document through the secure link we email you.</p>
            <div class="sign-box">
              <div class="sign-line"></div>
              <div class="sign-caption">Signature</div>
            </div>
          </div>
          {% endif %}
        </body>
        </html>
        """;

    // Recibo del alta. Datos bajo "receipt" (ver OnboardingReceiptRenderModel); PRC-08: textos en el idioma del
    // registro (receipt.text) y el ciclo y período del primer pago (receipt.planDetail).
    private const string OnboardingReceiptV1 = """
        <!DOCTYPE html>
        <html lang="{{ receipt.language }}">
        <head>
          <meta charset="utf-8" />
          <title>{{ receipt.text.title }} {{ receipt.transactionReferenceMask }}</title>
          <style>
            :root {
              --brand: #0074d4; --brand-dark: #0a2540; --ink: #1f2933; --muted: #64748b;
              --line: #e6eaf0; --ok: #15803d; --ok-bg: #f0fdf4; --ok-border: #bbf7d0;
            }
            * { box-sizing: border-box; }
            body { font-family: 'Helvetica Neue', Arial, sans-serif; color: var(--ink); margin: 0; padding: 40px 44px; font-size: 12px; -webkit-print-color-adjust: exact; print-color-adjust: exact; }

            .top { display: flex; justify-content: space-between; align-items: flex-start; padding-bottom: 20px; }
            .brand { display: flex; align-items: center; gap: 12px; }
            .brand .logo { max-height: 44px; max-width: 180px; display: block; }
            .brand .wordmark { font-size: 18px; font-weight: 800; letter-spacing: .2px; color: var(--brand-dark); line-height: 1.1; }
            .doc-meta { text-align: right; }
            .doc-meta .kicker { font-size: 10px; font-weight: 700; letter-spacing: .16em; text-transform: uppercase; color: var(--brand); }
            .doc-meta h1 { margin: 2px 0 8px; font-size: 22px; font-weight: 800; color: var(--brand-dark); letter-spacing: .3px; }
            .doc-meta .ref { font-size: 11px; color: var(--muted); }
            .doc-meta .ref b { color: var(--ink); font-weight: 600; }
            .accent { height: 4px; border-radius: 3px; background: linear-gradient(90deg, var(--brand) 0%, #4aa3e8 60%, #bfe0f7 100%); }

            .paid { margin: 22px 0 26px; display: flex; align-items: center; gap: 12px; padding: 14px 18px; background: var(--ok-bg); border: 1px solid var(--ok-border); border-radius: 12px; }
            .paid .check { width: 30px; height: 30px; border-radius: 999px; background: var(--ok); color: #fff; display: flex; align-items: center; justify-content: center; font-size: 16px; font-weight: 800; flex-shrink: 0; }
            .paid .txt strong { display: block; color: var(--ok); font-size: 13px; }
            .paid .txt span { color: #3f6b4f; font-size: 11px; }
            .paid .amt { margin-left: auto; text-align: right; }
            .paid .amt .n { font-size: 22px; font-weight: 800; color: var(--brand-dark); letter-spacing: .2px; }
            .paid .amt .c { font-size: 10.5px; color: var(--muted); text-transform: uppercase; letter-spacing: .08em; }

            .parties { display: flex; gap: 28px; margin-bottom: 26px; }
            .party { flex: 1; }
            .party h2 { font-size: 9.5px; text-transform: uppercase; letter-spacing: .1em; color: var(--muted); margin: 0 0 8px; font-weight: 700; }
            .party .name { font-size: 13px; font-weight: 700; color: var(--brand-dark); }
            .party p { margin: 3px 0; color: #47546a; line-height: 1.5; }
            .party .sub { color: var(--muted); font-size: 10.5px; }

            table { width: 100%; border-collapse: collapse; margin-bottom: 4px; }
            thead th { text-align: left; font-size: 9.5px; text-transform: uppercase; letter-spacing: .08em; color: var(--muted); font-weight: 700; padding: 0 0 10px; border-bottom: 1.5px solid var(--brand-dark); }
            thead th.num { text-align: right; }
            tbody td { padding: 14px 0; border-bottom: 1px solid var(--line); vertical-align: top; }
            tbody td.num { text-align: right; font-variant-numeric: tabular-nums; }
            .item-name { font-weight: 700; color: var(--brand-dark); font-size: 12.5px; }
            .item-desc { color: var(--muted); font-size: 10.5px; margin-top: 3px; }

            .totals { width: 260px; margin-left: auto; margin-top: 14px; }
            .totals .r { display: flex; justify-content: space-between; gap: 16px; padding: 5px 0; color: #47546a; }
            .totals .r span:last-child { white-space: nowrap; }
            .totals .grand { margin-top: 8px; padding-top: 12px; border-top: 2px solid var(--brand-dark); font-size: 15px; font-weight: 800; color: var(--brand-dark); }
            .totals .grand .g { font-variant-numeric: tabular-nums; }

            .details { margin-top: 30px; border: 1px solid var(--line); border-radius: 12px; overflow: hidden; }
            .details .h { background: #f7f9fc; padding: 10px 16px; font-size: 9.5px; text-transform: uppercase; letter-spacing: .1em; color: var(--muted); font-weight: 700; border-bottom: 1px solid var(--line); }
            .details .grid { display: flex; flex-wrap: wrap; }
            .details .cell { width: 50%; padding: 12px 16px; border-bottom: 1px solid var(--line); }
            .details .cell:nth-child(odd) { border-right: 1px solid var(--line); }
            .details .cell .k { font-size: 10px; color: var(--muted); margin-bottom: 3px; }
            .details .cell .v { font-size: 12px; color: var(--ink); font-weight: 600; }
            .details .cell .v code { font-family: 'SF Mono', Consolas, monospace; font-size: 10.5px; color: var(--brand-dark); word-break: break-all; }

            .foot { margin-top: 36px; padding-top: 18px; border-top: 1px solid var(--line); display: flex; justify-content: space-between; align-items: flex-end; gap: 24px; }
            .foot .legal { font-size: 9.5px; color: var(--muted); line-height: 1.6; max-width: 64%; }
            .foot .legal b { color: #47546a; }
            .foot .verify { text-align: right; font-size: 9px; color: var(--muted); }
            .foot .verify .hash { font-family: 'SF Mono', Consolas, monospace; color: #94a3b8; word-break: break-all; max-width: 190px; display: inline-block; }
          </style>
        </head>
        <body>
          <div class="top">
            <div class="brand">
              {% if receipt.issuer.logo != "" %}<img class="logo" src="{{ receipt.issuer.logo }}" alt="{{ receipt.issuer.name }}" />{% else %}<div class="wordmark">{{ receipt.issuer.name }}</div>{% endif %}
            </div>
            <div class="doc-meta">
              <div class="kicker">{{ receipt.text.kicker }}</div>
              <h1>{{ receipt.text.paid }}</h1>
              <div class="ref"><b>{{ receipt.text.ref }}</b> {{ receipt.transactionReferenceMask }}</div>
              <div class="ref"><b>{{ receipt.text.date }}</b> {{ receipt.paidAt }}</div>
            </div>
          </div>
          <div class="accent"></div>

          <div class="paid">
            <div class="check">&#10003;</div>
            <div class="txt">
              <strong>{{ receipt.text.confirmed }}</strong>
              <span>{{ receipt.text.proof }}</span>
            </div>
            <div class="amt">
              <div class="n">{{ receipt.price }}</div>
              <div class="c">{{ receipt.currency }}</div>
            </div>
          </div>

          <div class="parties">
            <div class="party">
              <h2>{{ receipt.text.billedTo }}</h2>
              {% if receipt.officeName and receipt.officeName != "" %}
              <div class="name">{{ receipt.officeName }}</div>
              <p>{{ receipt.text.attn }} {{ receipt.payerName }}</p>
              {% else %}
              <div class="name">{{ receipt.payerName }}</div>
              {% endif %}
              <p>{{ receipt.payerEmail }}</p>
              <p class="sub">{{ receipt.text.customer }}</p>
            </div>
            <div class="party">
              <h2>{{ receipt.text.issuedBy }}</h2>
              <div class="name">{{ receipt.issuer.name }}</div>
              {% if receipt.issuer.taxId != "" %}<p>{{ receipt.issuer.taxId }}</p>{% endif %}
              {% if receipt.issuer.addressLine1 != "" %}<p>{{ receipt.issuer.addressLine1 }}, {{ receipt.issuer.city }}, {{ receipt.issuer.state }} {{ receipt.issuer.postalCode }}, {{ receipt.issuer.country }}</p>{% endif %}
              <p class="sub">{{ receipt.issuer.email }}{% if receipt.issuer.phone != "" %} &middot; {{ receipt.issuer.phone }}{% endif %}{% if receipt.issuer.website != "" %} &middot; {{ receipt.issuer.website }}{% endif %}</p>
            </div>
          </div>

          {% if receipt.hasDiscounts %}{% assign subtotal = receipt.subtotal %}{% else %}{% assign subtotal = receipt.price %}{% endif %}
          <table>
            <thead>
              <tr>
                <th>{{ receipt.text.description }}</th>
                <th class="num">{{ receipt.text.amount }}</th>
              </tr>
            </thead>
            <tbody>
              <tr>
                <td>
                  <div class="item-name">{{ receipt.planLine }}</div>
                  <div class="item-desc">{{ receipt.planDetail }}</div>
                </td>
                <td class="num">{{ subtotal }} {{ receipt.currency }}</td>
              </tr>
            </tbody>
          </table>

          <div class="totals">
            <div class="r"><span>{{ receipt.text.subtotal }}</span><span>{{ subtotal }} {{ receipt.currency }}</span></div>
            {% if receipt.hasDiscounts %}{% for discount in receipt.discounts %}
            <div class="r"><span>{{ discount.label }}</span><span>&minus;{{ discount.amount }} {{ receipt.currency }}</span></div>
            {% endfor %}{% endif %}
            <div class="r grand"><span>{{ receipt.text.totalPaid }}</span><span class="g">{{ receipt.price }} {{ receipt.currency }}</span></div>
          </div>

          <div class="details">
            <div class="h">{{ receipt.text.paymentDetails }}</div>
            <div class="grid">
              {% if receipt.paymentMethodMasked != "" %}<div class="cell"><div class="k">{{ receipt.text.paymentMethod }}</div><div class="v">{{ receipt.paymentMethodMasked }}</div></div>{% endif %}
              <div class="cell"><div class="k">{{ receipt.text.paymentDate }}</div><div class="v">{{ receipt.paidAt }}</div></div>
              <div class="cell"><div class="k">{{ receipt.text.transactionReference }}</div><div class="v"><code>{{ receipt.transactionReferenceMask }}</code></div></div>
              <div class="cell"><div class="k">{{ receipt.text.status }}</div><div class="v" style="color:#15803d;">{{ receipt.text.statusConfirmed }}</div></div>
            </div>
          </div>

          <div class="foot">
            <div class="legal">
              <b>{{ receipt.issuer.name }}</b> {{ receipt.text.legal }}{% if receipt.issuer.email != "" %} {{ receipt.text.questions }} {{ receipt.issuer.email }}.{% endif %}
            </div>
            <div class="verify">
              {{ receipt.text.transactionRef }}<br />
              <span class="hash">{{ receipt.transactionReferenceMask }}</span>
            </div>
          </div>
        </body>
        </html>
        """;
}
