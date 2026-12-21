using LootingBots.Utilities.Pool;

#pragma warning disable VSTHRD003

namespace LootingBots.Utilities.Extensions;

public static class TaskExtensions
{
    public static async Task<TResult> ReleaseOnFinishAsync<T, TResult>(this Task<TResult> task, PoolLease<T> lease)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(task);

        try
        {
            return await task;
        }
        finally
        {
            lease.Dispose();
        }
    }
}
