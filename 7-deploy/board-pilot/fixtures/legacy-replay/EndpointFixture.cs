using System.IO.Pipelines;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using Chat.Shared.Security;
using Messages.Api.Notifications;
using Messages.Storage;
using Microsoft.AspNetCore.Http.Features;

static class EndpointFixture
{
    const string Product = "SddReplayPilot";

    public static async Task Check(IntegrationEventLog log, Guid a, Guid b, Guid? positive)
    {
        var state = new ChatAuthenticationState(Bypass: false, Optional: false);
        using var services = new ServiceCollection()
            .AddSingleton(state)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .BuildServiceProvider();
        var middleware = new ChatAuthenticationMiddleware(state);
        var endpoint = typeof(NotificationStreamEndpoint).GetMethod("StreamAsync", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("no SSE handler in PDB-matched source");

        async Task<(int Status, string? Type, string Body, bool StreamFlushed)> Invoke(string? claimProduct, string? cursor)
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var ctx = new DefaultHttpContext { RequestServices = services, RequestAborted = cancel.Token };
            ctx.Request.Method = HttpMethods.Get;
            ctx.Request.Path = "/notifications/stream";
            ctx.Request.QueryString = new QueryString("?product=" + Product);
            if (cursor is not null) ctx.Request.Headers["Last-Event-ID"] = cursor;
            if (claimProduct is not null)
                ctx.User = new ClaimsPrincipal(new ClaimsIdentity(new[] {
                    new Claim("product", claimProduct), new Claim("role", "@SDDProbe"), new Claim("kind", "agent"),
                }, "synthetic-principal"));
            var streamFlushed = false;
            using var sink = new StopAfterFlush(() => {
                if (ctx.Response.ContentType?.StartsWith("text/event-stream", StringComparison.Ordinal) == true)
                {
                    streamFlushed = true;
                    cancel.Cancel();
                }
            });
            // Do not let StreamResponseBodyFeature.StartAsync implicitly flush
            // the sink before the handler writes its first actual frame.
            var body = new MemoryBody(sink);
            ctx.Features.Set<IHttpResponseBodyFeature>(body);
            await middleware.InvokeAsync(ctx, c =>
                (Task)endpoint.Invoke(null, new object[] { c, Product, log, new IntegrationEventHub() })!);
            var result = (ctx.Response.StatusCode, ctx.Response.ContentType, Encoding.UTF8.GetString(sink.ToArray()), streamFlushed);
            await body.CompleteAsync();
            return result;
        }

        var known = await Invoke(Product, a.ToString());
        if (known.Status != 200 || known.Type != "text/event-stream; charset=utf-8" || !known.StreamFlushed
            || known.Body.Contains(b.ToString(), StringComparison.Ordinal))
            throw new InvalidOperationException("unexpected known-A response or original B frame");
        if (positive is not null)
        {
            if (!known.Body.StartsWith($"id: {positive}\nevent: chat.message-addressed.v1\ndata: ", StringComparison.Ordinal)
                || !known.Body.EndsWith("\n\n", StringComparison.Ordinal))
                throw new InvalidOperationException($"positive PascalCase control did not produce an SSE frame: {known.Body.Length} bytes");
            Console.WriteLine("PDB-matched handler: PascalCase control became an SSE frame with its own id, not B");
            return;
        }
        if (known.Body.Length != 0
            || (await Invoke(null, a.ToString())).Status != 401
            || (await Invoke("SddReplayControl", a.ToString())).Status != 403
            || (await Invoke(Product, "10000000-0000-0000-0000-000000000004")).Status != 400)
            throw new InvalidOperationException("unexpected in-process admission/cursor result");
        var noCursor = await Invoke(Product, null);
        if (noCursor.Status != 200 || !noCursor.StreamFlushed || noCursor.Body.Length != 0)
            throw new InvalidOperationException("no cursor should enter current stream without replay history");
        Console.WriteLine("PDB-matched handler: 401 absent principal; 403 wrong product; 400 unknown cursor; 200 known A with empty replay body");
    }

    sealed class MemoryBody(Stream stream) : IHttpResponseBodyFeature
    {
        public Stream Stream { get; } = stream;
        public PipeWriter Writer { get; } = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
        public void DisableBuffering() { }
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CompleteAsync() => Writer.CompleteAsync().AsTask();
        public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("synthetic response cannot send files");
    }

    sealed class StopAfterFlush(Action stop) : MemoryStream
    {
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            stop();
            return Task.CompletedTask;
        }
        public override void Flush() => stop();
    }
}
