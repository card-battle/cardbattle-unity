using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

public class RaycastUtil
{
    /// <summary>
    ///     Tag every button/image/gameobject that should handle clicks, so clicks do not fall through onto 3D objects
    /// </summary>
    private const string TagButtonToBlock = "Button";


    public static bool PointerIsOverUIButton(Vector2 screenPos, GameObject go)
    {
        var hitObject = UIRaycast(ScreenPosToPointerData(screenPos));
        if (hitObject == null) return false;
        if (hitObject == go) return false;
        return hitObject.tag.Equals(TagButtonToBlock);
    }

    private static GameObject UIRaycast(PointerEventData pointerData)
    {
        var results = new List<RaycastResult>();
        EventSystem.current.RaycastAll(pointerData, results);
        return results.Count < 1 ? null : results[0].gameObject;
    }

    private static PointerEventData ScreenPosToPointerData(Vector2 screenPos)
    {
        return new PointerEventData(EventSystem.current) { position = screenPos };
    }

    /// <summary>
    ///     Cast a ray to test if the current pointer is over any UI object tagged for blocking in
    ///     EventSystem.current. This is a replacement for IsPointerOverGameObject(), which historically
    ///     did not work reliably on Android. Reads the pointer via the new Input System.
    /// </summary>
    public static bool IsPointerOverUIObject()
    {
        // Pointer.current unifies mouse/touch/pen; may be null if no such device is present.
        if (Pointer.current == null) return false;

        // Referencing this code for GraphicRaycaster https://gist.github.com/stramit/ead7ca1f432f3c0f181f
        // the ray cast appears to require only eventData.position.
        var eventDataCurrentPosition = new PointerEventData(EventSystem.current)
        {
            position = Pointer.current.position.ReadValue()
        };

        var results = new List<RaycastResult>();
        EventSystem.current.RaycastAll(eventDataCurrentPosition, results);
        return results.Any(result => result.gameObject.tag.Equals(TagButtonToBlock));
    }
}