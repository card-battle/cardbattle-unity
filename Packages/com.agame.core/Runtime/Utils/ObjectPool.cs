using System;
using System.Collections.Generic;
using UnityEngine;

namespace AGame.Core
{
    /// <summary>
    ///     Reusable pool of pooled <see cref="Component" /> instances, to avoid the GC churn and
    ///     hitches of Instantiate/Destroy for frequently spawned objects (bullets, VFX, UI cells).
    ///
    ///     Safe against the common footguns: double-release can't hand the same instance to two
    ///     callers, releasing null is ignored, and objects destroyed while pooled are skipped.
    ///     Use <paramref name="onGet" />/<paramref name="onRelease" /> to reset per-spawn state.
    /// </summary>
    public class ObjectPool<T> where T : Component
    {
        private readonly Queue<T> _pool = new();

        // Mirrors the queue's contents so Release can reject an object that's already pooled.
        private readonly HashSet<T> _inPool = new();

        // Instances currently handed out by Get() and not yet released. Powers CountActive.
        private readonly HashSet<T> _active = new();

        private readonly T _prefab;
        private readonly Transform _parent;
        private readonly int _maxSize;
        private readonly Action<T> _onGet;
        private readonly Action<T> _onRelease;

        /// <summary>Number of inactive instances currently sitting in the pool.</summary>
        public int CountInactive => _pool.Count;

        /// <summary>Number of instances currently handed out (via <see cref="Get" />) and not yet released.</summary>
        public int CountActive => _active.Count;

        /// <summary>Total instances this pool is tracking, active plus inactive.</summary>
        public int CountAll => _active.Count + _pool.Count;

        /// <param name="prefab">Prefab to clone when the pool is empty. Required.</param>
        /// <param name="initialSize">How many instances to pre-instantiate up front.</param>
        /// <param name="parent">Optional transform that pooled/inactive instances are parented under.</param>
        /// <param name="maxSize">
        ///     Cap on retained inactive instances; extra releases are destroyed instead of pooled.
        ///     Pass 0 (or negative) for an unbounded pool.
        /// </param>
        /// <param name="onGet">Invoked on each instance handed out by <see cref="Get" /> (after activation).</param>
        /// <param name="onRelease">Invoked on each instance returned via <see cref="Release" /> (before deactivation).</param>
        public ObjectPool(T prefab, int initialSize, Transform parent = null, int maxSize = 0,
            Action<T> onGet = null, Action<T> onRelease = null)
        {
            if (prefab == null)
                throw new ArgumentNullException(nameof(prefab), "ObjectPool<T> requires a non-null prefab.");

            _prefab = prefab;
            _parent = parent;
            _maxSize = maxSize;
            _onGet = onGet;
            _onRelease = onRelease;

            // A cap below the requested prewarm would instantiate objects just to destroy them on
            // Release. Clamp so we only ever prewarm what the pool can actually retain.
            if (_maxSize > 0 && initialSize > _maxSize)
            {
                GameLog.LogWarning($"[ObjectPool] initialSize ({initialSize}) exceeds maxSize ({_maxSize}); " +
                                  $"prewarming {_maxSize} instead.");
                initialSize = _maxSize;
            }

            for (var i = 0; i < initialSize; i++) Release(CreateNew());
        }

        private T CreateNew() => UnityEngine.Object.Instantiate(_prefab, _parent);

        /// <summary>
        ///     Returns an active instance from the pool, creating a new one if the pool is empty.
        /// </summary>
        public T Get()
        {
            T obj = null;

            // Discard any instances that were destroyed (scene unload, manual Destroy) while pooled.
            while (obj == null && _pool.Count > 0)
            {
                obj = _pool.Dequeue();
                _inPool.Remove(obj);
            }

            if (obj == null) obj = CreateNew();

            _active.Add(obj);
            obj.gameObject.SetActive(true);
            _onGet?.Invoke(obj);
            return obj;
        }

        /// <summary>
        ///     Returns an instance to the pool. No-op if <paramref name="obj" /> is null or already
        ///     pooled. Over the <see cref="_maxSize" /> cap the instance is destroyed instead.
        /// </summary>
        public void Release(T obj)
        {
            if (obj == null) return;

            // Reject double-release: enqueuing the same instance twice would let Get() return it
            // to two different callers.
            if (!_inPool.Add(obj)) return;

            // No longer handed out — keep CountActive/CountAll accurate.
            _active.Remove(obj);

            // Enforce the cap by destroying overflow rather than growing the pool forever.
            if (_maxSize > 0 && _pool.Count >= _maxSize)
            {
                _inPool.Remove(obj);
                UnityEngine.Object.Destroy(obj.gameObject);
                return;
            }

            _onRelease?.Invoke(obj);
            obj.gameObject.SetActive(false);
            obj.transform.SetParent(_parent,false);
            _pool.Enqueue(obj);
        }

        /// <summary>
        ///     Destroys all inactive instances and empties the pool. Instances currently in use
        ///     (handed out by <see cref="Get" /> and not yet released) are the caller's responsibility.
        /// </summary>
        public void Clear()
        {
            foreach (var obj in _pool)
                if (obj != null)
                    UnityEngine.Object.Destroy(obj.gameObject);

            _pool.Clear();
            _inPool.Clear();
        }

        /// <summary>
        ///     Destroys every instance the pool knows about — inactive <b>and</b> currently in use —
        ///     then empties the pool. Use on hard teardown (scene unload) where checked-out objects
        ///     should not survive. Any outstanding references held elsewhere become destroyed
        ///     (Unity fake-null) afterwards.
        /// </summary>
        public void ClearAll()
        {
            foreach (var obj in _active)
                if (obj != null)
                    UnityEngine.Object.Destroy(obj.gameObject);

            _active.Clear();
            Clear();
        }
    }
}
