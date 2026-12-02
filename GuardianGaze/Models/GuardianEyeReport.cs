namespace GuardianGaze.Models;

public class GuardianEyeReport
{
    public string Name { get; set; } = "";
    public decimal AmountDue { get; set; }
    public DateTime? DueDate { get; set; }
    public string PaymentUrl { get; set; } = "";
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public DateTime FetchedAt { get; set; } = DateTime.Now;
}