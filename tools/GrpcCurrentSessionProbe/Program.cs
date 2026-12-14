using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Agents.Api.Grpc.V1;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;

// Запуск: dotnet run --project tools/GrpcCurrentSessionProbe -- <https://private-route> Chat @role
// JWT только через CHAT_GRPC_TOKEN (никогда не выводится в stdout или ошибках).
if (args.Length != 3 || !Uri.TryCreate(args[0], UriKind.Absolute, out var address))
{
    Console.Error.WriteLine("Usage: GrpcCurrentSessionProbe <url> <product> <role> (CHAT_GRPC_TOKEN env optional)");
    return 2;
}

var query = new CurrentSessionRequest { Product = args[1], Role = args[2] };
var token = Environment.GetEnvironmentVariable("CHAT_GRPC_TOKEN");
using var channel = GrpcChannel.ForAddress(address);
var client = new AgentsQueryService.AgentsQueryServiceClient(channel);
var headers = string.IsNullOrWhiteSpace(token)
    ? null
    : new Metadata { { "authorization", $"Bearer {token}" } };

try
{
    var call = client.CurrentSessionAsync(query, headers, deadline: DateTime.UtcNow.AddSeconds(10));
    var response = await call;
    var wire = await InspectWireAsync(address, query, token);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        status = (int)call.GetStatus().StatusCode, wire.HttpStatus, wire.ContentType,
        wire.GrpcStatusPresent, wire.GrpcStatus, wire.GrpcStatusInTrailers,
        response.Product, response.Role, response.SessionId, response.RegisteredAt
    }));
    return 0;
}
catch (RpcException exception)
{
    // Только числовой статус; текст серверной ошибки может содержать пользовательские данные.
    var wire = await InspectWireAsync(address, query, token);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        status = (int)exception.StatusCode, wire.HttpStatus, wire.ContentType,
        wire.GrpcStatusPresent, wire.GrpcStatus, wire.GrpcStatusInTrailers
    }));
    return wire.GrpcStatusPresent ? 1 : 3; // 3 = клиент мог синтезировать status из HTTP ошибки.
}

static async Task<(int HttpStatus, string? ContentType, bool GrpcStatusPresent,
    string? GrpcStatus, bool GrpcStatusInTrailers)> InspectWireAsync(
    Uri address, CurrentSessionRequest query, string? token)
{
    using var http = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(10) };
    var data = query.ToByteArray();
    var frame = new byte[data.Length + 5];
    BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1, 4), data.Length);
    data.CopyTo(frame.AsSpan(5));
    using var request = new HttpRequestMessage(HttpMethod.Post,
        "/chat.agents.v1.AgentsQueryService/CurrentSession")
    {
        Version = HttpVersion.Version20,
        VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        Content = new ByteArrayContent(frame)
    };
    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
    request.Headers.TryAddWithoutValidation("te", "trailers");
    if (!string.IsNullOrWhiteSpace(token))
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    try
    {
        using var response = await http.SendAsync(request);
        _ = await response.Content.ReadAsByteArrayAsync();
        var trailer = response.TrailingHeaders.TryGetValues("grpc-status", out var trailerValues);
        var header = response.Headers.TryGetValues("grpc-status", out var headerValues);
        var code = trailer ? trailerValues?.SingleOrDefault() : header ? headerValues?.SingleOrDefault() : null;
        return ((int)response.StatusCode, response.Content.Headers.ContentType?.MediaType,
            code is not null, code, trailer);
    }
    catch (HttpRequestException)
    {
        return (0, null, false, null, false);
    }
}
