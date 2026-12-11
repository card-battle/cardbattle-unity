#if AGAME_HYBRIDCLR
using System;
using System.Linq;
using System.Reflection;
using AGame.Core;
using Cysharp.Threading.Tasks;
using HybridCLR;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Loads HybridCLR's AOT supplementary metadata and hot-update assemblies at startup,
    /// via IAssetProvider so the dlls (shipped as byte assets - Unity won't include a raw
    /// .dll, so they must be renamed to .bytes on the way in) can come from Resources today
    /// or Addressables later without this changing. Must complete before any hot-update
    /// type is referenced or instantiated.
    /// </summary>
    public static class HybridCLRLoader
    {
        public static bool IsLoaded { get; private set; }

        /// <summary>Loads every AOT and hot-update dll listed in config, in order. Safe to call once; repeat calls no-op.</summary>
        public static async UniTask LoadAsync(IAssetProvider assetProvider, HybridCLRConfig config)
        {
            if (IsLoaded) return;
            if (assetProvider == null) throw new ArgumentNullException(nameof(assetProvider));
            if (config == null) throw new ArgumentNullException(nameof(config));

            foreach (var name in config.AotAssemblyNames)
            {
                var bytes = await LoadDllBytesAsync(assetProvider, name);
                if (bytes == null) continue; // not in Addressables or the build - skip (warned already)
                var result = RuntimeApi.LoadMetadataForAOTAssembly(bytes, HomologousImageMode.SuperSet);
                if (result != LoadImageErrorCode.OK)
                    GameLog.LogError($"[HybridCLRLoader] Failed to load AOT metadata for '{name}': {result}");
            }

            foreach (var name in config.HotUpdateAssemblyNames)
            {
                var bytes = await LoadDllBytesAsync(assetProvider, name);
                if (bytes == null) continue; // not in Addressables or the build - skip (warned already)
                Assembly.Load(bytes);
            }

            IsLoaded = true;
        }

        /// <summary>
        /// Loads a single hot-update assembly at runtime (one .bytes via IAssetProvider, then
        /// Assembly.Load) and returns it. This is the chain-load hook for assemblies that aren't in
        /// the bootstrap config - e.g. a HotUpdate.Main() that pulls in a HotUpdate2 shipped after
        /// the build, so the baked HybridCLRConfig never has to change. If an assembly with that name
        /// is already loaded (by LoadAsync or a prior call) the existing instance is returned instead
        /// of loading a second copy, so it's safe to call more than once.
        ///
        /// The AOT metadata this assembly relies on must already be loaded (LoadAsync loads the
        /// bootstrap AOT list) and the assembly must stay within the build's frozen AOT surface
        /// (no new AOT generic instantiations / no stripped APIs), same as any hot-update code.
        /// </summary>
        public static async UniTask<Assembly> LoadHotUpdateAssemblyAsync(IAssetProvider assetProvider, string assemblyName)
        {
            if (assetProvider == null) throw new ArgumentNullException(nameof(assetProvider));
            if (string.IsNullOrEmpty(assemblyName))
                throw new ArgumentException("Assembly name is required.", nameof(assemblyName));

            var existing = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == assemblyName);
            if (existing != null) return existing;

            var bytes = await LoadDllBytesAsync(assetProvider, assemblyName);
            if (bytes == null) return null; // not in Addressables or the build - skip (warned already)
            return Assembly.Load(bytes);
        }

        /// <summary>
        /// Finds a loaded hot-update assembly by name and invokes a static method on it by
        /// name - the hand-off point into hot-update code, since AOT code can't reference
        /// hot-update types at compile time. Call after LoadAsync completes. Returns false
        /// (and logs) if the assembly, type, or method isn't found.
        /// </summary>
        public static bool InvokeEntryPoint(string assemblyName, string typeName, string methodName = "Main")
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == assemblyName);
            var method = assembly?.GetType(typeName)?.GetMethod(methodName);
            if (method == null)
            {
                GameLog.LogError($"[HybridCLRLoader] Could not find {assemblyName}.{typeName}.{methodName} to invoke.");
                return false;
            }

            method.Invoke(null, null);
            return true;
        }

        private static async UniTask<byte[]> LoadDllBytesAsync(IAssetProvider assetProvider, string dllName)
        {
            var tcs = new UniTaskCompletionSource<TextAsset>();
            assetProvider.LoadAsync<TextAsset>(dllName, asset => tcs.TrySetResult(asset));
            var asset = await tcs.Task;

            if (asset == null)
            {
                // Not found in Addressables nor baked into the build. Return null so the caller
                // skips this assembly rather than crashing - a not-yet-deployed hot-update dll
                // is an expected, benign state.
                GameLog.LogWarning(
                    $"[HybridCLRLoader] No byte asset for '{dllName}' in Addressables or the build " +
                    $"(expected an Addressable keyed '{dllName}' or Resources/{dllName}.bytes); skipping.");
                return null;
            }

            return asset.bytes;
        }
    }
}
#endif
