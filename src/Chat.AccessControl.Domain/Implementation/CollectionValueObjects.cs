using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Implementation;

/// <summary>DTO-обёртка списка делегаций для DTF ChangedValueObjects.</summary>
internal sealed record TopicDelegationList(IReadOnlyList<ITopicDelegation> Items) : IValueObject;

/// <summary>DTO-обёртка списка управляющих для DTF ChangedValueObjects.</summary>
internal sealed record AccessManagerList(IReadOnlyList<IAccessManager> Items) : IValueObject;
