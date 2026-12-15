using GuardianEye.Core.Tools;

namespace GuardianEye.Lens.Finance.Services;

/// <summary>An expected validation failure in the credit-report import flow.</summary>
/// <param name="message">A safe, actionable explanation shown to the user.</param>
public sealed class CreditReportImportException(string message)
    : Exception(message),
        ICallerFacingException;
