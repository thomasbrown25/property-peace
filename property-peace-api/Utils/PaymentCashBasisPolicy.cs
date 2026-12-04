namespace brownstone_hub_api.Utils;

public static class PaymentCashBasisPolicy
{
    public static bool IsFinalized(string? status) => string.IsNullOrWhiteSpace(status)
        || status.Trim().Equals("Completed", StringComparison.OrdinalIgnoreCase)
        || status.Trim().Equals("Paid", StringComparison.OrdinalIgnoreCase)
        || status.Trim().Equals("Succeeded", StringComparison.OrdinalIgnoreCase)
        || status.Trim().Equals("Success", StringComparison.OrdinalIgnoreCase)
        || status.Trim().Equals("PartiallyRefunded", StringComparison.OrdinalIgnoreCase)
        || status.Trim().Equals("Refunded", StringComparison.OrdinalIgnoreCase)
        || status.Trim().Equals("Disputed", StringComparison.OrdinalIgnoreCase);

    public static decimal NetReceiptAmount(decimal amount, decimal refundedAmount, decimal unrecoveredDisputeAmount) =>
        amount < 0 ? amount : Math.Max(0m, amount - refundedAmount - unrecoveredDisputeAmount);
}
