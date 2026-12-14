using System;
using System.Threading;
using System.Threading.Tasks;

namespace Agents.IntegrationTests;

internal static class TestPolling
{
    public static async Task DelayAsync(int milliseconds)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(milliseconds));
        await timer.WaitForNextTickAsync();
    }
}
