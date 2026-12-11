using System;
using System.Collections;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Unified asset-loading facade. Game code depends on this interface only,
    /// so the backing store (Resources today, Addressables later) can change
    /// without touching call sites.
    /// </summary>
    public interface IAssetProvider
    {
        /// <summary>Load an asset by key. Callback receives null when the key is missing.</summary>
        void LoadAsync<T>(string key, Action<T> onLoaded) where T : UnityEngine.Object;

        /// <summary>Synchronous load. Prefer LoadAsync; sync exists for legacy call sites.</summary>
        T Load<T>(string key) where T : UnityEngine.Object;

        /// <summary>Release a previously loaded asset (no-op for Resources).</summary>
        void Release(UnityEngine.Object asset);
    }
}
