using Microsoft.Extensions.Options;

namespace Board.Api.Indexing;

/// <summary>Приватный индексатор сверяет только настроенные ref; публичного write API нет.</summary>
public sealed class BoardPoller : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly BoardOptions _options;
    private readonly ILogger<BoardPoller> _logger;

    public BoardPoller(IServiceScopeFactory scopes, IOptions<BoardOptions> options, ILogger<BoardPoller> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.Projects.Count == 0) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _options.PollSeconds)));
        do
        {
            foreach (var product in _options.Projects.Keys.OrderBy(item => item, StringComparer.Ordinal))
            {
                try
                {
                    await using var scope = _scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<BoardPublisher>()
                        .PublishAsync(product, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(exception, "Board snapshot build failed for {Product}", product);
                }
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
