using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Metadata;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.Tables;
using UnityEngine.ResourceManagement.AsyncOperations;
using AGame.Core;
using AGame.ContentPipeline;

/// <summary>
/// Thin wrapper around the Unity Localization package (LocalizationSettings) for runtime string
/// and asset lookups — the single place scripts should go for localized content by table/key
/// instead of touching LocalizationSettings directly. For content already wired to a serialized
/// field in the Inspector, prefer LocalizedString/LocalizedAsset&lt;T&gt; on the component itself;
/// this manager is for code paths that only have a table/key string to look up from. Waits out
/// LocalizationSettings.InitializationOperation (which loads the Locales/String Tables/Asset
/// Tables Addressable groups) before any lookup is considered safe.
/// </summary>
public class LanguageManager : SingletonMono<LanguageManager>
{
    /// <summary>Every String Table Collection callers can look up via LanguageManager.Localized — add new scenes' tables here (and to TableNames below) instead of scattering table-name string literals across UI scripts.</summary>
    public enum StringTableId
    {
        LoginScene,
        HomeScene,
        LobbyScene,
        GameScene,
        Common,
        Message,
    }

    private static readonly Dictionary<StringTableId, string> TableNames = new()
    {
        { StringTableId.LoginScene, "LoginScene_Strings" },
        { StringTableId.HomeScene, "HomeScene_Strings" },
        { StringTableId.LobbyScene, "LobbyScene_Strings" },
        { StringTableId.GameScene, "GameScene_Strings" },
        { StringTableId.Common, "Common_Strings" },
        { StringTableId.Message, "Message_Strings" },
    };

    /// <summary>Tables to force into memory at startup (see PreloadStartupTablesAsync) — LoginScene needs its own text ready immediately, Common/Message back shared UI copy and MessageManager's popup text (LoginSceneUI's error popups already depend on the latter), both of which can be needed as early as LoginScene's own connect/sign flow. HomeScene/LobbyScene/GameScene are NOT here — those preload at their own scene transition instead (see BaseScene.PreloadLanguageTablesAsync), since forcing them into memory this early would just delay the login screen for content nobody sees for minutes.</summary>
    [SerializeField] private List<StringTableId> _startupPreloadTables = new()
    {
        StringTableId.LoginScene,
        StringTableId.Common,
        StringTableId.Message,
    };

    /// <summary>PlayerPrefs key the last user-picked locale is saved under (see SetLocale) — read back on
    /// the next launch in InitializeAsync so the choice survives a restart. Defaults to English.</summary>
    private const string PrefLocaleCode = "LanguageManager.LocaleCode";
    private const string DefaultLocaleCode = "en";

    /// <summary>Safety cap when walking FallbackLocale metadata (see FallbackChain) — this project is one level deep (ja/ko/zh -> en, en terminal), so anything near this is malformed data, not a real chain.</summary>
    private const int MaxFallbackDepth = 8;

    public event Action<Locale> OnLocaleChanged;

    public bool IsInitialized { get; private set; }
    public Locale SelectedLocale => LocalizationSettings.SelectedLocale;
    public IReadOnlyList<Locale> AvailableLocales => LocalizationSettings.AvailableLocales.Locales;

    protected override void Awake()
    {
        base.Awake();

        InitializeAsync().Forget();
    }

    protected override void OnDestroy()
    {
        LocalizationSettings.SelectedLocaleChanged -= HandleLocaleChanged;
        LocalizationSettings.StringDatabase.TranslationNotFound -= HandleTranslationNotFound;

        base.OnDestroy();
    }

    /// <summary>
    /// Re-runs initialization if the Awake attempt didn't get there. Localization caches its
    /// InitializationOperation, so once it fails — which it does on any offline launch, since
    /// the Locales live in a Remote group and Awake reaches for them before there is any UI to
    /// report through — every later access returns that same failed handle and the whole session
    /// renders hardcoded fallbacks, even after the content has since downloaded. ResetState
    /// clears the cached handle so the next access builds a fresh one.
    ///
    /// Called by LoginScene once Stage.LoadAddressable has the content on disk and verified.
    /// No-op when initialization already succeeded, which is the normal path.
    /// </summary>
    public async UniTask EnsureInitializedAsync()
    {
        if (IsInitialized) return;

        GameLog.Log("[LanguageManager] Not initialized (startup attempt failed) — retrying now that content is present.");
        LocalizationSettings.Instance.ResetState();
        await RunInitializeAsync();
    }

    private async UniTaskVoid InitializeAsync() => await RunInitializeAsync();

    private async UniTask RunInitializeAsync()
    {
        // Localization's own InitializationOperation resolves Locale/String-Table content
        // straight through Addressables, bypassing AddressableManager entirely — so it must
        // wait for AddressableManager.InitializeAsync() first, which is what installs the
        // CDN-redirect InternalIdTransformFunc (see AddressableManager.TransformInternalId).
        // Without this, LanguageManager.Awake() (this method) can race ahead of whichever
        // scene first calls AddressableManager.Instance.InitializeAsync() (see BaseScene.
        // PreloadAssetsAsync) since both are independent Bootstrap-scene singletons with no
        // guaranteed Awake order — resolving Locale/String-Table locations against the raw
        // placeholder URL baked into the Addressables Profile instead of the real S3 host.
#if AGAME_ADDRESSABLES
        await AddressableManager.Instance.InitializeAsync();
#else
        // Defensive fallback for any build target where AGAME_ADDRESSABLES isn't defined —
        // Localization's InitializationOperation below still runs, just without the
        // CDN-redirect InternalIdTransformFunc AddressableManager would otherwise install.
        await UniTask.CompletedTask;
#endif

        try
        {
            await LocalizationSettings.InitializationOperation;
        }
        catch (Exception e)
        {
            // Swallowed rather than thrown: Awake fires this with .Forget(), so an escaping
            // exception would just vanish. Leaving IsInitialized false is the meaningful signal —
            // GetLocalizedString returns null, callers render their fallbacks, and
            // EnsureInitializedAsync can retry once the content is actually there.
            GameLog.LogError($"[LanguageManager] Initialization failed, using fallback strings: {e.Message}");
            return;
        }

        IsInitialized = true;

        // Guarded against double-subscription: EnsureInitializedAsync can run this a second time.
        LocalizationSettings.SelectedLocaleChanged -= HandleLocaleChanged;
        LocalizationSettings.SelectedLocaleChanged += HandleLocaleChanged;
        LocalizationSettings.StringDatabase.TranslationNotFound -= HandleTranslationNotFound;
        LocalizationSettings.StringDatabase.TranslationNotFound += HandleTranslationNotFound;

        // Restore the last locale the user picked (see SetLocale) now that AvailableLocales is
        // loaded — falls back to whatever LocalizationSettings already selected (its own Project
        // Locale default) if no saved code exists yet, or if the saved code isn't a shipped Locale.
        string savedCode = SaveManager.GetString(PrefLocaleCode, DefaultLocaleCode);
        var savedLocale = LocalizationSettings.AvailableLocales.GetLocale(savedCode);
        if (savedLocale != null && savedLocale != SelectedLocale)
            LocalizationSettings.SelectedLocale = savedLocale;

        GameLog.Log($"[LanguageManager] Initialized. Selected locale: {SelectedLocale?.Identifier.Code}");
    }

    /// <summary>Fires whenever a string lookup can't resolve — table missing from the build's Addressable groups, key not present in it, or no entry for the current locale. The one place to look to confirm a table did (or didn't) load.</summary>
    private void HandleTranslationNotFound(string key, long keyId, TableReference tableReference, StringTable table, Locale locale, string noTranslationFoundMessage)
    {
        GameLog.LogWarning($"[LanguageManager] Translation not found: table='{tableReference}' key='{key}' locale='{locale?.Identifier.Code}' tableLoaded={table != null}");
    }

    private void HandleLocaleChanged(Locale locale)
    {
        GameLog.Log($"[LanguageManager] Locale changed -> {locale?.Identifier.Code}");
        OnLocaleChanged?.Invoke(locale);
    }

    /// <summary>
    /// Only safe to call once IsInitialized is true — otherwise LocalizationSettings.SelectedLocale
    /// isn't resolved yet and the underlying StringDatabase call throws, so this returns null
    /// instead (callers fall back via GetLocalizedStringOrDefault/Localized).
    ///
    /// Never blocks. StringDatabase.GetLocalizedString is synchronous: for a table not already in
    /// memory it drives that table's load to completion on the main thread via
    /// AsyncOperationHandle.WaitForCompletion. The String Tables live in Remote Addressables
    /// groups (see the Localization-* groups' load path), so that block is a UnityWebRequest —
    /// and with no connectivity it's a DNS failure, freezing the app for the length of every
    /// failed lookup. Offline launches hung at Bootstrap for exactly this reason, one stall per
    /// call, because BaseScene's download-progress callback looks a string up on every tick.
    ///
    /// So the table's load state is checked first and only a Succeeded (already-resident) table
    /// takes the synchronous path. Anything else — still loading, or failed — returns null and
    /// the caller renders its literal fallback. GetTableAsync also *starts* the load when it
    /// hasn't begun, so this self-heals: the first lookup falls back, and once the table lands
    /// every later lookup returns the real string.
    /// </summary>
    public string GetLocalizedString(string table, string key, params object[] arguments)
    {
        if (!IsInitialized)
        {
            GameLog.LogWarning($"[LanguageManager] GetLocalizedString('{table}', '{key}') called before initialization.");
            return null;
        }

        // Nothing below may throw: every caller reaches this through Localized/
        // GetLocalizedStringOrDefault, whose whole contract is "give me this text or my own
        // fallback". The paths that matter most are the broken ones — the content-download
        // failure message is itself looked up here, from a table that is Remote and therefore
        // exactly the content that failed — so an exception escaping would take out the code
        // trying to report the problem. A miss returns null and the caller renders its literal.
        try
        {
            if (LocalizationSettings.StringDatabase.GetTableAsync(table).Status != AsyncOperationStatus.Succeeded)
                return null;

            // The check above only proves the CURRENT locale's table is resident — it says nothing
            // about the fallback chain, and a resident-but-empty table is exactly the case that
            // needs one. With m_UseFallback on (Localization Settings) and every non-English Locale
            // carrying FallbackLocale -> English, a miss here resolves through English instead, and
            // GetLocalizedString drives THAT table's load to completion via
            // AsyncOperationHandle.WaitForCompletion. The Localization groups are all Remote, so on
            // Android (any platform Addressables considers multi-threaded) WaitForCompletion
            // busy-spins the main thread — `while (!InvokeWaitForCompletion()) {}` — waiting on a
            // UnityWebRequest that needs that same main thread to progress, which deadlocks the app
            // outright, with no exception and nothing logged. (WebGL is the accidental survivor:
            // WaitForCompletion throws "does not support synchronous Addressable loading" there
            // instead of blocking, and the catch below turns that into a caller fallback.)
            // Reproduced 2026-09-22: opening QuickPlayScene in zh froze the APK every time, because
            // HomeScene.LoadQuickPlay preloads LobbyScene_Strings for the active locale immediately
            // beforehand — making the empty table resident, which is precisely what defeats the
            // first check. So require the fallback table to be resident too, or fall back literally.
            if (!IsFallbackChainResident(table)) return null;

            return LocalizationSettings.StringDatabase.GetLocalizedString(table, key, arguments: arguments);
        }
        catch (Exception e)
        {
            GameLog.LogWarning($"[LanguageManager] Lookup of '{table}'/'{key}' failed, using caller fallback: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Walks the active locale's fallback chain and returns false as soon as one of those locales'
    /// copies of table isn't already in memory — see GetLocalizedString for why reaching a
    /// not-yet-resident fallback table through the synchronous API deadlocks the app on Android.
    /// True when the database has fallback turned off, or the chain is empty (English, the terminal
    /// locale here): there's no second table the lookup could reach for in either case.
    /// </summary>
    private static bool IsFallbackChainResident(string table)
    {
        if (!LocalizationSettings.StringDatabase.UseFallback) return true;

        foreach (var locale in FallbackChain(LocalizationSettings.SelectedLocale))
        {
            if (LocalizationSettings.StringDatabase.GetTableAsync(table, locale).Status != AsyncOperationStatus.Succeeded)
                return false;
        }

        return true;
    }

    /// <summary>
    /// The locales after locale in its FallbackLocale metadata chain, nearest first, excluding
    /// locale itself — the same chain LocalizedDatabase walks when an entry is missing. Depth-capped
    /// rather than trusting FallbackLocale.Locale's own cycle rejection, since that only guards
    /// assignment through the property and this reads back deserialized asset data.
    /// </summary>
    private static IEnumerable<Locale> FallbackChain(Locale locale)
    {
        for (int depth = 0; depth < MaxFallbackDepth && locale != null; depth++)
        {
            var fallback = locale.Metadata.GetMetadata<FallbackLocale>()?.Locale;
            if (fallback == null) yield break;

            yield return fallback;
            locale = fallback;
        }
    }

    /// <summary>Same as GetLocalizedString, but returns fallback instead of an empty/null result — use where a UI element must never show blank text (translation missing, table not loaded yet, etc.). Assumes the caller already knows the singleton exists (check LanguageManager.HasInstance first if that's not guaranteed, or use the static Localized instead).</summary>
    public string GetLocalizedStringOrDefault(string table, string key, string fallback, params object[] arguments)
    {
        var value = GetLocalizedString(table, key, arguments);
        return string.IsNullOrEmpty(value) ? fallback : value;
    }

    /// <summary>Safe to call even if LanguageManager isn't in the scene yet (returns fallback) — the single place UI scripts should go for "give me this text, or a sane default" without each needing its own HasInstance guard or its own copy of a table-name string.</summary>
    public static string Localized(StringTableId table, string key, string fallback, params object[] arguments)
    {
        return HasInstance ? Instance.GetLocalizedStringOrDefault(TableNames[table], key, fallback, arguments) : fallback;
    }

    public async UniTask<string> GetLocalizedStringAsync(string table, string key, params object[] arguments)
    {
        await LocalizationSettings.InitializationOperation;

        var handle = LocalizationSettings.StringDatabase.GetLocalizedStringAsync(table, key, arguments: arguments);
        await handle;
        return handle.Result;
    }

    public async UniTask<T> GetLocalizedAssetAsync<T>(string table, string key) where T : UnityEngine.Object
    {
        await LocalizationSettings.InitializationOperation;

        var handle = LocalizationSettings.AssetDatabase.GetLocalizedAssetAsync<T>(table, key);
        await handle;
        return handle.Result;
    }

    /// <summary>
    /// Forces the given String Tables into memory now, ahead of any LocalizeStringEvent/
    /// GetLocalizedString call that would otherwise trigger their (lazy, on-demand) first load —
    /// call this before showing UI that depends on one of these tables looking correct on the
    /// very first frame. Resolves each table directly by name/GUID via TableReference, same path
    /// GetLocalizedStringAsync already uses — unlike the Localization Tables window's own
    /// "Preload" toggle, this does NOT depend on Addressables label discovery (Locale-&lt;code&gt;/
    /// Preload labels), so it works regardless of how the underlying Addressable group/labels
    /// are set up.
    /// </summary>
    public async UniTask PreloadTablesAsync(params string[] tables)
    {
        if (tables == null || tables.Length == 0) return;

        await LocalizationSettings.InitializationOperation;

        var tableReferences = new List<TableReference>(tables.Length);
        foreach (var table in tables) tableReferences.Add(table);

        var handle = LocalizationSettings.StringDatabase.PreloadTables(tableReferences);
        await handle;

        // Pull the fallback chain's copies of the same tables in as well. Any lookup that misses in
        // the active locale resolves through those instead — which today is *every* lookup, since
        // the ja/ko/zh tables ship empty — and the synchronous GetLocalizedString path cannot reach
        // a non-resident table without deadlocking the main thread on Android (see its own doc
        // comment). Preloading here is what lets IsFallbackChainResident's check pass in the normal
        // case, so non-English UI renders real English text rather than each caller's own literal.
        // Failure is non-fatal and deliberately doesn't fail the primary preload above: the guard
        // simply declines the synchronous path and callers render their literals, same as before.
        foreach (var locale in FallbackChain(LocalizationSettings.SelectedLocale))
        {
            try
            {
                await LocalizationSettings.StringDatabase.PreloadTables(tableReferences, locale);
            }
            catch (Exception e)
            {
                GameLog.LogWarning(
                    $"[LanguageManager] Failed to preload fallback ({locale.Identifier.Code}) copies of {string.Join(", ", tables)}, continuing: {e.Message}");
            }
        }

        GameLog.Log($"[LanguageManager] Preloaded tables: {string.Join(", ", tables)}");
    }

    /// <summary>Preloads _startupPreloadTables (Inspector-configured) — call this before switching to whichever scene needs its text ready on the first frame.</summary>
    public UniTask PreloadStartupTablesAsync() => PreloadTablesAsync(_startupPreloadTables.ToArray());

    /// <summary>Same as the string-array overload, resolved via TableNames instead of requiring callers to know raw table names.</summary>
    public UniTask PreloadTablesAsync(params StringTableId[] tables)
    {
        if (tables == null || tables.Length == 0) return UniTask.CompletedTask;

        var names = new string[tables.Length];
        for (int i = 0; i < tables.Length; i++) names[i] = TableNames[tables[i]];
        return PreloadTablesAsync(names);
    }

    /// <summary>Also saves locale.Identifier.Code to PlayerPrefs (see PrefLocaleCode) so the
    /// choice survives an app restart — InitializeAsync reads it back on the next launch.</summary>
    public void SetLocale(Locale locale)
    {
        if (locale == null)
        {
            GameLog.LogError("[LanguageManager] SetLocale: locale is null.");
            return;
        }

        LocalizationSettings.SelectedLocale = locale;

        SaveManager.SetString(PrefLocaleCode, locale.Identifier.Code);
    }

    public void SetLocale(string localeCode)
    {
        var locale = LocalizationSettings.AvailableLocales.GetLocale(localeCode);
        if (locale == null)
        {
            GameLog.LogError($"[LanguageManager] SetLocale: no locale found for code '{localeCode}'.");
            return;
        }

        SetLocale(locale);
    }
}
