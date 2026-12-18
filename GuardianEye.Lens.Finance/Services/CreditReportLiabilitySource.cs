using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GuardianEye.Lens.Finance.Interfaces;
using GuardianEye.Lens.Finance.Models;

namespace GuardianEye.Lens.Finance.Services;

/// <summary>Reads labeled tradelines from the reviewed text of a bureau snapshot.</summary>
public sealed partial class CreditReportLiabilitySource : ILiabilitySource<CreditReport>
{
    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd",
        "M/d/yyyy",
        "MMM d, yyyy",
        "MMMM d, yyyy",
    ];

    /// <summary>Extracts separate accounts and retains only a masked account ending.</summary>
    /// <param name="snapshot">The confirmed and sanitized credit report.</param>
    /// <returns>One entry per identifiable tradeline, in report order.</returns>
    public IReadOnlyList<ReportedLiability> Read(CreditReport snapshot)
    {
        var pages = JsonSerializer.Deserialize<string[]>(snapshot.ExtractedPages) ?? [];
        var accounts = new List<ReportedLiability>();
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        var withinAccounts = false;
        var outsideAccounts = false;

        void Flush()
        {
            if (fields.GetValueOrDefault("creditor") is { } creditor && fields.Count > 1)
                accounts.Add(ToAccount(creditor, fields));
            fields.Clear();
        }

        foreach (var page in pages)
        {
            foreach (
                var line in page.Split(
                    '\n',
                    StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries
                )
            )
            {
                if (CreditReportPdfParser.TryGetHeading(line, out var category))
                {
                    withinAccounts = category is "tradelines" or "collections";
                    outsideAccounts = !withinAccounts;
                    Flush();
                    continue;
                }

                var field = CreditReportPdfParser.ParseField(line);
                var label = field.Label.TrimEnd('.', ' ').ToLowerInvariant();
                if (
                    label
                        is "creditor"
                            or "creditor name"
                            or "account name"
                            or "lender"
                            or "lender name"
                            or "furnisher name"
                    || (withinAccounts && label is "company name" or "name")
                )
                {
                    if (!outsideAccounts)
                    {
                        Flush();
                        fields["creditor"] = ReportedText(field.Value);
                    }
                    continue;
                }

                if (outsideAccounts || fields.Count == 0)
                    continue;

                var key = label switch
                {
                    "account"
                    or "account number"
                    or "account #"
                    or "acct number"
                    or "acct no"
                    or "acct #" => "ending",
                    "account type" or "loan type" or "type" => "type",
                    "account status" or "pay status" or "payment status" or "status" => "status",
                    "balance" or "current balance" or "account balance" => "balance",
                    "original amount" or "original loan amount" or "original balance" => "original",
                    "credit limit" or "limit" => "limit",
                    "scheduled payment"
                    or "scheduled monthly payment"
                    or "monthly payment"
                    or "payment amount" => "payment",
                    "amount past due" or "past due amount" or "past due" => "pastDue",
                    "interest rate" or "annual percentage rate" or "apr" => "rate",
                    "repayment plan" or "payment plan" => "plan",
                    "next due date" or "next payment due date" or "next payment date" => "due",
                    _ => null,
                };
                if (key is null)
                    continue;

                var value =
                    key == "ending" ? AccountEnding(field.Value) : ReportedText(field.Value);
                if (!fields.TryAdd(key, value) && fields[key] != value)
                    fields[key] = null;
            }
        }

        Flush();
        return accounts;
    }

    private static ReportedLiability ToAccount(string creditor, Dictionary<string, string?> fields)
    {
        var rate = fields.GetValueOrDefault("rate");
        return new ReportedLiability(
            creditor,
            fields.GetValueOrDefault("ending"),
            AccountType(fields.GetValueOrDefault("type")),
            fields.GetValueOrDefault("status"),
            Amount(fields.GetValueOrDefault("balance")),
            Amount(fields.GetValueOrDefault("original")),
            Amount(fields.GetValueOrDefault("limit")),
            Amount(fields.GetValueOrDefault("payment")),
            Amount(fields.GetValueOrDefault("pastDue")),
            rate?.EndsWith('%') == true ? Amount(rate[..^1].TrimEnd()) : null,
            fields.GetValueOrDefault("plan"),
            DateOnly.TryParseExact(
                fields.GetValueOrDefault("due"),
                DateFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var due
            )
                ? due
                : null
        );
    }

    private static string AccountType(string? value) =>
        value?.ToLowerInvariant() switch
        {
            "student loan" or "education loan" or "education" or "student" => "student_loan",
            "mortgage"
            or "real estate mortgage"
            or "home loan"
            or "conventional real estate mortgage" => "mortgage",
            "auto loan" or "automobile loan" or "auto" or "automobile" or "auto lease" =>
                "auto_loan",
            "credit card" or "charge card" or "bank credit card" => "credit_card",
            _ => "other",
        };

    private static string? ReportedText(string? value) =>
        value is { Length: > 0 and <= 200 }
        && !value.StartsWith('[')
        && value.ToUpperInvariant()
            is not ("N/A" or "NA" or "NONE" or "NOT REPORTED" or "UNAVAILABLE" or "--" or "-")
            ? value
            : null;

    private static decimal? Amount(string? value)
    {
        if (value is null || !AmountPattern().IsMatch(value))
            return null;
        return decimal.TryParse(
            value.Replace("$", "", StringComparison.Ordinal),
            NumberStyles.Number | NumberStyles.AllowParentheses,
            CultureInfo.InvariantCulture,
            out var amount
        )
            ? amount
            : null;
    }

    private static string? AccountEnding(string value)
    {
        var match = EndingPattern().Match(value);
        if (!match.Success)
            return null;
        var ending = match.Groups["ending"].Value.ToUpperInvariant();
        return ending.All(c => c == 'X') || ending.EndsWith("XX", StringComparison.Ordinal)
            ? null
            : ending;
    }

    [GeneratedRegex(
        @"^\(?[+-]?\$?(?:[0-9]{1,15}|[0-9]{1,3}(?:,[0-9]{3}){1,4})(?:\.[0-9]{1,4})?\)?$"
    )]
    private static partial Regex AmountPattern();

    [GeneratedRegex(
        @"^(?:\[ACCOUNT ENDING (?<ending>[A-Z0-9]{1,4})\]|(?:[*X•-]+[ ]*)*(?<ending>[A-Z0-9]{1,4}))$",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex EndingPattern();
}
