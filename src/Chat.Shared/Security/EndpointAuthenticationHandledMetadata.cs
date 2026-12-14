namespace Chat.Shared.Security;

/// <summary>Endpoint сам валидирует JWT и возвращает точный статус своего протокола.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class EndpointAuthenticationHandledMetadata : Attribute;
