using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace GuardianEye.Tests;

/// <summary>
/// Builds small synthetic clinic-record PDFs for tests. Each page is a list of lines; two spaces inside a line start a new table column,
/// which is how the extractor tells a column gap from a word gap. No real animal, owner or clinic data is used anywhere.
/// </summary>
internal static class SyntheticPetPdf
{
    /// <summary>Builds a PDF with one page per list of lines.</summary>
    /// <param name="pages">The lines of each page, top to bottom.</param>
    /// <returns>The PDF bytes.</returns>
    internal static byte[] Build(params string[][] pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var lines in pages)
        {
            var page = builder.AddPage(PageSize.Letter);
            var y = 740.0;
            foreach (var line in lines)
            {
                var x = 50.0;
                foreach (var cell in line.Split("  ", StringSplitOptions.RemoveEmptyEntries))
                {
                    var text = cell.Trim();
                    page.AddText(text, 10, new PdfPoint(x, y), font);
                    // Helvetica 10 pt averages about 5.5 pt a character; 40 pt of clear space makes the next cell a new column.
                    x += text.Length * 5.5 + 40;
                }
                y -= 16;
            }
        }
        return builder.Build();
    }

    /// <summary>Builds a PDF whose pages hold no text, like a scan with no text layer.</summary>
    /// <returns>The PDF bytes.</returns>
    internal static byte[] BuildBlank()
    {
        var builder = new PdfDocumentBuilder();
        builder.AddPage(PageSize.Letter);
        return builder.Build();
    }

    /// <summary>A synthetic record in which every value is clear.</summary>
    internal static string[] ClearRecord(string patient = "Pixel") =>
        [
            "Synthetic Veterinary Clinic Record",
            "Clinic: Example Animal Clinic",
            $"Patient: {patient}",
            "Vaccinations",
            "Vaccine  Date  Next Due  Lot",
            "Rabies  2026-02-03  Next due: 2027-02-03  Lot: A1B2C3",
            "FVRCP  Feb 3, 2026",
            "Weights",
            "Date  Weight",
            "2026-02-03  11.4 lb",
            "Visits",
            "2026-02-03  Annual exam and vaccines",
            "Medications",
            "Gabapentin 100 mg twice daily  Started 2026-01-10",
            "Conditions",
            "Chronic kidney disease  Chronic  Onset 2025-06-01",
        ];
}
