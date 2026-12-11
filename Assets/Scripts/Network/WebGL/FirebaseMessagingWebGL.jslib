// Bridges FirebaseMessageManager.cs (the WebGL-only C# class, NOT the native SDK one) into the
// firebase-js-sdk Messaging instance initialized by the WebGL build's index.html template — see
// Assets/WebGLTemplates/xNFT/index.html for the actual firebase-js-sdk import/init code and the
// window.__firebaseMessaging* functions this calls into. Same mergeInto/SendMessage pattern as
// this repo's other WebGL bridges (FirebaseRemoteConfigWebGL.jslib, FirebaseAnalyticsWebGL.jslib).
mergeInto(LibraryManager.library, {

  // callbackId round-trips through dynCall so FirebaseMessageManager can match this response back
  // to the UniTaskCompletionSource that's actually waiting on it (RequestPermission/RefreshToken
  // can be in flight more than once, e.g. a rapid double-tap on a "enable notifications" button).
  FirebaseMessagingWebGL_RequestPermissionAndGetToken: function (callbackId, onSucceeded, onFailed) {
    if (typeof window.__firebaseMessagingRequestPermissionAndGetToken !== "function") {
      var msg = "firebase-js-sdk bridge not found on window — check index.html's <script type=\"module\"> block loaded.";
      var len = lengthBytesUTF8(msg);
      var ptr = _malloc(len + 1);
      stringToUTF8(msg, ptr, len + 1);
      {{{ makeDynCall('vii', 'onFailed') }}}(callbackId, ptr);
      _free(ptr);
      return;
    }

    window.__firebaseMessagingRequestPermissionAndGetToken(
      function (token) {
        var len = lengthBytesUTF8(token);
        var ptr = _malloc(len + 1);
        stringToUTF8(token, ptr, len + 1);
        {{{ makeDynCall('vii', 'onSucceeded') }}}(callbackId, ptr);
        _free(ptr);
      },
      function (errorMessage) {
        var msg = errorMessage || "unknown error";
        var len = lengthBytesUTF8(msg);
        var ptr = _malloc(len + 1);
        stringToUTF8(msg, ptr, len + 1);
        {{{ makeDynCall('vii', 'onFailed') }}}(callbackId, ptr);
        _free(ptr);
      }
    );
  },

  // Registered once (FirebaseMessageManager.Start) for the lifetime of the page — foreground
  // pushes call back into OnMessageReceivedFromJS for as long as this GameObject exists.
  FirebaseMessagingWebGL_OnMessage: function (gameObjectNamePtr) {
    var gameObjectName = UTF8ToString(gameObjectNamePtr);
    if (typeof window.__firebaseMessagingOnMessage !== "function") return;

    // Must match FirebaseMessageManager.FieldSeparator ('\x01') exactly.
    var SEP = String.fromCharCode(1);

    window.__firebaseMessagingOnMessage(function (title, body) {
      var payload = (title || "") + SEP + (body || "");
      SendMessage(gameObjectName, "OnMessageReceivedFromJS", payload);
    });
  },

});
