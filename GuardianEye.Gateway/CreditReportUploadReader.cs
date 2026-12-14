using System.Security.Cryptography;
using System.Text;
using GuardianEye.Lens.Finance.Services;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace GuardianEye.Gateway;

/// <summary>Streams one uploaded PDF into bounded memory without ASP.NET form-file disk buffering.</summary>
internal static class CreditReportUploadReader
{
    private const int MaximumFieldLength = 256;
    private const int MultipartOverheadLimit = 256 * 1024;

    /// <summary>Reads one bounded PDF upload and its single-use state token.</summary>
    /// <param name="request">The multipart HTTP request containing the upload fields.</param>
    /// <param name="cancellationToken">The token that cancels request processing.</param>
    /// <returns>The state token and PDF bytes, with the PDF limited to the configured maximum size.</returns>
    /// <exception cref="CreditReportImportException">When the form is malformed, oversized, or does not contain exactly one PDF.</exception>
    public static async Task<(string? State, byte[] Pdf)> ReadAsync(
        HttpRequest request,
        CancellationToken cancellationToken
    )
    {
        if (
            !MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType)
            || !string.Equals(
                mediaType.MediaType.Value,
                "multipart/form-data",
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new CreditReportImportException(
                "The upload request is not multipart form data. Return to the upload page and select a PDF."
            );

        var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128)
            throw new CreditReportImportException(
                "The upload form has an invalid multipart boundary. Return to the upload page and try again."
            );

        var maximumBody = CreditReportImportFlow.MaximumPdfBytes + MultipartOverheadLimit;
        if (request.ContentLength is long length && length > maximumBody)
            throw new CreditReportImportException(
                $"The upload exceeds the {CreditReportImportFlow.MaximumPdfBytes / 1024 / 1024} MB PDF limit. Choose a smaller report."
            );

        var reader = new MultipartReader(boundary, request.Body)
        {
            BodyLengthLimit = maximumBody,
            HeadersLengthLimit = 16 * 1024,
            HeadersCountLimit = 16,
        };
        string? state = null;
        byte[]? pdf = null;
        var completed = false;
        MultipartSection? section;
        try
        {
            while ((section = await reader.ReadNextSectionAsync(cancellationToken)) is not null)
            {
                var contentDisposition =
                    section.Headers is { } headers
                    && headers.TryGetValue("Content-Disposition", out var headerValue)
                        ? headerValue.ToString()
                        : null;
                if (
                    string.IsNullOrWhiteSpace(contentDisposition)
                    || !ContentDispositionHeaderValue.TryParse(contentDisposition, out var parsed)
                    || parsed is not { } disposition
                )
                    throw new CreditReportImportException(
                        "The upload form contains an invalid section. Return to the upload page and try again."
                    );

                var name = HeaderUtilities.RemoveQuotes(disposition.Name).Value;
                if (string.Equals(name, "report", StringComparison.Ordinal))
                {
                    if (pdf is not null || !HasFileName(disposition))
                        throw new CreditReportImportException(
                            "Select exactly one PDF file and try again."
                        );
                    pdf = await ReadPdfAsync(section.Body, cancellationToken);
                }
                else if (string.Equals(name, "state", StringComparison.Ordinal))
                {
                    if (state is not null)
                        throw new CreditReportImportException(
                            "The upload form contains a duplicate link token. Return to the upload page and try again."
                        );
                    state = await ReadFieldAsync(section.Body, cancellationToken);
                }
            }
            if (pdf is null)
                throw new CreditReportImportException(
                    "No PDF was selected. Choose a text-based credit report and try again."
                );
            completed = true;
            return (state, pdf);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            throw new CreditReportImportException(
                "The uploaded form is malformed or exceeds the size limit. Return to the upload page, choose one PDF smaller than 25 MB, and try again."
            );
        }
        finally
        {
            if (!completed && pdf is not null)
                CryptographicOperations.ZeroMemory(pdf);
        }
    }

    private static async Task<byte[]> ReadPdfAsync(
        Stream source,
        CancellationToken cancellationToken
    )
    {
        using var buffer = new MemoryStream();
        try
        {
            var chunk = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > CreditReportImportFlow.MaximumPdfBytes)
                    throw new CreditReportImportException(
                        $"The PDF exceeds the {CreditReportImportFlow.MaximumPdfBytes / 1024 / 1024} MB limit. Choose a smaller report."
                    );
                await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
            }

            return buffer.ToArray();
        }
        finally
        {
            if (buffer.TryGetBuffer(out var segment))
                CryptographicOperations.ZeroMemory(segment.AsSpan());
        }
    }

    private static async Task<string> ReadFieldAsync(
        Stream source,
        CancellationToken cancellationToken
    )
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[MaximumFieldLength + 1];
        int read;
        while ((read = await source.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaximumFieldLength)
                throw new CreditReportImportException(
                    "The upload link token is too long. Return to the upload page and try again."
                );
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static bool HasFileName(ContentDispositionHeaderValue disposition) =>
        !string.IsNullOrWhiteSpace(HeaderUtilities.RemoveQuotes(disposition.FileName).Value)
        || !string.IsNullOrWhiteSpace(HeaderUtilities.RemoveQuotes(disposition.FileNameStar).Value);
}
