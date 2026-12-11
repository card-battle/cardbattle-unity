#if AGAME_ADDRESSABLES
using System;
using System.Collections.Generic;
using AGame.Core;
using Cysharp.Threading.Tasks;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// IAssetProvider that tries a primary provider first and falls back to a secondary
    /// provider when the primary returns null (the key isn't in the primary's store). Used
    /// to prefer Addressables (remote / post-build updatable) but fall back to assets baked
    /// into the player via Resources, then skip gracefully (null) when neither has the key -
    /// so a not-yet-deployed Addressable is a no-op, not an error. Remembers which provider
    /// served each asset so Release routes back to the one that loaded it.
    /// </summary>
    public sealed class FallbackAssetProvider : IAssetProvider
    {
        private readonly IAssetProvider _primary;
        private readonly IAssetProvider _fallback;
        private readonly Dictionary<UnityEngine.Object, IAssetProvider> _ownerByAsset = new();

        public FallbackAssetProvider(IAssetProvider primary, IAssetProvider fallback)
        {
            _primary = primary ?? throw new ArgumentNullException(nameof(primary));
            _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
        }

        public async void LoadAsync<T>(string key, Action<T> onLoaded) where T : UnityEngine.Object
        {
            // async void can't propagate exceptions back to a caller awaiting via the onLoaded
            // callback (e.g. HybridCLRLoader.LoadDllBytesAsync's UniTaskCompletionSource) - an
            // uncaught throw here would vanish into Unity's unhandled-exception logger and leave
            // onLoaded never invoked, hanging that caller's await forever instead of surfacing as
            // the documented "missing key resolves to null" outcome.
            try
            {
                var asset = await LoadFrom<T>(_primary, key);
                var owner = _primary;
                if (asset == null)
                {
                    asset = await LoadFrom<T>(_fallback, key);
                    owner = _fallback;
                }

                if (asset != null) _ownerByAsset[asset] = owner;
                onLoaded?.Invoke(asset);
            }
            catch (Exception e)
            {
                GameLog.LogError($"[FallbackAssetProvider] LoadAsync('{key}') failed: {e}");
                onLoaded?.Invoke(null);
            }
        }

        public T Load<T>(string key) where T : UnityEngine.Object
        {
            var asset = _primary.Load<T>(key);
            var owner = _primary;
            if (asset == null)
            {
                asset = _fallback.Load<T>(key);
                owner = _fallback;
            }

            if (asset != null) _ownerByAsset[asset] = owner;
            return asset;
        }

        public void Release(UnityEngine.Object asset)
        {
            if (asset == null) return;
            if (_ownerByAsset.TryGetValue(asset, out var owner))
            {
                _ownerByAsset.Remove(asset);
                owner.Release(asset);
            }
        }

        private static UniTask<T> LoadFrom<T>(IAssetProvider provider, string key) where T : UnityEngine.Object
        {
            var tcs = new UniTaskCompletionSource<T>();
            provider.LoadAsync<T>(key, asset => tcs.TrySetResult(asset));
            return tcs.Task;
        }
    }
}
#endif
