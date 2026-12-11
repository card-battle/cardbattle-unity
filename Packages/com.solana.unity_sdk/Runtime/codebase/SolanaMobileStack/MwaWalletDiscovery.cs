using System.Threading.Tasks;
using UnityEngine;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>
    /// Reads the cached wallet package for targeted MWA associations.
    /// </summary>
    /// <remarks>
    /// The in-app wallet picker writes the package the user chose (see
    /// <see cref="MwaWalletIdentity.RememberWalletPackage"/>); this reads it back out of
    /// <see cref="IMwaWalletSelectionCache"/>.
    /// </remarks>
    public static class MwaWalletDiscovery
    {
        /// <summary>
        /// Returns the cached wallet package to target, or <c>null</c> when none
        /// is cached — in which case the caller fires an untargeted intent and Android
        /// decides. That is a fail-soft, not the normal path (see PATCHES.md, "P12").
        /// </summary>
        public static async Task<string> ResolveWalletPackage(IMwaWalletSelectionCache cache)
        {
            if (cache == null)
                return null;

            string cached;
            try
            {
                cached = await cache.GetSelectedWalletPackage();
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[MWA][Discovery] Failed to read cached wallet package: {e.Message}. The intent will be untargeted.");
                return null;
            }
            if (!string.IsNullOrEmpty(cached))
            {
                Debug.Log($"[MWA][Discovery] Using cached wallet: {cached}");
                return cached;
            }

            Debug.Log("[MWA][Discovery] No cached wallet package; intent will be untargeted " +
                      "(Android picks the wallet). The in-app picker should have prevented this.");
            return null;
        }
    }
}
