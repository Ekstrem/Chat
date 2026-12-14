using System.Text.RegularExpressions;
using Chat.Domain;
using Chat.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Queries;

/// <summary>Запрос ScanSecrets: пост-скан ленты на утёкшие секреты.</summary>
public sealed record ScanSecretsQuery(
    string? Product = null,
    long? Since = null,
    string? Role = null,
    int Limit = 1000) : IRequest<SecretScanReport>;
