using Going.Plaid;
using Going.Plaid.Accounts;
using Going.Plaid.Entity;
using Going.Plaid.Item;
using Going.Plaid.Link;
using Going.Plaid.Transactions;
using Going.Plaid.WebhookVerificationKey;
using GuardianEye.Lens.Finance.Interfaces;

namespace GuardianEye.Lens.Finance.Services;

/// <summary>The one implementation of <see cref="IFinanceSource">IFinanceSource</see> today: Plaid's REST API via the <c>Going.Plaid</c> client.</summary>
public sealed class PlaidFinanceSource(Lazy<PlaidClient> lazyClient) : IFinanceSource
{
    private PlaidClient client => lazyClient.Value;

    public async Task<WebhookKey> GetWebhookKeyAsync(string keyId, CancellationToken ct)
    {
        var response = Ensure(
            await client.WebhookVerificationKeyGetAsync(
                new WebhookVerificationKeyGetRequest { KeyId = keyId }
            )
        );
        return new WebhookKey(response.Key.X, response.Key.Y);
    }

    public async Task<LinkTokenResult> CreateLinkTokenAsync(
        string clientUserId,
        string webhookUrl,
        string? updateModeAccessToken,
        CancellationToken ct
    )
    {
        var request = new LinkTokenCreateRequest
        {
            ClientName = "GuardianEye",
            Language = Language.English,
            CountryCodes = [CountryCode.Us],
            Webhook = webhookUrl,
            User = new LinkTokenCreateRequestUser { ClientUserId = clientUserId },
        };
        if (updateModeAccessToken is { Length: > 0 })
            request.AccessToken = updateModeAccessToken;
        else
            request.Products = [Products.Transactions];

        var response = Ensure(await client.LinkTokenCreateAsync(request));
        return new LinkTokenResult(response.LinkToken, response.Expiration);
    }

    public async Task<ExchangeResult> ExchangePublicTokenAsync(
        string publicToken,
        CancellationToken ct
    )
    {
        var response = Ensure(
            await client.ItemPublicTokenExchangeAsync(
                new ItemPublicTokenExchangeRequest { PublicToken = publicToken }
            )
        );
        return new ExchangeResult(response.AccessToken, response.ItemId, null);
    }

    public async Task<IReadOnlyList<SourceAccount>> GetAccountsAsync(
        string accessToken,
        CancellationToken ct
    )
    {
        var response = Ensure(
            await client.AccountsGetAsync(new AccountsGetRequest { AccessToken = accessToken })
        );
        return response
            .Accounts.Select(a => new SourceAccount(
                a.AccountId,
                a.Name,
                a.OfficialName,
                a.Mask,
                a.Type.ToString(),
                a.Subtype?.ToString(),
                a.Balances.Current,
                a.Balances.Available,
                a.Balances.IsoCurrencyCode
            ))
            .ToList();
    }

    public async Task<SyncPage> SyncTransactionsAsync(
        string accessToken,
        string? cursor,
        CancellationToken ct
    )
    {
        var response = Ensure(
            await client.TransactionsSyncAsync(
                new TransactionsSyncRequest { AccessToken = accessToken, Cursor = cursor }
            )
        );
        return new SyncPage(
            response.Added.Select(ToSourceTransaction).ToList(),
            response.Modified.Select(ToSourceTransaction).ToList(),
            response.Removed.Select(r => r.TransactionId).ToList(),
            response.NextCursor,
            response.HasMore
        );
    }

    /// <summary>
    /// Going.Plaid does not throw when Plaid answers with an error: it returns a response whose <c>Error</c> is set and whose payload
    /// fields are empty. Every call goes through here so an error becomes a <see cref="FinanceSourceException">FinanceSourceException</see>
    /// carrying Plaid's code, instead of an empty result or a null-reference further on.
    /// </summary>
    private static T Ensure<T>(T response)
        where T : ResponseBase
    {
        if (response.IsSuccessStatusCode && response.Error is null)
            return response;
        var code = response.Error?.ErrorCode is { Length: > 0 } c
            ? c
            : $"HTTP_{(int)response.StatusCode}";
        throw new FinanceSourceException(
            code,
            $"Plaid returned {code}"
                + (
                    response.Error?.ErrorMessage is { Length: > 0 } m
                        ? $": {m}"
                        : $" (HTTP {(int)response.StatusCode})"
                )
        );
    }

    // Plaid always sets these for a real (non-malformed) transaction; the library's types are nullable defensively.
    private static SourceTransaction ToSourceTransaction(Transaction t) =>
        new(
            t.TransactionId!,
            t.AccountId!,
            t.Amount ?? 0m,
            t.IsoCurrencyCode,
            t.Date!.Value,
            t.AuthorizedDate,
#pragma warning disable CS0612 // Name is Plaid's legacy raw description, kept as a fallback when merchant_name is absent.
            t.MerchantName,
            t.MerchantName ?? t.Name ?? "",
#pragma warning restore CS0612
            t.PersonalFinanceCategory?.Primary,
            t.PersonalFinanceCategory?.Detailed,
            t.Pending ?? false
        );
}
