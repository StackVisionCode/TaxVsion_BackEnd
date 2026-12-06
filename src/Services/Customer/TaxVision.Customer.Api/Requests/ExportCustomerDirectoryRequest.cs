using TaxVision.Customer.Application.Customers;

namespace TaxVision.Customer.Api.Requests;

// Cuerpo opcional de POST /customers/export: solo el filtro por estado (por defecto, todos). Nunca la oficina.
public sealed record ExportCustomerDirectoryRequest(CustomerStatusFilter Status = CustomerStatusFilter.All);
