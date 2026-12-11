namespace MagitharSocketIO.Transport
{
    /// <summary>
    /// Factory delegate for creating fresh transports.
    /// CRITICAL: Must return a NEW instance on every call.
    /// This enables clean reconnect resets.
    /// </summary>
    public delegate ITransport TransportFactory();

    /// <summary>
    /// Helper class for creating platform-specific transport factories.
    /// </summary>
    public static class TransportFactoryHelper
    {
        /// <summary>
        /// Creates a platform-appropriate transport factory: WebGLWebSocketTransport for real
        /// WebGL Player builds, DesktopWebSocketTransport (a ClientWebSocket-backed transport
        /// written for this project — see its doc comment for why) everywhere else. Upstream's
        /// own desktop transport (a vendored fork of NativeWebSocket) isn't used here: it collided
        /// (CS0436) with the separate NativeWebSocket copy this project already bundles via
        /// com.solana.unity_sdk.
        /// </summary>
        public static TransportFactory CreateDefault()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return () => new WebGLWebSocketTransport();
#else
            return () => new DesktopWebSocketTransport();
#endif
        }
    }
}
