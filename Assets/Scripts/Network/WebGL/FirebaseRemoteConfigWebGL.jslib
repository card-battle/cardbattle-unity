// Bridges FirebaseRemoteConfigManager.cs (the WebGL-only C# class, NOT the native SDK one) into
// the firebase-js-sdk instance initialized by the WebGL build's index.html template — see
// Assets/WebGLTemplates/xNFT/index.html for the actual firebase-js-sdk import/init code and the
// window.__firebaseRemoteConfig* functions this calls into. Same mergeInto/SendMessage pattern as
// this repo's other WebGL bridges (WebGLClientWebSocket.jslib, SolanaWalletAdapterWebGL.jslib).
mergeInto(LibraryManager.library, {

  FirebaseRemoteConfigWebGL_Init: function (gameObjectNamePtr) {
    var gameObjectName = UTF8ToString(gameObjectNamePtr);

    if (typeof window.__firebaseRemoteConfigInit !== "function") {
      SendMessage(gameObjectName, "OnFetchAndActivateFailedFromJS",
        "firebase-js-sdk bridge not found on window — check index.html's <script type=\"module\"> block loaded.");
      return;
    }

    window.__firebaseRemoteConfigInit(
      function () {
        SendMessage(gameObjectName, "OnFetchAndActivateSucceededFromJS", "");
      },
      function (errorMessage) {
        SendMessage(gameObjectName, "OnFetchAndActivateFailedFromJS", errorMessage || "unknown error");
      }
    );
  },

  FirebaseRemoteConfigWebGL_GetString: function (keyPtr) {
    var key = UTF8ToString(keyPtr);
    var value = (typeof window.__firebaseRemoteConfigGetString === "function")
      ? (window.__firebaseRemoteConfigGetString(key) || "")
      : "";

    var bufferSize = lengthBytesUTF8(value) + 1;
    var buffer = _malloc(bufferSize);
    stringToUTF8(value, buffer, bufferSize);
    return buffer;
  }

});
