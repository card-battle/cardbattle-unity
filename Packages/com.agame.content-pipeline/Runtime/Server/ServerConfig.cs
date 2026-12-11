using System.Collections.Generic;
using UnityEngine;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// A named value (URL, key, ...) with a per-environment override. Add as many as you like to
    /// ServerConfig.Entries; look one up by Key via ServerConfig.Get and it resolves to the value
    /// for the config's active environment.
    /// </summary>
    [System.Serializable]
    public class ServerEntry
    {
        [Tooltip("Name you look this value up by in code, e.g. \"ApiBaseUrl\" or \"AuthUrl\".")]
        public string Key;

        [Tooltip("Value used when the active environment is Local.")]
        public string Local;

        [Tooltip("Value used when the active environment is Development.")]
        public string Development;

        [Tooltip("Value used when the active environment is Production.")]
        public string Production;

        public string ValueFor(ServerConfig.Environment environment) => environment switch
        {
            ServerConfig.Environment.Development => Development,
            ServerConfig.Environment.Production => Production,
            _ => Local
        };
    }

    /// <summary>
    /// Single source of truth for backend server endpoints. Unlike the other content-pipeline
    /// configs it isn't gated by an optional package, so it's always available. Create via
    /// Assets > Create > AGame > Content Pipeline > Server Config.
    /// </summary>
    [CreateAssetMenu(fileName = "ServerConfig", menuName = "AGame/Content Pipeline/Server Config")]
    public class ServerConfig : ScriptableObject
    {
        public enum Environment
        {
            Local,
            Development,
            Production,
        }

        /// <summary>Key of the entry returned by <see cref="ServerUrl"/>.</summary>
        public const string ServerUrlKey = "Server";

        [Tooltip(
            "Which environment's values are active. Set per-environment (e.g. Production in a " +
            "Production build profile, Development in a Dev/QA one, Local when pointing at a server " +
            "on the same network for on-device testing).")]
        [SerializeField]
        private Environment _environment = Environment.Local;

        [Tooltip(
            "Your own named values (URLs, keys, ...), each with a per-environment override. Add " +
            "entries here, then look them up in code with Get(\"<Key>\"), which returns the value " +
            "for the active environment above.")]
        [SerializeField]
        private List<ServerEntry> _entries = new();

        public Environment ActiveEnvironment => _environment;

        public IReadOnlyList<ServerEntry> Entries => _entries;

        /// <summary>Convenience for the entry named <see cref="ServerUrlKey"/> at the active environment.</summary>
        public string ServerUrl => Get(ServerUrlKey);

        /// <summary>Value of the entry named <paramref name="key"/> for the active environment, or null if no entry has that key.</summary>
        public string Get(string key)
        {
            foreach (var entry in _entries)
                if (entry.Key == key)
                    return entry.ValueFor(_environment);
            return null;
        }

        public bool TryGet(string key, out string value)
        {
            value = Get(key);
            return value != null;
        }
    }
}
