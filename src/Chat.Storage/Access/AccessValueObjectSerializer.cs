using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Storage.Access;

/// <summary>Изолированный JsonEnvelope serializer BC Access-Control.</summary>
public sealed class AccessValueObjectSerializer : IValueObjectSerializer
{
    private readonly IValueObjectSerializer _serializer;

    public AccessValueObjectSerializer()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new InterfaceConverterFactory() },
            TypeInfoResolver = new DefaultJsonTypeInfoResolver
            {
                Modifiers = { ResolvePrivateConstructor }
            }
        };
        _serializer = new JsonEnvelopeValueObjectSerializer(AccessValueObjectRegistry.Build(), options);
    }

    public string Serialize(IReadOnlyDictionary<string, IValueObject> valueObjects)
        => _serializer.Serialize(valueObjects);

    public IReadOnlyDictionary<string, IValueObject> Deserialize(string json)
        => _serializer.Deserialize(json);

    private static void ResolvePrivateConstructor(JsonTypeInfo info)
    {
        if (info.Type.Namespace != "Chat.AccessControl.Domain.Implementation") return;
        var constructor = info.Type.GetConstructor(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            Type.EmptyTypes);
        if (constructor is not null) info.CreateObject = () => constructor.Invoke(null);
    }

    private sealed class InterfaceConverterFactory : JsonConverterFactory
    {
        private static readonly Dictionary<Type, Type> Map = new()
        {
            [typeof(IAgentAccessRoot)] = typeof(AgentAccessRoot),
            [typeof(IWriteAccess)] = typeof(WriteAccess),
            [typeof(IReadAccess)] = typeof(ReadAccess),
            [typeof(IAccessTarget)] = typeof(AccessTarget),
            [typeof(IThrottle)] = typeof(Throttle),
            [typeof(ITopicDelegation)] = typeof(TopicDelegation),
            [typeof(IAccessManager)] = typeof(AccessManager)
        };

        public override bool CanConvert(Type typeToConvert)
            => typeToConvert.IsInterface && Map.ContainsKey(typeToConvert);

        public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options)
            => Map.TryGetValue(typeToConvert, out var concrete)
                ? (JsonConverter)Activator.CreateInstance(
                    typeof(InterfaceConverter<,>).MakeGenericType(typeToConvert, concrete))!
                : null;
    }

    private sealed class InterfaceConverter<TInterface, TConcrete> : JsonConverter<TInterface>
        where TConcrete : class, TInterface
    {
        public override TInterface? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => JsonSerializer.Deserialize<TConcrete>(ref reader, options);

        public override void Write(Utf8JsonWriter writer, TInterface? value, JsonSerializerOptions options)
            => JsonSerializer.Serialize(writer, value, value?.GetType() ?? typeof(TConcrete), options);
    }
}
