// LOCAL PATCH: upstream ships this file with a second, unrelated "NativeWebSocket"-named jslib
// block (WebSocketAllocate/WebSocketConnect/etc., backing their now-deleted desktop WebSocket.cs —
// see TransportFactory.cs's LOCAL PATCH comment for why that C# half was removed). Left in place,
// its top-level `var NativeWebSocket = {...}` collided at the compiled-JS-bundle level with this
// project's separate, already-installed NativeWebSocket package (used elsewhere, e.g. by the
// Solana SDK) — surfaced at runtime as "NativeWebSocket is not defined" during a real WebGL build.
// Trimmed down to just the SocketIO_WebSocket_* functions WebGLWebSocketTransport.cs actually
// calls.
mergeInto(LibraryManager.library, {
  SocketIO_WebSocket_Create: function(idPtr, urlPtr) {
    var id = UTF8ToString(idPtr);
    var url = UTF8ToString(urlPtr);

    if (!window.__socketioSockets)
      window.__socketioSockets = {};

    var ws = new WebSocket(url);
    ws.binaryType = "arraybuffer";

    ws.onopen = function() {
      SendMessage("WebGLSocketBridge", "JSOnOpen", id);
    };

    ws.onclose = function() {
      SendMessage("WebGLSocketBridge", "JSOnClose", id);
    };

    ws.onerror = function() {
      SendMessage("WebGLSocketBridge", "JSOnError", id);
    };

    ws.onmessage = function(e) {
      if (typeof e.data === "string") {
        // Include socket ID prefix for routing
        SendMessage("WebGLSocketBridge", "JSOnText", id + ":" + e.data);
      } else {
        var bytes = new Uint8Array(e.data);
        var ptr = _malloc(bytes.length);
        HEAPU8.set(bytes, ptr);
        // Include socket ID for routing.
        // SAFETY: _free(ptr) below is only correct because Unity's SendMessage is
        // synchronous — JSOnBinary runs to completion (Marshal.Copy reads the heap)
        // before SendMessage returns and we free the buffer. This holds on Unity
        // 2020.1–6000.x (IL2CPP WebGL). If a future Unity runtime makes SendMessage
        // asynchronous, this becomes a use-after-free and the copy must move JS-side
        // (e.g. pass the bytes as base64) instead of freeing here. See security audit #3.
        SendMessage("WebGLSocketBridge", "JSOnBinary", id + "," + ptr + "," + bytes.length);
        _free(ptr);
      }
    };

    window.__socketioSockets[id] = ws;
  },

  SocketIO_WebSocket_SendText: function(idPtr, msgPtr) {
    var id = UTF8ToString(idPtr);
    var msg = UTF8ToString(msgPtr);
    if (window.__socketioSockets[id]) {
      window.__socketioSockets[id].send(msg);
    }
  },

  SocketIO_WebSocket_SendBinary: function(idPtr, ptr, len) {
    var id = UTF8ToString(idPtr);
    var data = HEAPU8.slice(ptr, ptr + len);
    if (window.__socketioSockets[id]) {
      window.__socketioSockets[id].send(data);
    }
  },

  SocketIO_WebSocket_Close: function(idPtr) {
    var id = UTF8ToString(idPtr);
    if (window.__socketioSockets[id]) {
      window.__socketioSockets[id].close();
      delete window.__socketioSockets[id];
    }
  }
});
