namespace GuardianEye.Lens.Finance.Interfaces;

/// <summary>A sign-in address for Plaid Link, and when it expires.</summary>
public sealed record LinkTokenResult(string LinkToken, DateTimeOffset Expiration);

/// <summary>What a one-time public token turned into: a durable access token and the linked institution's item id.</summary>
public sealed record ExchangeResult(string AccessToken, string ItemId, string? InstitutionName);

/// <summary>One account under a linked item, as the source reports it right now.</summary>
public sealed record SourceAccount(
    string AccountId,
    string Name,
    string? OfficialName,
    string? Mask,
    string Type,
    string? Subtype,
    decimal? CurrentBalance,
    decimal? AvailableBalance,
    string? IsoCurrencyCode
);

/// <summary>One transaction, in the add/modify/remove shape <c>/transactions/sync</c> reports it.</summary>
public sealed record SourceTransaction(
    string TransactionId,
    string AccountId,
    decimal Amount,
    string? IsoCurrencyCode,
    DateOnly Date,
    DateOnly? AuthorizedDate,
    string? MerchantName,
    string Name,
    string? CategoryPrimary,
    string? CategoryDetailed,
    bool Pending
);

/// <summary>The public key Plaid signs a webhook with (an EC P-256 JWK's coordinates, base64url).</summary>
public sealed record WebhookKey(string X, string Y);

/// <summary>One page of a sync run: added and modified transactions (current as of this page), removed transaction ids, and where to resume.</summary>
public sealed record SyncPage(
    IReadOnlyList<SourceTransaction> Added,
    IReadOnlyList<SourceTransaction> Modified,
    IReadOnlyList<string> RemovedTransactionIds,
    string NextCursor,
    bool HasMore
);

/// <summary>
/// Reads and links bank accounts for one household (ADR-0004: named here as the anticipated Finance Source abstraction,
/// "shaped around Plaid's REST API and token exchange"). One implementation today (<see cref="PlaidFinanceSource">PlaidFinanceSource</see>);
/// the seam exists for a second aggregator later, same rationale as <c>IBillSource</c>.
/// </summary>
public interface IFinanceSource
{
    /// <summary>
    /// Starts a Plaid Link session. <paramref name="updateModeAccessToken"/> is set to reconnect an existing, broken Item
    /// (Plaid's "update mode"); null starts a fresh link.
    /// </summary>
    Task<LinkTokenResult> CreateLinkTokenAsync(
        string clientUserId,
        string webhookUrl,
        string? updateModeAccessToken,
        CancellationToken ct
    );

    /// <summary>Exchanges a one-time public token (from Plaid Link's <c>onSuccess</c>) for a durable access token.</summary>
    Task<ExchangeResult> ExchangePublicTokenAsync(string publicToken, CancellationToken ct);

    Task<IReadOnlyList<SourceAccount>> GetAccountsAsync(string accessToken, CancellationToken ct);

    /// <summary>One page of <c>/transactions/sync</c>; call again with <see cref="SyncPage.NextCursor"/> while <see cref="SyncPage.HasMore"/> is true.</summary>
    Task<SyncPage> SyncTransactionsAsync(string accessToken, string? cursor, CancellationToken ct);

    /// <summary>The key a webhook's signature (<c>Plaid-Verification</c> header) was made with, by the key id in that header.</summary>
    Task<WebhookKey> GetWebhookKeyAsync(string keyId, CancellationToken ct);
}
