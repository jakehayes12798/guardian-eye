namespace GuardianEye.Lens.Finance.Interfaces;

/// <summary>
/// The source (Plaid) answered a request with an error. <see cref="ErrorCode">ErrorCode</see> is the source's own machine-readable code
/// (for Plaid, for example <c>ITEM_LOGIN_REQUIRED</c> or <c>TRANSACTIONS_SYNC_MUTATION_DURING_PAGINATION</c>), so callers decide what to do
/// by code rather than by parsing a message. The message never contains a token or secret.
/// </summary>
public sealed class FinanceSourceException(string errorCode, string message) : Exception(message)
{
    /// <summary>Plaid's <c>ITEM_LOGIN_REQUIRED</c>: the bank login must be signed in to again.</summary>
    public const string LoginRequired = "ITEM_LOGIN_REQUIRED";

    /// <summary>Plaid's request to restart a sync from the cursor it began with, because data changed while paging.</summary>
    public const string MutationDuringPagination = "TRANSACTIONS_SYNC_MUTATION_DURING_PAGINATION";

    /// <summary>The source's error code, or <c>HTTP_&lt;status&gt;</c> when it returned none.</summary>
    public string ErrorCode { get; } = errorCode;
}
