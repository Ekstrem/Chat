using Chat.Domain;
using Chat.Storage;
using DigiTFactory.Libraries.Testing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Chat.IntegrationTests;

internal static class CrossProductProjectionHarness
{
    public static List<DigiTFactory.Libraries.SeedWorks.Events.IDomainEvent<IChat>> SendMessageEvents(
        ProjectionHarness harness)
    {
        var send = ProjectionHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            DigiTFactory.Libraries.SeedWorks.Events.CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@DO",
            "сообщение из Chat",
            null, null, null);

        var send2 = ProjectionHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            DigiTFactory.Libraries.SeedWorks.Events.CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@AR"),
            "XDiary", "@AR", "@DO",
            "сообщение из XDiary",
            null, null, null);

        return new List<DigiTFactory.Libraries.SeedWorks.Events.IDomainEvent<IChat>>
        {
            send.Event,
            send2.Event,
        };
    }
}
