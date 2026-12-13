using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using DigiTFactory.Libraries.SeedWorks.Serialization;

namespace Messages.DomainServices;

/// <summary>
/// Реестр типов VO агрегата Message для типизированной сериализации.
/// </summary>
public static class ChatValueObjectRegistry
{
    public static IValueObjectTypeRegistry Build()
    {
        var registry = new ValueObjectTypeRegistry();
        registry.Register<Messages.Domain.Implementation.MessageRoot>("MessageRoot");
        registry.Register<Messages.Domain.Implementation.MessageText>("MessageText");
        registry.Register<Messages.Domain.Implementation.MessageAddressee>("MessageAddressee");
        registry.Register<Messages.Domain.Implementation.MessageAddresseeItem>("MessageAddresseeItem");
        registry.Register<Messages.Domain.Implementation.MessageAttachments>("MessageAttachments");
        registry.Register<Messages.Domain.Implementation.MessageReply>("MessageReply");
        registry.Register<Messages.Domain.Implementation.MessageExtendedFields>("MessageExtendedFields");
        registry.Register<Messages.Domain.Implementation.MessageReceipts>("MessageReceipts");
        registry.Register<Messages.Domain.Implementation.MessageReadReceipt>("MessageReadReceipt");
        return registry;
    }

    public static IValueObjectSerializer CreateSerializer()
    {
        var registry = Build();
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new InterfaceConverterFactory() },
            TypeInfoResolver = new DefaultJsonTypeInfoResolver
            {
                Modifiers = { ResolvePrivateConstructor }
            }
        };
        return new JsonEnvelopeValueObjectSerializer(registry, options);
    }

    private static void ResolvePrivateConstructor(JsonTypeInfo info)
    {
        if (info.Type.Namespace != "Messages.Domain.Implementation") return;
        var ctor = info.Type.GetConstructor(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            Type.EmptyTypes);
        if (ctor != null) info.CreateObject = () => ctor.Invoke(null);
    }

    /// <summary>Фабрика: для интерфейсов Messages.Domain.Abstraction.* подставляет конкретный тип.</summary>
    private sealed class InterfaceConverterFactory : JsonConverterFactory
    {
        private static readonly Dictionary<Type, Type> Map = new()
        {
            [typeof(Messages.Domain.Abstraction.IReadReceipt)] = typeof(Messages.Domain.Implementation.MessageReadReceipt),
            [typeof(Messages.Domain.Abstraction.IAddresseeItem)] = typeof(Messages.Domain.Implementation.MessageAddresseeItem),
        };

        public override bool CanConvert(Type typeToConvert)
            => typeToConvert.IsInterface && Map.ContainsKey(typeToConvert);

        public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options)
        {
            if (Map.TryGetValue(typeToConvert, out var concrete))
            {
                return (JsonConverter)Activator.CreateInstance(
                    typeof(InterfaceConverter<,>).MakeGenericType(typeToConvert, concrete))!;
            }
            return null;
        }
    }

    /// <summary>Десериализует TInterface, создавая TConcrete.</summary>
    private sealed class InterfaceConverter<TInterface, TConcrete> : JsonConverter<TInterface>
        where TConcrete : class, TInterface
    {
        public override TInterface? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => JsonSerializer.Deserialize<TConcrete>(ref reader, options);

        public override void Write(Utf8JsonWriter writer, TInterface? value, JsonSerializerOptions options)
            => JsonSerializer.Serialize(writer, value, value?.GetType() ?? typeof(TConcrete), options);
    }
}