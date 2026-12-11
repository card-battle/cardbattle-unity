using System;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// IAssetProvider backed by Resources folders — behavioural bridge for
    /// projects that have not migrated to Addressables yet. Keys are paths
    /// relative to a Resources root (same contract as Resources.Load).
    /// </summary>
    public sealed class ResourcesProvider : IAssetProvider
    {
        public void LoadAsync<T>(string key, Action<T> onLoaded) where T : UnityEngine.Object
        {
            var request = Resources.LoadAsync<T>(key);
            request.completed += _ => onLoaded?.Invoke(request.asset as T);
        }

        public T Load<T>(string key) where T : UnityEngine.Object => Resources.Load<T>(key);

        public void Release(UnityEngine.Object asset)
        {
            // Resources lifetime is managed by Unity; individual release is a no-op.
        }
    }
}
