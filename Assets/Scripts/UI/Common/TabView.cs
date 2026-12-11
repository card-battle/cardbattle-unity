using System;
using System.Collections.Generic;
using UnityEngine;
using AGame.Core;

/// <summary>
/// Owns a set of (TabButton, content GameObject) pairs and switches between them — exactly
/// one tab's button shows "on" and exactly one content GameObject is active at a time.
/// Content is just SetActive'd, not instantiated/pooled, so each tab's content should already
/// exist as a sibling GameObject in the hierarchy (e.g. one panel per tab).
/// </summary>
public class TabView : MonoBehaviour
{
    [Serializable]
    private class Tab
    {
        public TabButton Button;
        public GameObject Content;
    }

    [SerializeField] private List<Tab> _tabs;
    [SerializeField] private int _defaultIndex;

    // When on, whichever tab becomes selected is moved to the end of its parent's
    // sibling list (e.g. so an overlapping-tab visual style always renders the active
    // tab above its neighbors) — off by default since most tab bars don't overlap and
    // don't want their button order reshuffled on every click.
    [SerializeField] private bool _moveSibling;

    /// <summary>Fires after a tab switch completes, with the newly selected index.</summary>
    public event Action<int> OnTabChanged;

    public int CurrentIndex { get; private set; } = -1;

    private void Awake()
    {
        for (int i = 0; i < _tabs.Count; i++)
        {
            var index = i; // captured per-iteration — a for loop reuses one `i`, so this local copy is what the closure actually needs to bind to
            if (_tabs[i].Button != null) _tabs[i].Button.Setup(_ => SelectTab(index));
        }
    }

    private void OnEnable()
    {
        // if (_tabs == null || _tabs.Count == 0) return;
        // SelectTab(Mathf.Clamp(_defaultIndex, 0, _tabs.Count - 1));
    }

    public void SelectTab(int index)
    {
        if (_tabs == null || index < 0 || index >= _tabs.Count)
        {
            GameLog.LogWarning($"[TabView] SelectTab({index}) out of range (0..{(_tabs?.Count ?? 0) - 1}).");
            return;
        }

        if (index == CurrentIndex) return;

        for (int i = 0; i < _tabs.Count; i++)
        {
            var isSelected = i == index;
            var tab = _tabs[i];
            if (tab.Button != null) tab.Button.SetOn(isSelected);
            if (tab.Content != null) tab.Content.SetActive(isSelected);
        }

        if (_moveSibling && _tabs[index].Button != null)
            _tabs[index].Button.transform.SetAsLastSibling();

        CurrentIndex = index;
        OnTabChanged?.Invoke(index);
    }
}
