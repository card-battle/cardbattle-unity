/// <summary>
/// Cross-platform "copy to system clipboard" entry point. On WebGL, routes through
/// ClipboardWebGL (Network/WebGL) since GUIUtility.systemCopyBuffer has no implementation on that
/// platform at all — see that class's doc comment. Every other platform keeps using
/// GUIUtility.systemCopyBuffer directly, unchanged.
/// </summary>
public static class ClipboardHelper
{
    public static void CopyToClipboard(string text)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        ClipboardWebGL.CopyToClipboard(text);
#else
        UnityEngine.GUIUtility.systemCopyBuffer = text;
#endif
    }
}
