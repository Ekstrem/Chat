using System.Text.Json;
using Chat.Domain;
using DigiTFactory.Libraries.CommandRepository.Postgres;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using Chat.InternalContracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Chat.Storage;

/// <summary>Невозможно продолжить Last-Event-ID; клиент обязан сделать явный resync.</summary>
public sealed class UnknownIntegrationCursorException : Exception
{
    public UnknownIntegrationCursorException(string cursor)
        : base($"Last-Event-ID не найден в durable integration log: {cursor}") { }
}
