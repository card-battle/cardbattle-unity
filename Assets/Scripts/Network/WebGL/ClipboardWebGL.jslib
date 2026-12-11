// Bridges ClipboardWebGL.cs into the browser's real navigator.clipboard.writeText() — Unity's own
// GUIUtility.systemCopyBuffer has no WebGL implementation at all (confirmed empty when grepping
// the compiled player output for "clipboard"), so its setter silently no-ops on this platform
// instead of touching the OS clipboard. Same mergeInto pattern as this repo's other WebGL bridges
// (FirebaseAnalyticsWebGL.jslib, ImagePickerWebGL.jslib).
//
// One-way call (C# -> JS, no callback) — writeText() is a Promise, but there's nothing meaningful
// for a fire-and-forget "copy this" call to await synchronously from C#, so a failure (e.g. no
// clipboard permission, insecure context) is only logged to the browser console here, not
// surfaced back to the caller.
mergeInto(LibraryManager.library, {

  ClipboardWebGL_Copy: function (textPtr) {
    var text = UTF8ToString(textPtr);
    if (!navigator.clipboard || !navigator.clipboard.writeText) {
      console.error("[ClipboardWebGL] navigator.clipboard.writeText is unavailable (requires a secure/HTTPS context).");
      return;
    }
    navigator.clipboard.writeText(text).catch(function (err) {
      console.error("[ClipboardWebGL] writeText failed: " + err);
    });
  },

});
