using System;
using System.Threading;
using System.Threading.Tasks;

namespace Chat.IntegrationTests;

/// <summary>Ожидание без Thread.Sleep/Task.Delay в тестовых циклах (QG-613).</summary>
internal static class TestPolling
{
    public static async Task DelayAsync(int milliseconds)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(milliseconds));
        await timer.WaitForNextTickAsync();
    }
}
