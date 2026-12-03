using System.Text.Json;
using System.Text.Json.Serialization;
using Chat.Agents.Domain.Abstraction;
using Chat.Agents.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Storage.Agents;

/// <summary>Стабильные дискриминаторы Value Object-ов BC Agents.</summary>
public static class AgentsValueObjectRegistry
{
    public static IValueObjectTypeRegistry Build()
    {
        var registry = new ValueObjectTypeRegistry();
        registry.Register<AgentRoot>("AgentRoot");
        registry.Register<SessionBinding>("SessionBinding");
        registry.Register<AgentState>("AgentState");
        return registry;
    }

    public static IValueObjectSerializer CreateSerializer() => new AgentsValueObjectSerializer();
}

/// <summary>
/// Изолированный JsonEnvelope serializer BC Agents. Регистрируется как конкретный тип,
/// чтобы не подменять общий IValueObjectSerializer контекста Messages.
/// </summary>
public sealed class AgentsValueObjectSerializer : IValueObjectSerializer
{
    private readonly IValueObjectSerializer _serializer;

    public AgentsValueObjectSerializer()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
        options.Converters.Add(new AgentRootConverter());
        options.Converters.Add(new SessionBindingConverter());
        options.Converters.Add(new AgentStateConverter());
        _serializer = new JsonEnvelopeValueObjectSerializer(AgentsValueObjectRegistry.Build(), options);
    }

    public string Serialize(IReadOnlyDictionary<string, IValueObject> valueObjects)
        => _serializer.Serialize(valueObjects);

    public IReadOnlyDictionary<string, IValueObject> Deserialize(string json)
        => _serializer.Deserialize(json);

    private sealed class AgentRootConverter : JsonConverter<AgentRoot>
    {
        public override AgentRoot Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            return AgentRoot.CreateInstance(
                ReadString(root, "product"),
                ReadString(root, "role"));
        }

        public override void Write(Utf8JsonWriter writer, AgentRoot value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("product", value.Product);
            writer.WriteString("role", value.Role);
            writer.WriteEndObject();
        }
    }

    private sealed class SessionBindingConverter : JsonConverter<SessionBinding>
    {
        public override SessionBinding Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            return SessionBinding.CreateInstance(
                ReadString(root, "sessionId"),
                ReadInt64(root, "registeredAt"));
        }

        public override void Write(Utf8JsonWriter writer, SessionBinding value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("sessionId", value.SessionId);
            writer.WriteNumber("registeredAt", value.RegisteredAt);
            writer.WriteEndObject();
        }
    }

    private sealed class AgentStateConverter : JsonConverter<AgentState>
    {
        public override AgentState Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            return ReadString(document.RootElement, "value") switch
            {
                "Unbound" => AgentState.Unbound,
                "Bound" => AgentState.Bound,
                "Removed" => AgentState.Removed,
                var value => throw new JsonException($"Неизвестное состояние агента: {value}")
            };
        }

        public override void Write(Utf8JsonWriter writer, AgentState value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("value", value.Value);
            writer.WriteEndObject();
        }
    }

    private static string ReadString(JsonElement source, string name)
        => source.TryGetProperty(name, out var property) && property.ValueKind != JsonValueKind.Null
            ? property.GetString() ?? string.Empty
            : string.Empty;

    private static long ReadInt64(JsonElement source, string name)
        => source.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number
            ? property.GetInt64()
            : 0L;
}
