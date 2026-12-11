#if AGAME_ADDRESSABLES
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Single source of truth for Addressables-related tunables. Referenced by
    /// AddressableManager. Create via Assets > Create > AGame > Content Pipeline > Addressable
    /// Config.
    /// </summary>
    [CreateAssetMenu(fileName = "AddressableConfig", menuName = "AGame/Content Pipeline/Addressable Config")]
    public class AddressableConfig : ScriptableObject
    {
        public enum Environment
        {
            Local,
            Development,
            Production,
        }

        [Tooltip(
            "Which URL below is active. Set per-environment (e.g. Production in a Production " +
            "build profile, Development in a Dev/QA one, Local when hosting the Addressables " +
            "content from a machine on the same network for on-device testing).")]
        [SerializeField]
        private Environment _environment = Environment.Local;

        [Tooltip(
            "Overrides the host of remote (http/https) Addressable locations at runtime when " +
            "_environment is Development, instead of whatever the Addressables Profile baked into " +
            "the build - e.g. to point at a dev/QA CDN without rebuilding. Leave empty to use the " +
            "build's baked-in remote URLs unmodified.")]
        [SerializeField]
        private string _developmentRemoteUrl;

        [Tooltip(
            "Overrides the host of remote (http/https) Addressable locations at runtime when " +
            "_environment is Production, instead of whatever the Addressables Profile baked into " +
            "the build - e.g. to point at a production CDN without rebuilding. Leave empty to use " +
            "the build's baked-in remote URLs unmodified.")]
        [SerializeField]
        private string _productionRemoteUrl;

        [Tooltip(
            "Overrides the host of remote (http/https) Addressable locations at runtime when " +
            "_environment is Local - e.g. a teammate's machine on the same LAN hosting the built " +
            "Addressables content (http://<lan-ip>:<port>) for on-device hot-update testing " +
            "without rebuilding the player. Leave empty to use the build's baked-in remote URLs " +
            "unmodified.")]
        [SerializeField]
        private string _localRemoteUrl;

        public string AddressablesRemoteUrl => _environment switch
        {
            Environment.Development => _developmentRemoteUrl,
            Environment.Local => _localRemoteUrl,
            _ => _productionRemoteUrl
        };
    }
}
#endif