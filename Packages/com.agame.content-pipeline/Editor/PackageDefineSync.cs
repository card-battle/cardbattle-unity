using AGame.Core;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Compilation;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Keeps the AGAME_* scripting define symbols (which gate Runtime/**/*.cs on an optional
    /// package actually being installed - Firebase products, Addressables) in sync with which
    /// assemblies actually exist in the project, regardless of how they got there - Package
    /// Importer, drag-and-drop .unitypackage, Assets > Import Package, UPM, or already present
    /// before this tool ever ran. Runs on every domain reload (editor startup, after any
    /// recompile) rather than reacting only to a live import event, so it also catches
    /// assemblies that were already there and cleans up if they get removed.
    /// </summary>
    [InitializeOnLoad]
    internal static class PackageDefineSync
    {
        internal static readonly (string RequiredAssembly, string Define)[] Rules =
        {
            ("Firebase.App", "AGAME_FIREBASE"),
            ("Firebase.Analytics", "AGAME_FIREBASE_ANALYTICS"),
            ("Firebase.RemoteConfig", "AGAME_FIREBASE_REMOTE_CONFIG"),
            ("Firebase.Messaging", "AGAME_FIREBASE_MESSAGING"),
            ("Unity.Addressables", "AGAME_ADDRESSABLES"),
            ("HybridCLR.Runtime", "AGAME_HYBRIDCLR")
        };

        static PackageDefineSync()
        {
            Sync();
        }

        // Firebase ships as precompiled plugin DLLs, not asmdef-backed assemblies, so they only
        // show up via GetPrecompiledAssemblyNames() (as "Firebase.App.dll" etc.) - not
        // GetAssemblies(), which only covers source-compiled (asmdef) assemblies like
        // Addressables. Unity can also lag behind the actual filesystem here (e.g. files
        // deleted outside Unity, such as by git) until a full reimport, so this can read stale
        // until the caller forces one.
        internal static HashSet<string> GetPresentAssemblyNames()
        {
            return new HashSet<string>(
                CompilationPipeline.GetAssemblies(AssembliesType.Player).Select(a => a.name)
                    .Concat(CompilationPipeline.GetPrecompiledAssemblyNames()
                        .Select(n => n.EndsWith(".dll") ? n.Substring(0, n.Length - 4) : n)));
        }

        /// <summary>Re-checks which optional-package assemblies are present and updates defines to match. Returns whether anything changed.</summary>
        internal static bool Sync()
        {
            var assemblyNames = GetPresentAssemblyNames();

            var target = NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup);
            var defines = PlayerSettings.GetScriptingDefineSymbols(target)
                .Split(';')
                .Where(d => !string.IsNullOrEmpty(d))
                .ToList();

            var changed = false;
            foreach (var (requiredAssembly, define) in Rules)
            {
                var shouldBeDefined = assemblyNames.Contains(requiredAssembly);
                var isDefined = defines.Contains(define);

                if (shouldBeDefined && !isDefined)
                {
                    defines.Add(define);
                    changed = true;
                }
                else if (!shouldBeDefined && isDefined)
                {
                    defines.Remove(define);
                    changed = true;
                }
            }

            if (!changed) return false;

            PlayerSettings.SetScriptingDefineSymbols(target, string.Join(";", defines));
            GameLog.Log($"[PackageDefineSync] Synced define symbols: {string.Join(";", defines)}");
            return true;
        }
    }
}