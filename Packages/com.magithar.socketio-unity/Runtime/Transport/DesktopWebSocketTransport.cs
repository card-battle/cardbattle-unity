#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MagitharSocketIO.Runtime;
using MagitharSocketIO.UnityIntegration;

namespace MagitharSocketIO.Transport
{
    /// <summary>
    /// Editor/Android/iOS WebSocket transport — everywhere except real WebGL Player builds (see
    /// WebGLWebSocketTransport for that half). Built directly on
    /// System.Net.WebSockets.ClientWebSocket (the same BCL primitive com.itisnajim.socketiounity's
    /// own transport used here previously, proven to work under IL2CPP on these platforms) rather
    /// than on the project's separate com.solana.unity_sdk-bundled NativeWebSocket.dll, for two
    /// reasons: that DLL's PluginImporter disables it for the Editor platform (it exists there only
    /// for the on-device Solana Mobile Wallet Adapter flow), which would break Editor Play Mode
    /// socket testing entirely; and reusing it would risk reintroducing the exact CS0436 collision
    /// that got Magithar's own upstream desktop transport (itself a vendored fork of that identical
    /// NativeWebSocket library) deleted from this package in the first place — see
    /// TransportFactoryHelper's doc comment.
    ///
    /// Unlike NativeWebSocket-based transports, ClientWebSocket reports each frame's real
    /// WebSocketMessageType, so text vs. binary Engine.IO framing doesn't need the byte-sniffing
    /// heuristic upstream's own desktop transport used.
    ///
    /// Unity installs no SynchronizationContext for plain Task continuations, so every await in
    /// Connect()/ReceiveLoop()/PumpSendQueue() resumes on a thread-pool thread, not the main
    /// thread. OnTextMessage/OnBinaryMessage are safe regardless — they're only ever raised from
    /// Dispatch(), called once per frame from EngineIOClient.Tick() on the main thread — but
    /// OnOpen/OnClose/OnError fire directly from those background continuations, so they're
    /// routed through UnityMainThreadDispatcher (this package's own thread-marshaling utility,
    /// already used by the WebGL half) rather than invoked inline. Skipping this silently broke
    /// every caller up the chain (LoginScene's UI calls, GameLog) with no console output at all —
    /// the connect-timeout error had nowhere safe to land.
    /// </summary>
    internal sealed class DesktopWebSocketTransport : ITransport
    {
        public event Action OnOpen;
        public event Action OnClose;
        public event Action<string> OnTextMessage;
        public event Action<byte[]> OnBinaryMessage;
        public event Action<SocketError> OnError;

        private ClientWebSocket _socket;
        private CancellationTokenSource _cts;

        // Set as soon as Close() is called (or the receive loop ends) so no further sends are
        // attempted; distinct from _closeNotified below since a send can still be mid-flight when
        // the receive loop notices the socket died.
        private volatile bool _closing;
        // Guards against firing OnClose twice (once from an intentional Close(), once from the
        // receive loop's own teardown) — both paths funnel through HandleClosed().
        private bool _closeNotified;

        private readonly object _incomingLock = new object();
        private readonly List<(bool isText, byte[] data)> _incoming = new List<(bool, byte[])>();

        private readonly object _sendLock = new object();
        private readonly Queue<(WebSocketMessageType type, byte[] data)> _sendQueue =
            new Queue<(WebSocketMessageType, byte[])>();
        private bool _sending;

        public async void Connect(string url)
        {
            try
            {
                _cts = new CancellationTokenSource();
                _socket = new ClientWebSocket();

                await _socket.ConnectAsync(new Uri(url), _cts.Token);
                UnityMainThreadDispatcher.Enqueue(() => OnOpen?.Invoke());

                await ReceiveLoop();
            }
            catch (Exception ex)
            {
                var error = new SocketError(ErrorType.Transport, $"WebSocket connect failed: {ex.Message}");
                UnityMainThreadDispatcher.Enqueue(() => OnError?.Invoke(error));
                HandleClosed();
            }
        }

        private async Task ReceiveLoop()
        {
            var buffer = new byte[8192];
            try
            {
                while (_socket != null && _socket.State == WebSocketState.Open)
                {
                    using var ms = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token);
                        if (result.MessageType == WebSocketMessageType.Close) break;
                        ms.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);

                    if (result.MessageType == WebSocketMessageType.Close) break;

                    var data = ms.ToArray();
                    var isText = result.MessageType == WebSocketMessageType.Text;
                    lock (_incomingLock) _incoming.Add((isText, data));
                }
            }
            catch (Exception)
            {
                // Socket closed/disposed/cancelled mid-receive — fall through to HandleClosed().
            }
            finally
            {
                HandleClosed();
            }
        }

        private void HandleClosed()
        {
            _closing = true;
            if (_closeNotified) return;
            _closeNotified = true;
            UnityMainThreadDispatcher.Enqueue(() => OnClose?.Invoke());
        }

        public void SendText(string message) =>
            Enqueue(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text);

        public void SendBinary(byte[] data) =>
            Enqueue(data, WebSocketMessageType.Binary);

        private void Enqueue(byte[] data, WebSocketMessageType type)
        {
            if (_closing) return;

            lock (_sendLock)
            {
                _sendQueue.Enqueue((type, data));
                if (_sending) return;
                _sending = true;
            }

            _ = PumpSendQueue();
        }

        private async Task PumpSendQueue()
        {
            while (true)
            {
                (WebSocketMessageType type, byte[] data) item;
                lock (_sendLock)
                {
                    if (_sendQueue.Count == 0)
                    {
                        _sending = false;
                        return;
                    }

                    item = _sendQueue.Dequeue();
                }

                if (_closing || _socket == null || _socket.State != WebSocketState.Open) continue;

                try
                {
                    await _socket.SendAsync(new ArraySegment<byte>(item.data), item.type, true, _cts.Token);
                }
                catch (Exception ex)
                {
                    var error = new SocketError(ErrorType.Transport, $"WebSocket send failed: {ex.Message}");
                    UnityMainThreadDispatcher.Enqueue(() => OnError?.Invoke(error));
                }
            }
        }

        public void Close()
        {
            _closing = true;
            try { _cts?.Cancel(); } catch { /* ignore */ }
            var socket = _socket;
            _socket = null;
            try { socket?.Dispose(); } catch { /* ignore */ }
        }

        /// <summary>Marshals queued receive-loop messages onto the main thread — called every
        /// frame by EngineIOClient.Tick() via UnityTickDriver.</summary>
        public void Dispatch()
        {
            List<(bool isText, byte[] data)> batch;
            lock (_incomingLock)
            {
                if (_incoming.Count == 0) return;
                batch = new List<(bool, byte[])>(_incoming);
                _incoming.Clear();
            }

            foreach (var (isText, data) in batch)
            {
                if (isText) OnTextMessage?.Invoke(Encoding.UTF8.GetString(data));
                else OnBinaryMessage?.Invoke(data);
            }
        }
    }
}
#endif
