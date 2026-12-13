using GuardianEye.Lens.Finance.Services;
using Microsoft.Net.Http.Headers;

namespace GuardianEye.Gateway;

/// <summary>Reads the edited fields posted by the credit-report review page.</summary>
internal static class CreditReportConfirmationForm
{
    /// <summary>Reads a credit-report confirmation form.</summary>
    /// <param name="request">The HTTP request posted by the review page.</param>
    /// <param name="cancellationToken">The token that cancels request processing.</param>
    /// <returns>The edited fields to confirm.</returns>
    /// <exception cref="CreditReportImportException">When the request does not contain URL-encoded form fields.</exception>
    public static Task<IFormCollection> ReadAsync(
        HttpRequest request,
        CancellationToken cancellationToken
    )
    {
        if (
            !MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType)
            || !string.Equals(
                mediaType.MediaType.Value,
                "application/x-www-form-urlencoded",
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new CreditReportImportException(
                "The confirmation request must contain URL-encoded form fields. Return to the review page and confirm the report again."
            );

        return request.ReadFormAsync(cancellationToken);
    }
}
