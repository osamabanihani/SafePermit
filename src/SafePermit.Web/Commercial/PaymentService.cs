using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SafePermit.Data;
using SafePermit.Data.Entities;

namespace SafePermit.Web.Commercial;

public sealed record CheckoutRequest(string InvoiceId, string InvoiceNumber, long AmountMinor, string Currency, string CustomerEmail, string SuccessUrl, string CancelUrl, string IdempotencyKey);
public sealed record CheckoutSessionResult(string SessionId, string Url);

/// <summary>The payment provider's hosted checkout. The site never sees card data: it only creates the session and later verifies the signed webhook.</summary>
public interface IPaymentGateway
{
    bool Configured { get; }
    Task<CheckoutSessionResult> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancel);
}

/// <summary>Stripe Checkout over its HTTPS API. The secret key comes from server configuration only (Payments:Stripe:SecretKey), never from a page.</summary>
public sealed class StripeGateway(HttpClient http, IConfiguration configuration) : IPaymentGateway
{
    private string SecretKey => configuration["Payments:Stripe:SecretKey"] ?? "";
    public bool Configured => SecretKey.Length > 0 && !string.IsNullOrEmpty(configuration["Payments:Stripe:WebhookSecret"]);

    public async Task<CheckoutSessionResult> CreateCheckoutAsync(CheckoutRequest r, CancellationToken cancel)
    {
        var form = new Dictionary<string, string>
        {
            ["mode"] = "payment",
            ["client_reference_id"] = r.InvoiceId,
            ["customer_email"] = r.CustomerEmail,
            ["success_url"] = r.SuccessUrl,
            ["cancel_url"] = r.CancelUrl,
            ["line_items[0][quantity]"] = "1",
            ["line_items[0][price_data][currency]"] = r.Currency.ToLowerInvariant(),
            ["line_items[0][price_data][unit_amount]"] = r.AmountMinor.ToString(CultureInfo.InvariantCulture),
            ["line_items[0][price_data][product_data][name]"] = "SafePermit invoice " + r.InvoiceNumber,
            ["metadata[invoice_id]"] = r.InvoiceId,
            ["payment_intent_data[metadata][invoice_id]"] = r.InvoiceId,
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, (configuration["Payments:Stripe:ApiBase"] ?? "https://api.stripe.com").TrimEnd('/') + "/v1/checkout/sessions") { Content = new FormUrlEncodedContent(form) };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", SecretKey);
        message.Headers.Add("Idempotency-Key", r.IdempotencyKey);
        using var response = await http.SendAsync(message, cancel);
        var body = await response.Content.ReadAsStringAsync(cancel);
        if (!response.IsSuccessStatusCode) throw new CommercialException("PAYMENT_PROVIDER_ERROR", StatusCodes.Status502BadGateway);
        using var json = JsonDocument.Parse(body);
        var id = json.RootElement.GetProperty("id").GetString();
        var url = json.RootElement.GetProperty("url").GetString();
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new CommercialException("PAYMENT_PROVIDER_ERROR", StatusCodes.Status502BadGateway);
        return new CheckoutSessionResult(id, url);
    }
}

/// <summary>Stripe's webhook signature: header "t=timestamp,v1=hex(HMAC-SHA256(secret, timestamp + '.' + rawBody))".</summary>
public static class StripeSignature
{
    public static string Sign(string secret, string body, long timestamp) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture) + "." + body))).ToLowerInvariant();

    public static string Header(string secret, string body, long timestamp) => $"t={timestamp},v1={Sign(secret, body, timestamp)}";

    public static bool Verify(string secret, string body, string? header, long nowUnix, int toleranceSeconds)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(header)) return false;
        long? timestamp = null; var signatures = new List<string>();
        foreach (var part in header.Split(','))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2) continue;
            if (pair[0].Trim() == "t" && long.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out var t)) timestamp = t;
            else if (pair[0].Trim() == "v1") signatures.Add(pair[1].Trim());
        }
        if (timestamp is null || signatures.Count == 0 || Math.Abs(nowUnix - timestamp.Value) > toleranceSeconds) return false;
        var expected = Encoding.UTF8.GetBytes(Sign(secret, body, timestamp.Value));
        return signatures.Any(s => CryptographicOperations.FixedTimeEquals(expected, Encoding.UTF8.GetBytes(s)));
    }
}

public sealed record CheckoutStarted(string Url);

/// <summary>
/// Online payment of an issued invoice. The browser's return page proves nothing: an invoice becomes paid only when a webhook with a valid signature
/// reports a completed checkout whose session, invoice, amount and currency all match what the server stored. Redelivered events change nothing.
/// </summary>
public sealed class PaymentService(SafePermitDbContext db, IPaymentGateway gateway, CommercialService commercial, IConfiguration configuration, ILogger<PaymentService> logger)
{
    public const string Actor = "payment-provider:stripe";

    private string[] OnlineCurrencies => (configuration["Payments:OnlineCurrencies"] ?? "USD").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public bool Enabled => gateway.Configured;
    public bool CanPayOnline(string currency) => Enabled && OnlineCurrencies.Contains(currency);

    /// <summary>Opens a hosted checkout for an issued invoice that belongs to the signed-in company Admin's linked customer.</summary>
    public async Task<CheckoutStarted> StartCheckoutAsync(string ownerKey, string invoiceId, string baseUrl, string requestedBy, CancellationToken cancel)
    {
        if (!Enabled) throw new CommercialException("PAYMENTS_NOT_CONFIGURED", StatusCodes.Status503ServiceUnavailable);
        var invoice = await (from i in db.Invoices.AsNoTracking() join a in db.Agreements on i.AgreementId equals a.Id join c in db.CommercialCustomers on a.CustomerId equals c.Id
                             where i.Id == invoiceId && c.BillingKey == ownerKey select new { Invoice = i, c.Email }).SingleOrDefaultAsync(cancel) ?? throw CommercialException.NotFound();
        if (invoice.Invoice.Status != "ISSUED") throw new CommercialException("INVOICE_NOT_PAYABLE");
        if (!CanPayOnline(invoice.Invoice.Currency)) throw new CommercialException("CURRENCY_NOT_SUPPORTED_ONLINE");
        var attempt = await db.PaymentCheckoutSessions.CountAsync(s => s.InvoiceId == invoiceId, cancel) + 1;
        var result = await gateway.CreateCheckoutAsync(new CheckoutRequest(invoice.Invoice.Id, invoice.Invoice.Number, invoice.Invoice.TotalMinor, invoice.Invoice.Currency, invoice.Email,
            baseUrl + "/admin/subscription/?payment=return", baseUrl + "/admin/subscription/?payment=cancelled", $"checkout-{invoice.Invoice.Id}-{attempt}"), cancel);
        db.PaymentCheckoutSessions.Add(new PaymentCheckoutSession
        {
            InvoiceId = invoice.Invoice.Id, ProviderSessionId = result.SessionId, AmountMinor = invoice.Invoice.TotalMinor, Currency = invoice.Invoice.Currency, RequestedBy = requestedBy,
        });
        commercial.Audit("CHECKOUT_STARTED", invoice.Invoice.Id, "Hosted checkout opened at the payment provider; nothing is paid until its signed webhook is verified.", requestedBy);
        await db.SaveChangesAsync(cancel);
        return new CheckoutStarted(result.Url);
    }

    public enum WebhookResult { Applied, Duplicate, Ignored, Rejected, BadSignature, NotConfigured, BadPayload }

    public async Task<WebhookResult> HandleWebhookAsync(string rawBody, string? signatureHeader, CancellationToken cancel)
    {
        var secret = configuration["Payments:Stripe:WebhookSecret"];
        if (string.IsNullOrEmpty(secret)) return WebhookResult.NotConfigured;
        var tolerance = Math.Max(1, configuration.GetValue("Payments:Stripe:ToleranceSeconds", 300));
        if (!StripeSignature.Verify(secret, rawBody, signatureHeader, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), tolerance)) return WebhookResult.BadSignature;

        JsonElement root;
        try { root = JsonDocument.Parse(rawBody).RootElement; }
        catch (JsonException) { return WebhookResult.BadPayload; }
        var eventId = Str(root, "id"); var type = Str(root, "type");
        if (eventId is null || eventId.Length > 100 || type is null || type.Length > 100 || !root.TryGetProperty("data", out var data) || !data.TryGetProperty("object", out var obj)) return WebhookResult.BadPayload;

        if (await db.PaymentWebhookEvents.AsNoTracking().AnyAsync(e => e.Id == eventId, cancel)) return WebhookResult.Duplicate;
        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            return await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancel);
                var (outcome, detail) = type switch
                {
                    "checkout.session.completed" or "checkout.session.async_payment_succeeded" => await ApplyPaidAsync(obj, cancel),
                    "checkout.session.expired" => await ApplyExpiredAsync(obj, cancel),
                    _ => ("IGNORED", "Event type is not used."),
                };
                db.PaymentWebhookEvents.Add(new PaymentWebhookEvent { Id = eventId, EventType = type, Outcome = outcome, Detail = detail });
                await db.SaveChangesAsync(cancel);
                await transaction.CommitAsync(cancel);
                if (outcome == "REJECTED") logger.LogWarning("Payment webhook {Event} rejected: {Detail}", eventId, detail);
                return outcome switch { "APPLIED" => WebhookResult.Applied, "REJECTED" => WebhookResult.Rejected, _ => WebhookResult.Ignored };
            });
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await db.PaymentWebhookEvents.AsNoTracking().AnyAsync(e => e.Id == eventId, cancel)) return WebhookResult.Duplicate; // the same event arrived twice at once; the other delivery saved first
            throw;
        }
    }

    private static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private async Task<(string, string?)> ApplyPaidAsync(JsonElement obj, CancellationToken cancel)
    {
        var sessionId = Str(obj, "id");
        var session = sessionId is null ? null : await db.PaymentCheckoutSessions.SingleOrDefaultAsync(s => s.ProviderSessionId == sessionId, cancel);
        if (session is null) return Reject("Unknown checkout session.", sessionId);
        var invoice = await db.Invoices.Include(i => i.Agreement).SingleAsync(i => i.Id == session.InvoiceId, cancel);
        if (Str(obj, "payment_status") != "paid") return ("IGNORED", "The checkout is not paid yet.");
        if (Str(obj, "client_reference_id") != invoice.Id) return Reject("The reference does not match the invoice.", invoice.Id);
        var currency = Str(obj, "currency")?.ToUpperInvariant();
        var amount = obj.TryGetProperty("amount_total", out var total) && total.ValueKind == JsonValueKind.Number && total.TryGetInt64(out var a) ? a : (long?)null;
        if (currency != invoice.Currency || currency != session.Currency) return Reject("The currency does not match the invoice.", invoice.Id);
        if (amount != invoice.TotalMinor || amount != session.AmountMinor) return Reject("The amount does not match the invoice.", invoice.Id);
        if (invoice.Status != "ISSUED" || await db.Payments.AnyAsync(p => p.InvoiceId == invoice.Id, cancel))
            return Reject("The invoice was already paid; this payment needs a manual refund review.", invoice.Id);
        var reference = Str(obj, "payment_intent") ?? sessionId!;
        if (await db.Payments.AnyAsync(p => p.Reference == reference || p.ProviderRef == reference, cancel)) return Reject("This provider payment was already recorded.", invoice.Id);

        var payment = new Payment
        {
            InvoiceId = invoice.Id, TotalMinor = invoice.TotalMinor, Currency = invoice.Currency, Method = "ONLINE_CARD", ProviderRef = reference, Reference = reference,
            Note = "Paid online through the hosted checkout; confirmed by the payment provider's signed webhook.", PaidDate = DateOnly.FromDateTime(DateTime.UtcNow),
        };
        db.Payments.Add(payment);
        invoice.Status = "PAID";
        if (invoice.Agreement.Status == "PENDING_PAYMENT") invoice.Agreement.Status = "PAID_AWAITING_SETUP";
        session.Status = "COMPLETED"; session.CompletedAt = DateTime.UtcNow;
        commercial.Audit("ONLINE_PAYMENT_CONFIRMED", payment.Id, payment.Note, Actor);
        return ("APPLIED", null);
    }

    private async Task<(string, string?)> ApplyExpiredAsync(JsonElement obj, CancellationToken cancel)
    {
        var sessionId = Str(obj, "id");
        var session = sessionId is null ? null : await db.PaymentCheckoutSessions.SingleOrDefaultAsync(s => s.ProviderSessionId == sessionId, cancel);
        if (session is null) return ("IGNORED", "Unknown checkout session.");
        if (session.Status == "OPEN") session.Status = "EXPIRED";
        return ("APPLIED", null);
    }

    private (string, string?) Reject(string detail, string? entity)
    {
        commercial.Audit("ONLINE_PAYMENT_REJECTED", entity ?? "unknown", detail, Actor);
        return ("REJECTED", detail);
    }
}
