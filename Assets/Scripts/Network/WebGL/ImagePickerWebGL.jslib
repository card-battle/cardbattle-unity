// Bridges ImagePickerWebGL.cs into a hidden <input type="file"> element — the browser's own
// native file-open dialog, same as NativeGallery's picker is on mobile. Same mergeInto/dynCall
// pattern as this repo's other WebGL bridges (WebGLClientWebSocket.jslib, FirebaseAnalyticsWebGL.jslib).
mergeInto(LibraryManager.library, {

  ImagePickerWebGL_Pick: function (onPicked, onCancelled) {
    if (!window.__unityImagePickerInput) {
      var el = document.createElement("input");
      el.type = "file";
      el.accept = "image/*";
      el.style.display = "none";
      document.body.appendChild(el);
      window.__unityImagePickerInput = el;
    }
    var input = window.__unityImagePickerInput;

    // Reset so picking the exact same file twice in a row still fires "change" the second time
    // (browsers don't fire change if the file list wouldn't otherwise differ).
    input.value = "";

    function cleanup() {
      input.removeEventListener("change", onChange);
      input.removeEventListener("cancel", onCancel);
    }

    function onChange() {
      cleanup();
      var file = input.files && input.files[0];
      if (!file) {
        {{{ makeDynCall('v', 'onCancelled') }}}();
        return;
      }

      var reader = new FileReader();
      reader.onload = function () {
        var bytes = new Uint8Array(reader.result);
        var ptr = _malloc(bytes.length || 1);
        if (bytes.length > 0) HEAPU8.set(bytes, ptr);
        {{{ makeDynCall('vii', 'onPicked') }}}(ptr, bytes.length);
        _free(ptr);
      };
      reader.onerror = function () {
        console.error("[ImagePickerWebGL] FileReader failed:", reader.error);
        {{{ makeDynCall('v', 'onCancelled') }}}();
      };
      reader.readAsArrayBuffer(file);
    }

    // The "cancel" event on <input type="file"> is a fairly recent addition to evergreen browsers
    // (no dialog was cancelled == no "change" ever fires, so without this a cancelled pick would
    // otherwise hang PickImageAsync's UniTask forever instead of resolving null).
    function onCancel() {
      cleanup();
      {{{ makeDynCall('v', 'onCancelled') }}}();
    }

    input.addEventListener("change", onChange);
    input.addEventListener("cancel", onCancel);

    // Must run synchronously inside the click handler that led here — browsers only honor
    // input.click() as a real "user gesture" open request when it's not deferred via
    // await/setTimeout/promise continuations on the JS side.
    input.click();
  },

});
