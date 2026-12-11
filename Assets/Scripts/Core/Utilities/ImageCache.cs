using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// Cache of downloaded remote-image Texture2Ds (and the Sprites wrapping them) keyed
/// by URL. Also de-dupes concurrent requests for the same URL (e.g. two CardTiles
/// resolving the same image at once) via _inFlight, so only one download is ever in
/// progress per URL at a time.
///
/// _inFlight/_spriteInFlight store AsyncLazy&lt;T&gt; rather than a raw UniTask&lt;T&gt;: a
/// UniTask returned directly from an async method is single-consumption (awaiting it
/// twice throws), unlike Task&lt;T&gt;, so the de-dupe here needs AsyncLazy's multi-awaiter
/// support instead. Each entry is still removed from its dictionary in the matching
/// Download...'s finally block, so a failed download doesn't get stuck memoized as a
/// permanent failure — the next call creates a fresh AsyncLazy and retries.
///
/// Bounded to MaxEntries with least-recently-used eviction: both the Texture2D and its
/// Sprite are native (unmanaged) objects that GC never reclaims, so evicted entries are
/// explicitly Destroy()-ed to release that memory rather than leaking it for the whole
/// process lifetime. Touch() (and so LRU recency) only fires on a fetch, not merely
/// because something is currently displaying a sprite — so a consumer that wants its
/// currently-shown image protected from eviction while it's still on screen (e.g. a
/// pooled CardTile that may not be re-fetched again for a long time) should call
/// Acquire(url)/Release(url) around it; see their doc comments. Callers that don't
/// (e.g. AvatarLoader's one-shot ApplyTo) rely on MaxEntries being generous enough that
/// their handful of URLs are unlikely to churn out — call Clear() on logout/teardown to
/// drop everything at a known-safe point.
/// </summary>
public static class ImageCache
{
    // Generous enough that everything visible at once stays resident; tune down if
    // memory pressure on low-end devices demands it.
    private const int MaxEntries = 128;

    private static readonly Dictionary<string, Texture2D> _cache = new();
    private static readonly Dictionary<string, Sprite> _spriteCache = new();
    private static readonly Dictionary<string, AsyncLazy<Texture2D>> _inFlight = new();
    private static readonly Dictionary<string, AsyncLazy<Sprite>> _spriteInFlight = new();

    // Ref-counts of consumers currently displaying a URL (see Acquire/Release) — entries
    // here are skipped by eviction regardless of LRU recency.
    private static readonly Dictionary<string, int> _refCounts = new();

    // Access order for LRU eviction — front (First) is most-recently-used. Mirrors the
    // key set of _cache: an entry is added on texture caching and removed on eviction.
    private static readonly LinkedList<string> _lru = new();

    /// <summary>
    /// Marks url as actively displayed, protecting it from LRU eviction until a matching
    /// Release(url) call. Safe to call more than once for the same url (e.g. two tiles
    /// showing the same image) — tracked as a count, only unprotected once every acquirer
    /// has released it. No-op for an empty url.
    /// </summary>
    public static void Acquire(string url)
    {
        if (string.IsNullOrEmpty(url)) return;
        _refCounts.TryGetValue(url, out var count);
        _refCounts[url] = count + 1;
    }

    /// <summary>Releases one Acquire(url) call — see its doc comment. Safe/no-op to call for a url that was never (or is no longer) acquired.</summary>
    public static void Release(string url)
    {
        if (string.IsNullOrEmpty(url)) return;
        if (!_refCounts.TryGetValue(url, out var count)) return;

        if (count <= 1) _refCounts.Remove(url);
        else _refCounts[url] = count - 1;
    }

    /// <summary>
    /// Downloads (or reuses the cached) sprite for url and assigns it to target — the
    /// "safe apply" wrapper shared by every caller that just wants an Image filled in
    /// (AvatarLoader, CardTile): owner is whichever MonoBehaviour called this, checked
    /// after the await so a destroyed/disabled caller doesn't touch a stale target.
    /// </summary>
    public static void ApplyTo(Image target, string url, MonoBehaviour owner)
    {
        ApplyToAsync(target, url, owner).Forget();
    }

    private static async UniTaskVoid ApplyToAsync(Image target, string url, MonoBehaviour owner)
    {
        // Fire-and-forget (.Forget()'d by the caller) — nothing else can catch an
        // exception thrown in here, so it would otherwise propagate as a crash instead of
        // a normal logged error.
        try
        {
            if (target == null || string.IsNullOrEmpty(url)) return;

            var sprite = await GetOrDownloadSprite(url);

            if (owner == null || target == null)
            {
                GameLog.LogWarning($"[ImageCache] Owner or target destroyed before image resolved for '{url}' — discarding result.");
                return;
            }

            if (sprite == null) return; // already logged by GetOrDownload/DownloadAndCache

            target.sprite = sprite;
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }

    /// <summary>Returns a Sprite wrapping the cached/downloaded texture for url — reuses the same Sprite instance across repeat calls for the same url instead of allocating a new one every time.</summary>
    public static UniTask<Sprite> GetOrDownloadSprite(string url)
    {
        if (string.IsNullOrEmpty(url)) return UniTask.FromResult<Sprite>(null);

        if (_spriteCache.TryGetValue(url, out var cachedSprite))
        {
            Touch(url);
            return UniTask.FromResult(cachedSprite);
        }

        if (_spriteInFlight.TryGetValue(url, out var pending)) return pending.Task;

        var lazy = UniTask.Lazy(() => DownloadAndCacheSprite(url));
        _spriteInFlight[url] = lazy;
        return lazy.Task;
    }

    private static async UniTask<Sprite> DownloadAndCacheSprite(string url)
    {
        try
        {
            var texture = await GetOrDownload(url);
            if (texture == null) return null;

            var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
            _spriteCache[url] = sprite;
            return sprite;
        }
        finally
        {
            _spriteInFlight.Remove(url);
        }
    }

    /// <summary>Returns the cached texture for url, an already-in-flight download's result, or kicks off a new download. Null on empty url or download failure — check the console for the specific error.</summary>
    public static UniTask<Texture2D> GetOrDownload(string url)
    {
        if (string.IsNullOrEmpty(url)) return UniTask.FromResult<Texture2D>(null);

        if (_cache.TryGetValue(url, out var cached))
        {
            Touch(url);
            return UniTask.FromResult(cached);
        }

        if (_inFlight.TryGetValue(url, out var pending)) return pending.Task;

        var lazy = UniTask.Lazy(() => DownloadAndCache(url));
        _inFlight[url] = lazy;
        return lazy.Task;
    }

    private static async UniTask<Texture2D> DownloadAndCache(string url)
    {
        try
        {
            using var request = UnityWebRequestTexture.GetTexture(url);
            var op = request.SendWebRequest();
            // Manual poll rather than op.ToUniTask(): that helper throws on a non-success
            // result, which would skip the log-and-return-null handling below and instead
            // propagate as an unhandled exception through the AsyncLazy callers above.
            while (!op.isDone) await UniTask.Yield();

            if (request.result != UnityWebRequest.Result.Success)
            {
                GameLog.LogError($"[ImageCache] Failed to load image '{url}': {request.error}");
                return null;
            }

            var texture = DownloadHandlerTexture.GetContent(request);
            _cache[url] = texture;
            Touch(url);
            EvictIfNeeded(protectedUrl: url);
            return texture;
        }
        finally
        {
            _inFlight.Remove(url);
        }
    }

    /// <summary>Destroys every cached texture/sprite and empties the cache — call at a known-safe point (logout, teardown) where nothing is still displaying them.</summary>
    public static void Clear()
    {
        foreach (var sprite in _spriteCache.Values)
            if (sprite != null) UnityEngine.Object.Destroy(sprite);
        foreach (var texture in _cache.Values)
            if (texture != null) UnityEngine.Object.Destroy(texture);

        _spriteCache.Clear();
        _cache.Clear();
        _lru.Clear();
        _refCounts.Clear();
    }

    /// <summary>Marks url as most-recently-used (moves it to the front of the LRU list, adding it if new).</summary>
    private static void Touch(string url)
    {
        _lru.Remove(url); // no-op if absent; O(n) but the cache is small
        _lru.AddFirst(url);
    }

    /// <summary>
    /// Evicts least-recently-used entries until the cache is back within MaxEntries,
    /// destroying each evicted texture and sprite. Skips URLs with a download still in
    /// flight (an evicted texture can't be pulled out from under an awaiting sprite build),
    /// currently Acquire()'d by a consumer, or protectedUrl — the entry DownloadAndCache just
    /// inserted for the request that triggered this eviction pass. That entry hasn't been
    /// Acquire()'d yet (its Sprite isn't even built until further up the call stack), so
    /// without this exclusion, a cache that's entirely Acquire()'d (every slot genuinely on
    /// screen) would have nothing evictable *except* the URL just fetched — destroying the
    /// very texture the caller is about to use, moments before it could ever be Acquire()'d.
    /// If every existing entry is also protected, the cache simply exceeds MaxEntries by one
    /// until something frees up, rather than destroying a texture requested one line ago.
    /// </summary>
    private static void EvictIfNeeded(string protectedUrl)
    {
        while (_cache.Count > MaxEntries)
        {
            var node = _lru.Last;
            while (node != null && (node.Value == protectedUrl || _inFlight.ContainsKey(node.Value) || _spriteInFlight.ContainsKey(node.Value) || _refCounts.ContainsKey(node.Value)))
                node = node.Previous;

            if (node == null) return; // everything over the cap is pinned by in-flight/acquired/protected work — try later
            Evict(node.Value);
        }
    }

    private static void Evict(string url)
    {
        _lru.Remove(url);

        if (_spriteCache.Remove(url, out var sprite))
        {
            if (sprite != null) UnityEngine.Object.Destroy(sprite); // destroy the wrapper before its texture
        }

        if (_cache.Remove(url, out var texture))
        {
            if (texture != null) UnityEngine.Object.Destroy(texture);
        }
    }
}
