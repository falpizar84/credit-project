using System.Text.Json;
using System.Text.Json.Serialization;

namespace CreditSystem.Domain.Enums;

/// <summary>
/// Estados del contrato: conjunto cerrado. PastDue = en mora (antes "Delinquent"; los eventos ya guardados con
/// ese texto se leen como PastDue).
/// </summary>
[JsonConverter(typeof(ContractStatusJsonConverter))]
public enum ContractStatus
{
    Draft,
    Approved,
    Disbursing,
    Active,
    PastDue,
    Default,
    PaidOff,
    WrittenOff,
    Restructured
}

/// <summary>Escribe el nombre actual y acepta el alias histórico <c>Delinquent</c> al leer.</summary>
public sealed class ContractStatusJsonConverter : JsonConverter<ContractStatus>
{
    public override ContractStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString();
        if (string.Equals(text, "Delinquent", StringComparison.OrdinalIgnoreCase))
            return ContractStatus.PastDue;
        if (Enum.TryParse<ContractStatus>(text, ignoreCase: true, out var value))
            return value;
        throw new JsonException($"Unknown contract status '{text}'");
    }

    public override void Write(Utf8JsonWriter writer, ContractStatus value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}
