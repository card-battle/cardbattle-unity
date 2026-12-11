#if UNITY_WEBGL
using System;
using System.Runtime.InteropServices;
using AGame.Core;
using AOT;
using Cysharp.Threading.Tasks;

/// <summary>
/// WebGL image-picker bridge — replaces NativeGallery.GetImageFromGallery's role in
/// PopupProfile.ChangeAvatarAsync (see that file's PickAvatarSourceTextureAsync). Browsers give
/// scripts no access to a picked file's local path the way a native gallery picker does (which is
/// what NativeGallery.LoadImageAtPath then reads from) — the file's bytes have to be read directly
/// via FileReader instead, so this hands back raw bytes rather than a path. Backed by
/// ImagePickerWebGL.jslib, which lazily creates one hidden &lt;input type="file"&gt; element reused
/// across calls (same as the browser's own file-picker UI would be, native <input> and all —
/// Cropping still goes through ImageCropper unchanged, since that package is pure Unity UI with no
/// native-mobile dependency and just needs a Texture2D handed to it).
/// </summary>
public static class ImagePickerWebGL
{
    [DllImport("__Internal")]
    private static extern void ImagePickerWebGL_Pick(Action<IntPtr, int> onPicked, Action onCancelled);

    // Only one <input> element is shared on the JS side, so only one pick can be in flight at a
    // time — a second call resolves the first as cancelled rather than leaving it to hang forever.
    private static UniTaskCompletionSource<byte[]> _pending;

    /// <summary>Opens the browser's file picker (image/* only) and resolves with the picked
    /// file's raw bytes, or null if the user cancelled. Must be called synchronously from a real
    /// user-gesture handler (a button's onClick) — browsers refuse to open the picker otherwise.</summary>
    public static UniTask<byte[]> PickImageAsync()
    {
#if UNITY_EDITOR
        GameLog.LogWarning("[ImagePickerWebGL] (Editor stub) PickImageAsync — the .jslib bridge only exists in a real browser build.");
        return UniTask.FromResult<byte[]>(null);
#else
        _pending?.TrySetResult(null);

        var tcs = new UniTaskCompletionSource<byte[]>();
        _pending = tcs;
        ImagePickerWebGL_Pick(OnPicked, OnCancelled);
        return tcs.Task;
#endif
    }

    [MonoPInvokeCallback(typeof(Action<IntPtr, int>))]
    private static void OnPicked(IntPtr dataPtr, int length)
    {
        var bytes = new byte[length];
        if (length > 0) Marshal.Copy(dataPtr, bytes, 0, length);

        var tcs = _pending;
        _pending = null;
        tcs?.TrySetResult(bytes);
    }

    [MonoPInvokeCallback(typeof(Action))]
    private static void OnCancelled()
    {
        var tcs = _pending;
        _pending = null;
        tcs?.TrySetResult(null);
    }
}
#endif
