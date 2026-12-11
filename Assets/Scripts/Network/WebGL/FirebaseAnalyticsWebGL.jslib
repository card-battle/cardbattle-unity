// Bridges FirebaseAnalyticsManager.cs (the WebGL-only C# class, NOT the native SDK one) into the
// firebase-js-sdk Analytics instance initialized by the WebGL build's index.html template — see
// Assets/WebGLTemplates/xNFT/index.html for the actual firebase-js-sdk import/init code and the
// window.__firebaseAnalytics* functions this calls into. Same mergeInto/SendMessage pattern as
// this repo's other WebGL bridges (FirebaseRemoteConfigWebGL.jslib, WebGLClientWebSocket.jslib).
//
// One-way calls only (C# -> JS, no callback) — unlike Remote Config's fetchAndActivate or
// Messaging's getToken, none of these can fail in a way the caller needs to react to (Analytics
// buffers/sends fire-and-forget internally), so there's nothing to SendMessage back.
mergeInto(LibraryManager.library, {

  FirebaseAnalyticsWebGL_SetCollectionEnabled: function (enabled) {
    if (typeof window.__firebaseAnalyticsSetCollectionEnabled === "function") {
      window.__firebaseAnalyticsSetCollectionEnabled(!!enabled);
    }
  },

  FirebaseAnalyticsWebGL_SetUserId: function (userIdPtr) {
    if (typeof window.__firebaseAnalyticsSetUserId === "function") {
      window.__firebaseAnalyticsSetUserId(UTF8ToString(userIdPtr));
    }
  },

  FirebaseAnalyticsWebGL_SetUserProperty: function (namePtr, valuePtr) {
    if (typeof window.__firebaseAnalyticsSetUserProperty === "function") {
      window.__firebaseAnalyticsSetUserProperty(UTF8ToString(namePtr), UTF8ToString(valuePtr));
    }
  },

  FirebaseAnalyticsWebGL_LogEvent: function (eventNamePtr, paramNamePtr, paramValuePtr) {
    if (typeof window.__firebaseAnalyticsLogEvent !== "function") return;
    var paramName = paramNamePtr ? UTF8ToString(paramNamePtr) : "";
    var paramValue = paramValuePtr ? UTF8ToString(paramValuePtr) : "";
    window.__firebaseAnalyticsLogEvent(UTF8ToString(eventNamePtr), paramName, paramValue);
  },

});
