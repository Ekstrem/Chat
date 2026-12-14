using AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Implementation;

/// <summary>DTO-обёртка списка делегаций для DTF ChangedValueObjects.</summary>
internal sealed record TopicDelegationList(IReadOnlyList<ITopicDelegation> Items) : IValueObject;
