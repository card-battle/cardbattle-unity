#if AGAME_HYBRIDCLR
using System.Collections.Generic;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Lists the dlls HybridCLRLoader must load at startup, matching what
    /// Tools > HybridCLR > Generate produces for the current project. Create via
    /// Assets > Create > AGame > Content Pipeline > HybridCLR Config.
    /// </summary>
    [CreateAssetMenu(fileName = "HybridCLRConfig", menuName = "AGame/Content Pipeline/HybridCLR Config")]
    public class HybridCLRConfig : ScriptableObject
    {
        [Tooltip(
            "AOT assembly dll names (without extension) needing supplementary metadata before " +
            "any hot-update code runs - see HybridCLRData/AssembliesPostIl2CppStrip after " +
            "running Generate. Order does not matter.")]
        [SerializeField]
        private string[] _aotAssemblyNames;

        [Tooltip(
            "Hot update assembly dll names (without extension), listed in dependency order - " +
            "an assembly must come after every hot-update assembly it references, since " +
            "Assembly.Load resolves references against what's already loaded.")]
        [SerializeField]
        private string[] _hotUpdateAssemblyNames;

        public IReadOnlyList<string> AotAssemblyNames => _aotAssemblyNames;
        public IReadOnlyList<string> HotUpdateAssemblyNames => _hotUpdateAssemblyNames;
    }
}
#endif
