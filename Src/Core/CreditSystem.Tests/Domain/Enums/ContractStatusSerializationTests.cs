using System.Text.Json;
using CreditSystem.Domain.Enums;
using CreditSystem.Infrastructure.EventStore;
using FluentAssertions;

namespace CreditSystem.Tests.Domain.Enums;

public class ContractStatusSerializationTests
{
    private static readonly JsonEventSerializer Serializer = new();

    private record Holder(ContractStatus Status);

    [Fact]
    public void LegacyDelinquentText_IsReadAsPastDue()
    {
        var holder = Serializer.DeserializeState<Holder>("{\"status\":\"Delinquent\"}");

        holder!.Status.Should().Be(ContractStatus.PastDue);
    }

    [Fact]
    public void PastDue_IsWrittenWithItsCurrentName()
    {
        Serializer.SerializeState(new Holder(ContractStatus.PastDue))
            .Should().Contain("\"PastDue\"").And.NotContain("Delinquent");
    }

    [Fact]
    public void UnknownStatus_IsRejected()
    {
        var act = () => Serializer.DeserializeState<Holder>("{\"status\":\"Whatever\"}");

        act.Should().Throw<JsonException>();
    }
}
