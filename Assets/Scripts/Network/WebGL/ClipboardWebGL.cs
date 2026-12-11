#if UNITY_WEBGL
using System.Runtime.InteropServices;
using AGame.Core;

/// <summary>
/// WebGL-only bridge for copying text to the system clipboard. GUIUtility.systemCopyBuffer has no
/// implementation on WebGL at all — its setter silently no-ops instead of touching the real
/// browser clipboard, with no exception and no way for a caller to detect the failure, even though
/// the game's own "Copied to clipboard" toasts fire unconditionally regardless. This calls the
/// browser's real navigator.clipboard.writeText() via ClipboardWebGL.jslib instead. See
/// ClipboardHelper (Core/Utilities) for the cross-platform entry point call sites should use
/// instead of this class or GUIUtility.systemCopyBuffer directly.
/// </summary>
public static class ClipboardWebGL
{
    [DllImport("__Internal")] private static extern void ClipboardWebGL_Copy(string text);

    public static void CopyToClipboard(string text)
    {
#if !UNITY_EDITOR
        ClipboardWebGL_Copy(text);
#else
        GameLog.Log($"[ClipboardWebGL] (Editor stub) CopyToClipboard({text})");
#endif
    }
}
#endif
