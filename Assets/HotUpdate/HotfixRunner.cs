using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

public class HotfixRunner : MonoBehaviour
{
    // Explicit scene -> jobs mapping. Add one entry per scene that needs a hotfix,
    // listing every job that should run when that scene loads.
    private static readonly Dictionary<string, HotfixJob[]> JobsByScene = new Dictionary<string, HotfixJob[]>
    {
        ["BootStrap"] = new HotfixJob[] { new BootStrapHotfixJob(), new TextHotfixJob() },
    };

    private readonly List<Coroutine> _activeJobs = new List<Coroutine>();

    private void Awake()
    {
        DontDestroyOnLoad(gameObject);
        SceneManager.sceneLoaded += OnSceneLoaded;

        // Catch the scene that's already active when this runner starts, since
        // sceneLoaded only fires for scenes loaded *after* the subscription.
        ApplyHotfixFor(SceneManager.GetActiveScene().name);
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        ApplyHotfixFor(scene.name);
    }

    private void ApplyHotfixFor(string sceneName)
    {
        // Leaving the previous scene cancels whatever jobs it had pending/running —
        // including ones still waiting out their DelaySeconds — so nothing from a
        // scene that's no longer active fires late.
        StopAllJobs();

        if (!JobsByScene.TryGetValue(sceneName, out var jobs)) return;

        foreach (var job in jobs)
            _activeJobs.Add(StartCoroutine(RunJob(job)));
    }

    private IEnumerator RunJob(HotfixJob job)
    {
        if (job.DelaySeconds > 0f)
            yield return new WaitForSeconds(job.DelaySeconds);

        job.Execute();

        if (job.RepeatIntervalSeconds <= 0f) yield break;

        var wait = new WaitForSeconds(job.RepeatIntervalSeconds);
        while (true)
        {
            yield return wait;
            job.Execute();
        }
    }

    private void StopAllJobs()
    {
        foreach (var job in _activeJobs) StopCoroutine(job);
        _activeJobs.Clear();
    }
}
