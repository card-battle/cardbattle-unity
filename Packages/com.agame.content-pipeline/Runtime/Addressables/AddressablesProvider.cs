#if AGAME_ADDRESSABLES
using System;
using System.Collections.Generic;
using AGame.Core;
using Cysharp.Threading.Tasks;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// IAssetProvider backed by AddressableManager, so game code that only depends on
    /// IAssetProvider can be backed by Addressables (local or remote-hosted) instead of
    /// Resources. Tracks which key each returned asset was loaded with internally, since
    /// IAssetProvider.Release only receives the asset, not the key, but
    /// AddressableManager.Release needs the key to find its ref-counted handle.
    /// </summary>
    public sealed class AddressablesProvider : IAssetProvider
    {
        private readonly Dictionary<UnityEngine.Object, string> _keysByAsset = new();

        public async void LoadAsync<T>(string key, Action<T> onLoaded) where T : UnityEngine.Object
        {
            // async void can't propagate exceptions back to a caller awaiting via the onLoaded
            // callback (e.g. FallbackAssetProvider.LoadFrom's UniTaskCompletionSource, in turn
            // awaited by HybridCLRLoader.LoadDllBytesAsync) - an uncaught throw here would vanish
            // into Unity's unhandled-exception logger and leave onLoaded never invoked, hanging
            // that caller's await forever instead of surfacing as a resolvable failure.
            try
            {
                var result = await LoadAndTrack<T>(key);
                onLoaded?.Invoke(result);
            }
            catch (Exception e)
            {
                GameLog.LogError($"[AddressablesProvider] LoadAsync('{key}') failed: {e}");
                onLoaded?.Invoke(null);
            }
        }

        public T Load<T>(string key) where T : UnityEngine.Object
        {
            // Addressables has no synchronous load path - blocking the main thread on
            // LoadAssetAsync would deadlock (nothing can advance the operation while the
            // player loop that drives it is itself blocked). Use LoadAsync instead.
            throw new NotSupportedException(
                "AddressablesProvider does not support synchronous Load - Addressables has " +
                "no synchronous API. Use LoadAsync instead.");
        }

        public void Release(UnityEngine.Object asset)
        {
            if (asset == null) return;
            if (_keysByAsset.TryGetValue(asset, out var key))
            {
                _keysByAsset.Remove(asset);
                AddressableManager.Instance.Release(key);
            }
        }

        private async UniTask<T> LoadAndTrack<T>(string key) where T : UnityEngine.Object
        {
            // Probe first: LoadAssetAsync throws InvalidKeyException for an unknown key, but the
            // IAssetProvider contract is that a missing key resolves to null so callers (e.g. a
            // fallback provider) can skip or try another store. LoadAssetAsync keeps throwing for
            // its own callers; only this provider swallows the miss.
            if (!await AddressableManager.Instance.HasAssetAsync(key))
                return null;

            var result = await AddressableManager.Instance.LoadAssetAsync<T>(key);
            if (result != null) _keysByAsset[result] = key;
            return result;
        }
    }
}
#endif
