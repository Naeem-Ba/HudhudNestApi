using HudhudNestApi.Application.Payments.Dtos;
using HudhudNestApi.Application.Users.Interfaces;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Application.Payments.Services;

public interface IPaymentInvoiceService
{
    /// <summary>Issues the invoice for a paid order once (the unique OrderId makes a repeat a no-op). Adds to the current unit of work.</summary>
    Task<PaymentInvoice> EnsureInvoiceAsync(PaymentOrder order, string? paymentReference, CancellationToken ct = default);

    /// <summary>Issues the credit note for a settled refund.</summary>
    Task<PaymentInvoice?> IssueCreditNoteAsync(PaymentOrder order, PaymentRefund refund, CancellationToken ct = default);

    Task<IReadOnlyList<PaymentInvoiceDto>> GetMyInvoicesAsync(Guid userId, CancellationToken ct = default);
    Task<PaymentInvoiceDto?> GetMyInvoiceAsync(Guid userId, Guid invoiceId, CancellationToken ct = default);
}

public sealed class PaymentInvoiceService : IPaymentInvoiceService
{
    private readonly IPaymentStore _store;
    private readonly IUserAccountRepository _accounts;
    private readonly IPaymentOptionsAccessor _options;
    private readonly TimeProvider _clock;

    public PaymentInvoiceService(IPaymentStore store, IUserAccountRepository accounts, IPaymentOptionsAccessor options, TimeProvider clock)
    {
        _store = store; _accounts = accounts; _options = options; _clock = clock;
    }

    public async Task<PaymentInvoice> EnsureInvoiceAsync(PaymentOrder order, string? paymentReference, CancellationToken ct = default)
    {
        var existing = await _store.GetInvoiceForOrderAsync(order.Id, ct);
        if (existing is not null) return existing;

        var seller = _options.Value.Seller;
        var account = await _accounts.GetByIdAsync(order.UserId, ct);
        var name = account is null
            ? "Customer"
            : (!string.IsNullOrWhiteSpace(account.DisplayName) ? account.DisplayName! : $"{account.FirstName} {account.LastName}".Trim());
        var number = await _store.NextInvoiceNumberAsync(PaymentInvoiceKind.Invoice, ct);

        var invoice = PaymentInvoice.IssueFor(
            number, order, order.PaidAt ?? _clock.GetUtcNow().UtcDateTime, paymentReference,
            string.IsNullOrWhiteSpace(seller.Name) ? "HudhudNest" : seller.Name,
            seller.Address, seller.TaxId, seller.Country,
            string.IsNullOrWhiteSpace(name) ? "Customer" : name, null, account?.CountryCode,
            _clock.GetUtcNow().UtcDateTime);
        _store.AddInvoice(invoice);
        return invoice;
    }

    public async Task<PaymentInvoice?> IssueCreditNoteAsync(PaymentOrder order, PaymentRefund refund, CancellationToken ct = default)
    {
        var original = await _store.GetInvoiceForOrderAsync(order.Id, ct);
        if (original is null) return null;
        var number = await _store.NextInvoiceNumberAsync(PaymentInvoiceKind.CreditNote, ct);
        var note = PaymentInvoice.CreditNoteFor(number, original, refund, _clock.GetUtcNow().UtcDateTime);
        _store.AddInvoice(note);
        return note;
    }

    public async Task<IReadOnlyList<PaymentInvoiceDto>> GetMyInvoicesAsync(Guid userId, CancellationToken ct = default)
    {
        var invoices = await _store.GetInvoicesForUserAsync(userId, ct);
        var result = new List<PaymentInvoiceDto>(invoices.Count);
        foreach (var i in invoices) result.Add(await MapAsync(i, ct));
        return result;
    }

    public async Task<PaymentInvoiceDto?> GetMyInvoiceAsync(Guid userId, Guid invoiceId, CancellationToken ct = default)
    {
        var invoice = await _store.GetInvoiceAsync(invoiceId, ct);
        return invoice is null || invoice.UserId != userId ? null : await MapAsync(invoice, ct);
    }

    private async Task<PaymentInvoiceDto> MapAsync(PaymentInvoice i, CancellationToken ct)
    {
        var order = await _store.GetOrderAsync(i.OrderId, ct);
        return new PaymentInvoiceDto(
            i.Id, i.Number, i.Kind.ToString(), i.OrderId, order?.OrderNumber ?? string.Empty,
            i.SellerName, i.SellerAddress, i.SellerTaxId, i.SellerCountry, i.CustomerName, i.CustomerCountry,
            i.Description, i.CurrencyCode, i.NetAmount, i.TaxRatePercent, i.TaxAmount, i.GrossAmount,
            i.IssuedAt, i.PaymentDate, i.PaymentReference, i.PeriodStart, i.PeriodEnd);
    }
}
