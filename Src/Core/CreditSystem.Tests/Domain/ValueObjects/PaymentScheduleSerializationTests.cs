using System.Text.Json;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.ValueObjects;
using Xunit;
namespace CreditSystem.Tests.Domain.ValueObjects;
public class PaymentScheduleSerializationTests
{
    [Fact]
    public void Schedule_SurvivesJsonRoundTrip_WithEntriesAndTotals()
    {
        var s = PaymentSchedule.Calculate(new Money(100000m), new InterestRate(18m), 12, new DateTime(2026,11,16,0,0,0,DateTimeKind.Utc));
        var o = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var back = JsonSerializer.Deserialize<PaymentSchedule>(JsonSerializer.Serialize(s, o), o)!;
        Assert.Equal(12, back.Entries.Count);
        Assert.Equal(s.Entries[0].DueDate, back.Entries[0].DueDate);
        Assert.Equal(s.TotalPayment.Amount, back.TotalPayment.Amount);
    }
}
