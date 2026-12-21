namespace LootingBots.Utilities.Pool;

public class ObjectPool<T> : IDisposable
    where T : class
{
    private readonly Stack<T> _pool = [];
    private readonly Func<T> _constructor;
    private readonly Action<T> _onRelease;
    private readonly int _maxSize;
    private bool _isDisposed;

    public int CountAll { get; private set; }
    public int CountActive => CountAll - CountInactive;
    public int CountInactive => _pool.Count;

    public ObjectPool(Func<T> constructor, Action<T> onRelease = null, int initialSize = 1, int maxSize = 10)
    {
        ArgumentNullException.ThrowIfNull(constructor);

        _constructor = constructor;
        _onRelease = onRelease;
        _maxSize = maxSize;

        for (var i = 0; i < initialSize; i++)
        {
            _pool.Push(constructor());
        }
    }

    public T Get()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        CountAll++;
#if DEBUG
        if (_pool.Count == 0)
        {
            LootingBots.LootLog.LogWarning($"Creating new instance of {_constructor.Method.ReturnType.FullName} for pool");
        }
#endif
        return _pool.TryPop(out var instance) ? instance : _constructor();
    }

    public void Release(T instance)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        _onRelease?.Invoke(instance);

        if (CountInactive >= _maxSize)
        {
            CountAll--;
#if DEBUG
            LootingBots.LootLog.LogWarning($"Reached max capacity for pool of {instance.GetType().Name}");
#endif
            return;
        }
        _pool.Push(instance);
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        _pool.Clear();
    }
}

public readonly struct PoolLease<T>(T _instance, ObjectPool<T> _pool) : IDisposable
    where T : class
{
    public void Dispose()
    {
        _pool.Release(_instance);
    }
}
