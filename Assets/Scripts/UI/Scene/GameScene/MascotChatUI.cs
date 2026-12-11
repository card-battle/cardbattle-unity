using System;
using System.Collections.Generic;
using System.Threading;
using AGame.Core;
using AGame.ContentPipeline;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine;

/// <summary>
/// Drives the mascot chat bubble's message pool: parses the "mascot_messages" Remote Config
/// value ({ "en": { "trigger_key": [templates] }, "vi": { ... } }), resolves the active
/// language, and shows a random templated line through the sibling ChatBubbleText.
/// </summary>
public class MascotChatUI : MonoBehaviour
{
    private const string DefaultLanguage = "en";

    [SerializeField] private ChatBubbleText _chatBubbleText;
    [SerializeField] private string _remoteConfigKey = "mascot_messages";

    private Dictionary<string, Dictionary<string, List<string>>> _messagesByLanguage;

    /// <summary>Fired right after a message starts showing (i.e. ShowMessage found a non-empty pool) — GameSceneUI subscribes to start the mascot's Spine "talk" loop off it.</summary>
    public event Action OnMessageShown;

    /// <summary>Forwards _chatBubbleText.OnHidden — fired once the bubble actually hides (reveal finished, then auto-hide delay elapsed), so GameSceneUI knows when to stop "talk" and settle back into "idle wave" instead of guessing a fixed delay.</summary>
    public event Action OnMessageFinished;

    private static string CurrentLanguageCode =>
        GameManager.Instance.Language == AppLanguage.Vietnamese ? "vi" : DefaultLanguage;

    private void Awake()
    {
        if (_chatBubbleText == null) _chatBubbleText = GetComponent<ChatBubbleText>();
    }

    private void OnEnable()
    {
#if AGAME_FIREBASE_REMOTE_CONFIG || UNITY_WEBGL
        var remoteConfig = FirebaseRemoteConfigManager.Instance;
        if (remoteConfig.IsReady) ParseMessages();
        remoteConfig.OnFetchAndActivateSucceeded += ParseMessages;
#endif
        if (_chatBubbleText != null) _chatBubbleText.OnHidden += HandleHidden;
    }

    private void OnDisable()
    {
#if AGAME_FIREBASE_REMOTE_CONFIG || UNITY_WEBGL
        if (FirebaseRemoteConfigManager.HasInstance)
        {
            FirebaseRemoteConfigManager.Instance.OnFetchAndActivateSucceeded -= ParseMessages;
        }
#endif
        if (_chatBubbleText != null) _chatBubbleText.OnHidden -= HandleHidden;
    }

    private void HandleHidden() => OnMessageFinished?.Invoke();

#if AGAME_FIREBASE_REMOTE_CONFIG || UNITY_WEBGL
    private void ParseMessages()
    {
        var json = FirebaseRemoteConfigManager.Instance.GetString(_remoteConfigKey);
        if (string.IsNullOrEmpty(json)) return;

        try
        {
            _messagesByLanguage = JsonConvert.DeserializeObject<Dictionary<string, Dictionary<string, List<string>>>>(json);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[MascotChatUI] Failed to parse '{_remoteConfigKey}': {e}");
        }
    }
#endif

    /// <summary>
    /// Shows a random message for <paramref name="triggerKey"/> (e.g. "game_result"), with
    /// "[token]" placeholders replaced from <paramref name="placeholders"/> (e.g.
    /// { "player_name", "Alice" }). Falls back to the default language's pool when the active
    /// language has no (or an empty) entry for this trigger; no-ops if neither does. Returns
    /// whether a message was actually shown — false means OnMessageShown/OnMessageFinished never
    /// fire for this call, so callers awaiting WaitForMessageFinishedAsync off the back of this
    /// must check the return value first or they'll wait forever.
    /// </summary>
    public bool ShowMessage(string triggerKey, Dictionary<string, string> placeholders = null)
    {
        var pool = ResolvePool(triggerKey);
        if (pool == null || pool.Count == 0) return false;

        var message = pool[UnityEngine.Random.Range(0, pool.Count)];
        if (placeholders != null)
        {
            foreach (var kvp in placeholders)
            {
                // Values are runtime data — player display names among them — landing in a
                // rich-text bubble; neutralized so a username with tags renders as typed.
                // BreakRichTextTags, not EscapeRichText: the typed reveal would show a <noparse>
                // wrapper mid-type. The message template itself (remote config) keeps its tags.
                message = message.Replace($"[{kvp.Key}]", StringFormat.BreakRichTextTags(kvp.Value));
            }
        }

        _chatBubbleText.SetTextTyped(message);
        OnMessageShown?.Invoke();
        return true;
    }

    /// <summary>
    /// Resolves once OnMessageFinished next fires (the bubble just shown by ShowMessage actually
    /// hides) — lets a caller like BattleMainUI.PlayEliminationEffectAsync wait for the real
    /// on-screen duration of a line instead of guessing a fixed delay. Only meaningful right after
    /// a ShowMessage call that returned true; call it unconditionally otherwise and it'll wait for
    /// whatever the next mascot line (from anywhere) happens to finish, or forever if none comes.
    /// </summary>
    public async UniTask WaitForMessageFinishedAsync(CancellationToken cancellationToken = default)
    {
        var tcs = new UniTaskCompletionSource();
        void Handler() => tcs.TrySetResult();
        OnMessageFinished += Handler;
        try
        {
            await tcs.Task.AttachExternalCancellation(cancellationToken);
        }
        finally
        {
            OnMessageFinished -= Handler;
        }
    }

    private List<string> ResolvePool(string triggerKey)
    {
        if (_messagesByLanguage == null) return null;

        var language = CurrentLanguageCode;
        if (_messagesByLanguage.TryGetValue(language, out var languagePool)
            && languagePool.TryGetValue(triggerKey, out var pool)
            && pool.Count > 0)
        {
            return pool;
        }

        if (language != DefaultLanguage
            && _messagesByLanguage.TryGetValue(DefaultLanguage, out var defaultLanguagePool)
            && defaultLanguagePool.TryGetValue(triggerKey, out var defaultPool)
            && defaultPool.Count > 0)
        {
            return defaultPool;
        }

        return null;
    }
}
