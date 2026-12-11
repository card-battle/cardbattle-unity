#if UNITY_WEBGL && !UNITY_EDITOR
using AGame.Core;
using UnityEngine;
using UnityEngine.AddressableAssets;

/// <summary>
/// WebGL-only. Forces the Addressables catalog files to be re-fetched on every page load by
/// appending a per-load query string to their URLs.
///
/// settings.json, catalog.hash and catalog.bin keep the same filename in every build but their
/// contents change whenever any addressable asset changes. The host serves them
/// "Cache-Control: public, max-age=604800, immutable", so a returning browser does not even
/// revalidate them for a week — and Cloudflare holds its own stale copy at the edge, which was
/// observed serving a six-day-old catalog.bin while the origin already had the new one. A player
/// in that state runs the new engine against last week's asset index: every bundle name in it
/// carries the old content hash, so the requests resolve to files the deploy has already replaced.
/// Clearing the browser cache does not help, because the stale copy is the edge's, not theirs.
///
/// Appending "?v=&lt;per-load stamp&gt;" gives those files a cache key nothing has seen before, at
/// both layers (verified: a query-stringed catalog.bin request returns cf-cache-status: MISS on the
/// live host, so query strings are part of its cache key). The cost is one ~35KB re-fetch per boot,
/// against the ~28MB of wasm+data the same boot already pulls.
///
/// Bundles are deliberately left alone: their filenames already contain a content hash, so
/// immutable caching is exactly right for them and busting it would re-download every asset on
/// every load. The proper fix is for the host to stop sending "immutable" on the catalog files;
/// this keeps players unbroken until it does, and is harmless afterwards.
///
/// settings.json is deliberately left alone too, for the opposite reason bundles are: it ships in
/// this build's own StreamingAssets, not on the separately-versioned remote host the catalog
/// staleness problem above lives on (see the two-part WebGL deploy: game host vs. S3-by-
/// bundleVersion). It can never go stale relative to the player serving it — an outdated
/// settings.json would mean this whole player build is outdated, which one busted file can't fix
/// anyway since wasm/data aren't busted either. Busting it just adds an always-uncached request to
/// every boot for no protection.
/// </summary>
public static class AddressablesCacheBuster
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Install()
    {
        // BeforeSceneLoad runs ahead of every Awake, so this is in place before AddressableManager
        // (com.agame.content-pipeline) makes Addressables' first request.
        string stamp = System.DateTime.UtcNow.Ticks.ToString("x");

        Addressables.WebRequestOverride = request =>
        {
            string url = request.url;
            if (url.EndsWith(".bundle") || url.EndsWith("settings.json")) return;

            request.url = url + (url.Contains("?") ? "&" : "?") + "v=" + stamp;
        };

        GameLog.Log($"[AddressablesCacheBuster] Catalog requests tagged with v={stamp}.");
    }
}
#endif
