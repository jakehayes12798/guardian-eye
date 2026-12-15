using GuardianEye.Core.Tools;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>The text lines of one PDF page, in reading order.</summary>
/// <param name="Number">The 1-based page number.</param>
/// <param name="Lines">The lines top to bottom. Words separated by a wide gap (table columns) are joined with two spaces.</param>
internal sealed record PdfPageLines(int Number, IReadOnlyList<string> Lines);

/// <summary>Reads the selectable text of a clinic-record PDF with PdfPig (Apache-2.0) and explains why a file cannot be read.</summary>
internal static class PetPdfReader
{
    /// <summary>The most pages a single record is read from.</summary>
    internal const int MaxPages = 100;

    /// <summary>The most characters of text read from one PDF.</summary>
    internal const int MaxTextCharacters = 1_000_000;

    /// <summary>Reads a PDF's text page by page.</summary>
    /// <param name="bytes">The original PDF bytes.</param>
    /// <param name="fileName">The file's name, used only in messages.</param>
    /// <returns>The text lines of each page.</returns>
    /// <exception cref="ToolException">The bytes are not a readable, unlocked, text-based PDF within the size limits; the message names the cause and what to do next.</exception>
    internal static IReadOnlyList<PdfPageLines> Read(byte[] bytes, string fileName)
    {
        if (
            bytes.Length < 5
            || bytes[0] != '%'
            || bytes[1] != 'P'
            || bytes[2] != 'D'
            || bytes[3] != 'F'
        )
            throw new ToolException(
                $"'{fileName}' is not a PDF: it does not start with the %PDF header. Only PDF clinic records are supported; export or print the record to a text-based PDF and import that."
            );
        try
        {
            using var document = PdfDocument.Open(bytes);
            if (document.NumberOfPages is < 1 or > MaxPages)
                throw new ToolException(
                    $"'{fileName}' has {document.NumberOfPages} pages; the extraction reads 1 to {MaxPages}. Split the record into smaller PDFs, one visit or year at a time, and import each."
                );
            var pages = document
                .GetPages()
                .Select(p => new PdfPageLines(p.Number, LinesOf(p)))
                .ToList();
            var characters = pages.Sum(p => p.Lines.Sum(l => l.Length));
            if (characters > MaxTextCharacters)
                throw new ToolException(
                    $"'{fileName}' holds more than {MaxTextCharacters:N0} characters of text. Split it into smaller PDFs and import each."
                );
            if (pages.Sum(p => p.Lines.Sum(l => l.Count(char.IsLetterOrDigit))) < 8)
                throw new ToolException(
                    $"'{fileName}' has no selectable text: it looks like a scan or photo. Extraction cannot read images; ask the clinic for a text-based PDF (not a scan), or enter the records with the record_* tools."
                );
            return pages;
        }
        catch (PdfDocumentEncryptedException)
        {
            throw new ToolException(
                $"'{fileName}' is password protected, so its text cannot be read. Remove the password in a PDF viewer (print to a new PDF), then import that copy."
            );
        }
        catch (Exception ex) when (ex is not ToolException and not OperationCanceledException)
        {
            var cause =
                ex is PdfDocumentFormatException ? "its structure is damaged" : ex.GetType().Name;
            throw new ToolException(
                $"The PDF reader could not read '{fileName}' ({cause}: {Truncate(ex.Message)}). Open it in a PDF viewer; if it displays, print it to a new PDF and import that copy, otherwise ask the clinic to send the record again."
            );
        }
    }

    // PDF coordinates start at the bottom left, so the top line has the largest Bottom value.
    private static IReadOnlyList<string> LinesOf(Page page)
    {
        var rows = new List<List<Word>>();
        foreach (
            var word in page.GetWords()
                .OrderByDescending(w => w.BoundingBox.Bottom)
                .ThenBy(w => w.BoundingBox.Left)
        )
        {
            var row = rows.Count > 0 ? rows[^1] : null;
            var tolerance = Math.Max(2.0, word.BoundingBox.Height * 0.5);
            if (
                row is not null
                && Math.Abs(row[0].BoundingBox.Bottom - word.BoundingBox.Bottom) <= tolerance
            )
                row.Add(word);
            else
                rows.Add([word]);
        }

        var lines = new List<string>();
        foreach (var row in rows)
        {
            var ordered = row.OrderBy(w => w.BoundingBox.Left).ToList();
            var text = new System.Text.StringBuilder(ordered[0].Text);
            for (var i = 1; i < ordered.Count; i++)
            {
                var gap = ordered[i].BoundingBox.Left - ordered[i - 1].BoundingBox.Right;
                var columnGap = Math.Max(8.0, ordered[i].BoundingBox.Height * 1.2);
                text.Append(gap > columnGap ? "  " : " ").Append(ordered[i].Text);
            }
            lines.Add(text.ToString().Trim());
        }
        return lines;
    }

    private static string Truncate(string message) =>
        message.Length <= 200 ? message : message[..200] + "...";
}
