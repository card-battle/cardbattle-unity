using System.Reflection;
using UnityEngine;

/// <summary>
/// Example: reaching into an Assembly-CSharp type (TextHandler) that HotUpdate has no
/// compile-time reference to, and can't have one — Unity always compiles Assembly-CSharp
/// last, so no named asmdef (including HotUpdate) can reference it directly. This job
/// crosses that boundary the same way MainScript crosses into HotUpdateEntry.Main(): by
/// name, via reflection, instead of a normal C# reference.
/// </summary>
public class TextHotfixJob : HotfixJob
{
    public override void Execute()
    {
        var targetObject = GameObject.Find("Canvas/Text (TMP)");
        if (targetObject == null)
        {
            Debug.LogWarning("[Hotfix] TextHotfixJob: 'Canvas/Text (TMP)' not found in scene.");
            return;
        }

        // GetComponent(string) looks up the component by type name across every loaded
        // assembly - no compile-time reference to Assembly-CSharp required.
        Component handlerComponent = targetObject.GetComponent("TextHandler");
        if (handlerComponent == null)
        {
            Debug.LogWarning("[Hotfix] TextHotfixJob: no TextHandler component found.");
            return;
        }

        MethodInfo setTextMethod = handlerComponent.GetType().GetMethod("SetText");
        setTextMethod.Invoke(handlerComponent, new object[] { "Hotfixed text number 2!" });
    }
}
