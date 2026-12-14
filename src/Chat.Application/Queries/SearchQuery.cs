using Chat.Domain;
using Chat.InternalContracts;
using Chat.InternalContracts.Views;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Queries;

/// <summary>Запрос Search: поиск реплики по тексту, адресату, автору или проекту.</summary>
public sealed record SearchQuery(
    string? Text = null,
    string? To = null,
    string? From = null,
    string? Product = null,
    int Limit = 100,
    long? Timestamp = null) : IRequest<IReadOnlyList<MessageView>>;
