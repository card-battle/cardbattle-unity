using UnityEngine;

/// <summary>Example hotfix job — one-shot fix on scene load, plus a periodic recheck every 5s.</summary>
public class BootStrapHotfixJob : HotfixJob
{
    public override float DelaySeconds => 1f;
    public override float RepeatIntervalSeconds => 5f;

    public override void Execute()
    {
        Debug.Log($"[Hotfix] BootStrap fix executed @ {Time.time:F1}s");
        // e.g.: GameObject.Find("SomeBrokenThing").GetComponent<Whatever>().value = fixedValue;
    }
}
