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
    /// <exception cref="CreditReportImportException">When the form has the wrong media type, is malformed, or exceeds the form limits.</exception>
    public static async Task<IFormCollection> ReadAsync(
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

        try
        {
            return await request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            throw new CreditReportImportException(
                "The confirmation form is malformed, has too many fields, or contains a field that is too long. "
                    + "Return to the review page, shorten any edited text, and confirm again."
            );
        }
    }
}
