using UnityEngine;

public class BoxColliderUtil : MonoBehaviour
{
    /**
     var overlap = OverlapArea(colliderA, colliderB);
     var overlapArea = overlap.x * overlap.y * overlap.z;
     */
    public static Vector3 OverlapArea(BoxCollider a, BoxCollider b)
    {
        // get the bounds of both colliders
        var boundsA = a.bounds;
        var boundsB = b.bounds;

        // first heck whether the two objects are even overlapping at all
        if (!boundsA.Intersects(boundsB)) return Vector3.zero;

        // now that we know they at least overlap somehow we can calculate

        // get the bounds of both colliders
        boundsA = a.bounds;
        boundsB = b.bounds;

        // get min and max point of both
        var minA = boundsA.min; //(basically the bottom-left-back corner point)
        var maxA = boundsA.max; //(basically the top-right-front corner point)

        var minB = boundsB.min;
        var maxB = boundsB.max;

        // we want the smaller of the max and the higher of the min points
        var lowerMax = Vector3.Min(maxA, maxB);
        var higherMin = Vector3.Max(minA, minB);

        // the delta between those is now your overlapping area
        return lowerMax - higherMin;
    }
}