using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BoardOil.Contracts.Card;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CardSearchFilter
{
    public IReadOnlyList<CardFilterValue> Column
    {
        get;
        init => field = value ?? throw new JsonException("column must be an array.");
    } = [];

    public IReadOnlyList<CardFilterValue> Tag
    {
        get;
        init => field = value ?? throw new JsonException("tag must be an array.");
    } = [];

    public IReadOnlyList<CardFilterValue> Slick
    {
        get;
        init => field = value ?? throw new JsonException("slick must be an array.");
    } = [];
}

[JsonConverter(typeof(CardFilterValueConverter))]
public readonly record struct CardFilterValue
{
    public CardFilterValue(int id) => Id = id;
    public CardFilterValue(string name) => Name = name;

    public int? Id { get; }
    public string? Name { get; }
}

public sealed class CardFilterValueConverter : JsonConverter<CardFilterValue>
{
    public override CardFilterValue Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var id) && id > 0)
        {
            return new CardFilterValue(id);
        }
        if (reader.TokenType == JsonTokenType.String)
        {
            return new CardFilterValue(reader.GetString()!);
        }

        var value = JsonElement.ParseValue(ref reader);
        var literal = value.GetRawText();
        if (value.ValueKind == JsonValueKind.Number &&
            int.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out id) && id > 0)
        {
            return new CardFilterValue(id);
        }

        throw new JsonException($"Expected an integer ID from 1 to {int.MaxValue} or a string name. Received {literal}.");
    }

    public override void Write(Utf8JsonWriter writer, CardFilterValue value, JsonSerializerOptions options)
    {
        if (value.Id is int id)
        {
            writer.WriteNumberValue(id);
        }
        else
        {
            writer.WriteStringValue(value.Name);
        }
    }
}
