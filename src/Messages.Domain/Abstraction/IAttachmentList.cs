using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.Domain.Abstraction;

/// <summary>Набор вложений сообщения.</summary>
public interface IAttachmentList : IValueObject
{
    /// <summary>Идентификаторы вложений.</summary>
    IReadOnlyList<Guid> Items { get; }
}
