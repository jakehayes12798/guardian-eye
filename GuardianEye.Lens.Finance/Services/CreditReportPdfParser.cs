using System.Globalization;
using System.Text.RegularExpressions;
using GuardianEye.Lens.Finance.Models;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace GuardianEye.Lens.Finance.Services;

/// <summary>Text extracted and privacy-filtered from a report PDF.</summary>
/// <param name="Pages">The sanitized text, preserving page boundaries.</param>
/// <param name="Sections">Best-effort section and label/value extraction from the source text.</param>
/// <param name="DetectedBureau">The bureau inferred from the extracted text, if unambiguous.</param>
/// <param name="DetectedReportDate">The report date inferred from a labeled date, if found.</param>
public sealed record ParsedCreditReport(
    IReadOnlyList<string> Pages,
    IReadOnlyList<CreditReportSection> Sections,
    string? DetectedBureau,
    DateOnly? DetectedReportDate
);

/// <summary>A best-effort category of report content, preserving the source wording.</summary>
/// <param name="Category">The inferred report section category.</param>
/// <param name="Heading">The source heading or inferred category name.</param>
/// <param name="PageNumber">The 1-based source page number.</param>
/// <param name="Fields">The source lines represented as label/value fields.</param>
public sealed record CreditReportSection(
    string Category,
    string Heading,
    int PageNumber,
    IReadOnlyList<CreditReportField> Fields
);

/// <summary>A source line with a separated label and value when a delimiter is present.</summary>
/// <param name="Label">The source label, or <c>Text</c> for an unlabelled line.</param>
/// <param name="Value">The source value or unlabelled line, without interpretation.</param>
public sealed record CreditReportField(string Label, string Value);

/// <summary>Extracts selectable text from supported user-provided credit-report PDFs.</summary>
public sealed partial class CreditReportPdfParser
{
    private readonly ILogger<CreditReportPdfParser>? _logger;

    /// <summary>Creates a credit-report PDF parser.</summary>
    /// <param name="logger">Optional logger for privacy-safe parser diagnostics.</param>
    public CreditReportPdfParser(ILogger<CreditReportPdfParser>? logger = null) => _logger = logger;

    /// <summary>Maximum accepted page count for a single report.</summary>
    public const int MaximumPages = 100;

    /// <summary>Maximum extracted text size before the report is rejected.</summary>
    public const int MaximumTextCharacters = 2_000_000;

    /// <summary>Parses and redacts sensitive identifiers from a PDF stream.</summary>
    /// <param name="source">The uploaded PDF stream.</param>
    /// <returns>Sanitized page text and any confidently detected report metadata.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="source"/> is null.</exception>
    /// <exception cref="CreditReportImportException">When the document is malformed, unsupported, or has no selectable text.</exception>
    public ParsedCreditReport Parse(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        try
        {
            using var document = PdfDocument.Open(source);
            if (document.NumberOfPages is < 1 or > MaximumPages)
                throw new CreditReportImportException(
                    $"The PDF has {document.NumberOfPages} pages; credit reports must have between 1 and {MaximumPages} pages. Download a shorter bureau report and try again."
                );

            var pages = document
                .GetPages()
                .Select(page => RedactText(ExtractPageText(page)))
                .ToArray();
            var totalCharacters = pages.Sum(page => page.Length);
            if (totalCharacters > MaximumTextCharacters)
                throw new CreditReportImportException(
                    $"The PDF contains more than {MaximumTextCharacters:N0} characters of selectable text. Upload one bureau report at a time."
                );

            var combined = string.Join('\n', pages);
            if (combined.Count(char.IsLetterOrDigit) < 30)
                throw new CreditReportImportException(
                    "No readable text was found in the PDF. Scanned or image-only reports are not supported yet; download the text-based PDF from AnnualCreditReport.com."
                );

            var bureau = DetectBureau(combined);
            if (bureau is null)
                throw new CreditReportImportException(
                    "The PDF does not identify Equifax, Experian, or TransUnion. Upload a bureau report downloaded from AnnualCreditReport.com."
                );

            return new ParsedCreditReport(
                pages,
                ExtractSections(pages),
                bureau,
                DetectReportDate(combined)
            );
        }
        catch (PdfDocumentFormatException exception)
        {
            var diagnosticReference = Guid.NewGuid().ToString("N");
            _logger?.LogWarning(
                "Credit report PDF parsing failed. Diagnostic reference {DiagnosticReference}; exception type {ExceptionType}; HRESULT {HResult}.",
                diagnosticReference,
                exception.GetType().Name,
                exception.HResult
            );
            throw new CreditReportImportException(
                $"The PDF reader could not parse this file as an unlocked, text-based report (diagnostic reference {diagnosticReference}). Download a fresh unlocked text-based report from AnnualCreditReport.com and try again. If the problem continues, give this reference to the operator."
            );
        }
    }

    internal static string RedactText(string page)
    {
        var sanitized = page.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        sanitized = SocialSecurityNumber().Replace(sanitized, "$1[REDACTED]");
        sanitized = DateOfBirth().Replace(sanitized, "$1[REDACTED]");
        sanitized = AlphanumericAccountNumber()
            .Replace(
                sanitized,
                match =>
                    $"{match.Groups[1].Value}[ACCOUNT ENDING {LastFour(match.Groups[2].Value)}]"
            );
        sanitized = AccountNumber()
            .Replace(
                sanitized,
                match =>
                    $"{match.Groups[1].Value}[ACCOUNT ENDING {LastFour(match.Groups[2].Value)}]"
            );
        sanitized = LongNumber().Replace(sanitized, "[REDACTED LONG NUMBER]");
        return sanitized;
    }

    /// <summary>Organizes sanitized page text into best-effort sections and source label/value pairs.</summary>
    /// <param name="pages">The reviewed, sanitized page text.</param>
    /// <returns>Section records covering all non-empty source lines without interpreting their values.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="pages"/> is null.</exception>
    public static IReadOnlyList<CreditReportSection> ExtractSections(IReadOnlyList<string> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var sections = new List<CreditReportSection>();
        for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++)
        {
            var currentCategory = "other";
            var currentHeading = "Other report details";
            var explicitSection = false;
            var fields = new List<CreditReportField>();

            void Flush()
            {
                if (fields.Count == 0)
                    return;
                sections.Add(
                    new CreditReportSection(
                        currentCategory,
                        currentHeading,
                        pageIndex + 1,
                        fields.ToArray()
                    )
                );
                fields = [];
            }

            foreach (var rawLine in pages[pageIndex].Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0)
                    continue;

                if (TryGetHeading(line, out var headingCategory))
                {
                    Flush();
                    currentCategory = headingCategory;
                    currentHeading = line;
                    explicitSection = true;
                    continue;
                }

                if (!explicitSection)
                {
                    var inferredCategory = InferCategory(line);
                    if (inferredCategory != currentCategory)
                    {
                        Flush();
                        currentCategory = inferredCategory;
                        currentHeading = CategoryHeading(inferredCategory);
                    }
                }
                fields.Add(ParseField(line));
            }
            Flush();
        }
        return sections;
    }

    private static bool TryGetHeading(string line, out string category)
    {
        var normalized = line.TrimEnd(':', ' ', '\t').ToLowerInvariant();
        var headings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["personal information"] = "personal_information",
            ["consumer information"] = "personal_information",
            ["credit scores"] = "scores",
            ["credit score"] = "scores",
            ["scores"] = "scores",
            ["accounts"] = "tradelines",
            ["account history"] = "tradelines",
            ["tradelines"] = "tradelines",
            ["collections"] = "collections",
            ["collection accounts"] = "collections",
            ["inquiries"] = "inquiries",
            ["credit inquiries"] = "inquiries",
            ["public records"] = "public_records",
            ["consumer statements"] = "consumer_statements",
            ["statements"] = "consumer_statements",
        };
        if (headings.TryGetValue(normalized, out category!))
            return true;
        category = "";
        return false;
    }

    private static string InferCategory(string line)
    {
        if (line.Contains("public record", StringComparison.OrdinalIgnoreCase))
            return "public_records";
        if (line.Contains("inquir", StringComparison.OrdinalIgnoreCase))
            return "inquiries";
        if (line.Contains("collection", StringComparison.OrdinalIgnoreCase))
            return "collections";
        if (
            line.Contains("credit score", StringComparison.OrdinalIgnoreCase)
            || line.Contains("FICO", StringComparison.OrdinalIgnoreCase)
            || line.Contains("VantageScore", StringComparison.OrdinalIgnoreCase)
        )
            return "scores";
        if (
            line.Contains("account", StringComparison.OrdinalIgnoreCase)
            || line.Contains("tradeline", StringComparison.OrdinalIgnoreCase)
            || line.Contains("creditor", StringComparison.OrdinalIgnoreCase)
            || line.Contains("lender", StringComparison.OrdinalIgnoreCase)
            || line.Contains("payment history", StringComparison.OrdinalIgnoreCase)
            || line.Contains("balance", StringComparison.OrdinalIgnoreCase)
        )
            return "tradelines";
        if (
            line.Contains("consumer statement", StringComparison.OrdinalIgnoreCase)
            || line.Contains("dispute statement", StringComparison.OrdinalIgnoreCase)
        )
            return "consumer_statements";
        if (
            line.Contains("personal information", StringComparison.OrdinalIgnoreCase)
            || line.Contains("consumer information", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("name:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("address:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("date of birth:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("ssn:", StringComparison.OrdinalIgnoreCase)
        )
            return "personal_information";
        return "other";
    }

    private static string CategoryHeading(string category) =>
        category switch
        {
            "personal_information" => "Personal information",
            "scores" => "Credit scores",
            "tradelines" => "Accounts and tradelines",
            "collections" => "Collections",
            "inquiries" => "Inquiries",
            "public_records" => "Public records",
            "consumer_statements" => "Consumer statements",
            _ => "Other report details",
        };

    private static CreditReportField ParseField(string line)
    {
        var separator = line.IndexOf(':');
        if (separator is > 0 and < 101)
        {
            var label = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (label.Length > 0 && value.Length > 0)
                return new CreditReportField(label, value);
        }
        return new CreditReportField("Text", line);
    }

    private static string LastFour(string accountNumber)
    {
        var digits = new string(accountNumber.Where(char.IsLetterOrDigit).ToArray());
        return digits[^Math.Min(4, digits.Length)..];
    }

    private static string ExtractPageText(Page page)
    {
        var words = page.GetWords().OrderByDescending(word => word.BoundingBox.Bottom).ToArray();
        if (words.Length == 0)
            return page.Text;

        var lines = new List<(double Y, List<Word> Words)>();
        foreach (var word in words)
        {
            var y = word.BoundingBox.Bottom;
            if (lines.Count == 0 || Math.Abs(lines[^1].Y - y) > 2)
                lines.Add((y, []));
            lines[^1].Words.Add(word);
        }
        return string.Join(
            '\n',
            lines.Select(line =>
                string.Join(
                    ' ',
                    line.Words.OrderBy(word => word.BoundingBox.Left).Select(word => word.Text)
                )
            )
        );
    }

    private static string? DetectBureau(string text)
    {
        var matches = new[]
        {
            CreditReportBureaus.Equifax,
            CreditReportBureaus.Experian,
            CreditReportBureaus.TransUnion,
        }
            .Where(bureau => text.Contains(bureau, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static DateOnly? DetectReportDate(string text)
    {
        var match = ReportDate().Match(text);
        if (!match.Success)
            return null;

        return DateTime.TryParse(
            match.Groups["date"].Value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces,
            out var date
        )
            ? DateOnly.FromDateTime(date)
            : null;
    }

    [GeneratedRegex(
        @"(?im)(\b(?:SSN|social security(?: number)?)\s*[:#]?\s*)\d{3}[- ]?\d{2}[- ]?\d{4}\b"
    )]
    private static partial Regex SocialSecurityNumber();

    [GeneratedRegex(
        @"(?i)(\b(?:date\s+of\s+birth|birth\s+date|DOB|D\.O\.B\.)\s*[:#]?\s*)(?:\d{4}[/-]\d{1,2}[/-]\d{1,2}|\d{1,2}[/-]\d{1,2}[/-]\d{2,4}|[A-Z]+\s+\d{1,2},?\s+\d{4})"
    )]
    private static partial Regex DateOfBirth();

    [GeneratedRegex(
        @"(?im)(\b(?:account|acct)(?:\s*(?:number|no\.?|#)\s*[:#]?\s*|\s*[:#]\s*))([0-9X*][0-9X* -]{2,33}[0-9X*])\b"
    )]
    private static partial Regex AccountNumber();

    [GeneratedRegex(
        @"(?im)(\b(?:account|acct)(?:\s*(?:number|no\.?|#)\s*[:#]?\s*|\s*[:#]\s*))([A-Z0-9X*]{4,24}(?:-[A-Z0-9X*]{2,24}| [0-9X*]{2,24})*)\b"
    )]
    private static partial Regex AlphanumericAccountNumber();

    [GeneratedRegex(@"(?<!\d)(?:\d[ -]?){9,20}(?!\d)")]
    private static partial Regex LongNumber();

    [GeneratedRegex(
        @"(?i)\b(?:report\s*(?:date|as of|prepared on)|date of report)\s*[:#-]?\s*(?<date>\d{1,2}[/-]\d{1,2}[/-]\d{2,4}|[A-Z]+\s+\d{1,2},?\s+\d{4})"
    )]
    private static partial Regex ReportDate();
}
