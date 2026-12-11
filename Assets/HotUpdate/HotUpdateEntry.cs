using System.Collections.Generic;
using UnityEngine;

public class HotUpdateData
{
    public int Value;
}

public static class HotUpdateEntry
{
    public static void Main()
    {
        var list = new List<HotUpdateData>(); // List<T> is defined in mscorlib (AOT); HotUpdateData is hot-update-side
        list.Add(new HotUpdateData { Value = 1 });
        Debug.Log($"[HotUpdate] loaded (v2), list count={list.Count}");

        var runner = new GameObject("HotfixRunner");
        runner.AddComponent<HotfixRunner>();
    }
}
