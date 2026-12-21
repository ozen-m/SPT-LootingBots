using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace LootingBots.Utilities.Pool;

public class CollectionPool<TCollection, T>
    where TCollection : class, ICollection<T>, new()
{
    private static readonly ObjectPool<TCollection> _pool = new(() => [], i => i.Clear());

    public static TCollection Get()
    {
        return _pool.Get();
    }

    public static PoolLease<TCollection> Get(out TCollection collection)
    {
        collection = _pool.Get();
        return new PoolLease<TCollection>(collection, _pool);
    }

    public static void Release(TCollection collection)
    {
        _pool.Release(collection);
    }
}

public static class LootColliderPool
{
    private const int LootFinderArraySize = 3072;
    private static readonly ObjectPool<Il2CppReferenceArray<Collider>> _pool = new(New, Clear);

    public static Il2CppReferenceArray<Collider> Get()
    {
        return _pool.Get();
    }

    public static PoolLease<Il2CppReferenceArray<Collider>> Get(out Il2CppReferenceArray<Collider> collection)
    {
        collection = _pool.Get();
        return new PoolLease<Il2CppReferenceArray<Collider>>(collection, _pool);
    }

    public static void Release(Il2CppReferenceArray<Collider> collection)
    {
        _pool.Release(collection);
    }

    private static Il2CppReferenceArray<Collider> New()
    {
        return new Il2CppReferenceArray<Collider>(LootFinderArraySize);
    }

    private static void Clear(Il2CppReferenceArray<Collider> collection)
    {
        for (var i = 0; i < collection.Length; i++)
        {
            collection[i] = null;
        }
    }
}

public class ListPool<T> : CollectionPool<List<T>, T>;

public class Il2CppListPool<T> : CollectionPool<Il2CppSystem.Collections.Generic.List<T>, T>;

public class HashSetPool<T> : CollectionPool<HashSet<T>, T>;

public class DictionaryPool<TKey, TValue> : CollectionPool<Dictionary<TKey, TValue>, KeyValuePair<TKey, TValue>>;
