namespace SafePermit.Data.Entities;

/// <summary>A manually recorded full bank transfer for one invoice. Not a verified bank receipt. A future payment provider reference and verified state would be added here.</summary>
public class Payment
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string InvoiceId { get; set; } = string.Empty;
    public long TotalMinor { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string Method { get; set; } = "BANK_TRANSFER";
    public string Reference { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public DateOnly PaidDate { get; set; }
    public DateTime RecordedAt { get; set; } = DateTime.UtcNow;
    public Invoix Invoice { get; set; } = null!;
}
