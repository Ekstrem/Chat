using AccessControl.Domain;
using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace AccessControl.Application;

/// <summary>Входные поля Throttle без добавления доменных атрибутов.</summary>
public sealed record ThrottleRequest(
    int MaxPerHour,
    int MaxPerWindow,
    long WindowMs,
    string EscalationRole);
