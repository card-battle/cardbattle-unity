using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.AddressableAssets;

/// <summary>
/// Makes the Addressables *local* content build a repo artifact instead of a machine-local one, so
/// any PC can build the player without first building content, and any PC can rebuild content from
/// the current assets and hand it to everyone else.
///
/// The problem it solves: a player build packs whatever sits in <c>Addressables.BuildPath</c>
/// (<c>Library/com.unity.addressables/aa/&lt;Platform&gt;</c>) straight into StreamingAssets — see
/// Addressables' own <c>AddressablesPlayerBuildProcessor.PrepareForPlayerbuild</c>, where the
/// StreamingAssets and link.xml copies run whether or not content was rebuilt. That folder is under
/// <c>Library/</c>, which is gitignored and machine-local, so a fresh clone has nothing to pack and
/// ships a player with no local bundles. The path is hardcoded in the Addressables package, so it
/// can't simply be pointed at a tracked folder: the content has to physically be there at build time.
///
/// So this mirrors it:
/// <list type="bullet">
/// <item>every successful content build is staged into <c>AddressablesContent/&lt;Platform&gt;/aa/</c>
/// (repo root, tracked; the 7 MB of .bundle files ride Git LFS via .gitattributes' <c>*.bundle</c>),</item>
/// <item>every player build restores that back into <c>Library/</c> first, via a
/// <see cref="BuildPlayerProcessor"/> ordered ahead of Addressables' own (callbackOrder 0 vs 1).</item>
/// </list>
///
/// Staging is automatic: it hooks <c>BuildScript.buildCompleted</c>, so content built any way —
/// this menu, or Window &gt; Asset Management &gt; Addressables &gt; Groups &gt; Build &gt; New Build —
/// lands in the repo. Commit <c>AddressablesContent/&lt;Platform&gt;</c> and the next person's player
/// build picks it up with no content build of their own.
///
/// What this does NOT cover: the *remote* half. Most groups (Common, HomeScene, LobbyScene,
/// GameScene, Audio, all Localization-*) load from the CDN, and a content build writes those to
/// <c>ServerData/&lt;BuildTarget&gt;/</c>, which still has to be uploaded — a rebuild that isn't
/// uploaded leaves the app pulling a catalog that doesn't match its bundles. The post-build prompt
/// and <see cref="CopyRemoteUploadCommand"/> hand over the exact sync command for that.
///
/// Because AddressableAssetSettings is set to "Do Not Build With Player", no player build ever
/// rebuilds content as a side effect, so the content in the repo is exactly what ships.
/// <see cref="BuildContent"/> is a plain static void and can be driven from CI with
/// <c>-executeMethod AddressablesContentSharing.BuildContent</c>.
/// </summary>
public static class AddressablesContentSharing
{
    private const string StagedRootName = "AddressablesContent";
    private const string PayloadFolderName = "aa";
    private const string ManifestFileName = "content-manifest.json";
    private const string ContentStateFileName = "addressables_content_state.bin";

    /// <summary>Written by every content build; its presence is what "content exists here" means.</summary>
    private const string ContentSentinelFileName = "settings.json";

    private const string MenuRoot = "AGameTools/Addressables/";

    /// <summary>
    /// Identity of one content build, written next to the staged payload and again into Library as a
    /// marker. Equal ids mean the working copy already is the staged content, so a player build can
    /// skip the restore; unequal (or missing) ids fall back to comparing timestamps.
    /// </summary>
    [Serializable]
    public class ContentManifest
    {
        public string id;
        public string platform;
        public string stagedAtUtc;
        public long stagedAtUtcTicks;
        public string unityVersion;
        public string bundleVersion;
        public string gitCommit;
        public string catalogHash;
        public string remoteContentUrl;
    }

    private static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);

    /// <summary>Where a content build writes, and where a player build reads. Machine-local.</summary>
    private static string LibraryContentPath => Path.GetFullPath(Path.Combine(ProjectRoot, Addressables.BuildPath));

    /// <summary>"Android", "WebGL", "iOS"... — Addressables' own platform sub-folder name.</summary>
    private static string PlatformName => new DirectoryInfo(LibraryContentPath).Name;

    private static string StagedPlatformPath => Path.Combine(ProjectRoot, StagedRootName, PlatformName);
    private static string StagedPayloadPath => Path.Combine(StagedPlatformPath, PayloadFolderName);
    private static string StagedManifestPath => Path.Combine(StagedPlatformPath, ManifestFileName);

    // Kept out of the payload folder: everything under LibraryContentPath is copied verbatim into
    // the player's StreamingAssets, and the marker has no business shipping.
    private static string MarkerPath =>
        Path.Combine(ProjectRoot, "Library", "com.unity.addressables", $"content-sync-{PlatformName}.json");

    // ---------------- Menu ----------------

    [MenuItem(MenuRoot + "Build Content (active target)", priority = 0)]
    public static void BuildContent()
    {
        var settings = AddressableAssetSettingsDefaultObject.Settings;
        if (settings == null)
        {
            Debug.LogError("[AddressablesContent] No AddressableAssetSettings found.");
            return;
        }

        ClearDynamicFontAssets();

        // Staging runs off BuildScript.buildCompleted, so it covers this and the Groups window alike.
        AddressableAssetSettings.BuildPlayerContent(out AddressablesPlayerBuildResult result);
        if (!string.IsNullOrEmpty(result.Error))
            return;

        string remoteSource = RemoteBuildPath();
        string remoteTarget = RemoteContentUrl();
        Debug.Log($"[AddressablesContent] Built and staged into {StagedRootName}/{PlatformName}. " +
                  $"Commit that folder, and upload {remoteSource} to {remoteTarget}.");

        if (Application.isBatchMode)
            return;

        bool copy = EditorUtility.DisplayDialog(
            "Addressables content built",
            $"Local content staged into {StagedRootName}/{PlatformName}/ — commit it so other machines " +
            $"can build the player without rebuilding content.\n\n" +
            $"Remote content still has to be uploaded, or the app will load a catalog that doesn't " +
            $"match these bundles:\n\n{remoteSource}\n  ->  {remoteTarget}",
            "Copy upload command", "OK");
        if (copy)
            CopyRemoteUploadCommand();
    }

    /// <summary>
    /// TMP's own <c>TMP_PreBuildProcessor</c> empties Dynamic font assets flagged "Clear Dynamic Data
    /// On Build", but it's a player-build hook, so a content build would bake every glyph the Editor
    /// has rasterized into the Fonts bundle (full atlas pages, a few MB each font). Same rule here,
    /// run before the content build. The Groups window's New Build bypasses this — use this menu.
    /// </summary>
    private static void ClearDynamicFontAssets()
    {
        foreach (string guid in AssetDatabase.FindAssets("t:TMP_FontAsset"))
        {
            var fontAsset = AssetDatabase.LoadAssetAtPath<TMPro.TMP_FontAsset>(AssetDatabase.GUIDToAssetPath(guid));
            if (fontAsset == null || fontAsset.atlasTexture == null || fontAsset.atlasTexture.width == 0)
                continue;
            if (fontAsset.atlasPopulationMode != TMPro.AtlasPopulationMode.Dynamic &&
                fontAsset.atlasPopulationMode != TMPro.AtlasPopulationMode.DynamicOS)
                continue;
            // The per-asset flag is internal; the global TMP Settings value is only the default for new assets.
            if (!new SerializedObject(fontAsset).FindProperty("m_ClearDynamicDataOnBuild").boolValue)
                continue;

            fontAsset.ClearFontAssetData(setAtlasSizeToZero: true);
            Debug.Log($"[AddressablesContent] Cleared dynamic font data: {fontAsset.name}");
        }
        AssetDatabase.SaveAssets();
    }

    [MenuItem(MenuRoot + "Stage Built Content Into Repo", priority = 20)]
    public static void StageMenu()
    {
        if (Stage(true))
            Debug.Log($"[AddressablesContent] Staged {PlatformName} content into {StagedRootName}/.");
    }

    [MenuItem(MenuRoot + "Restore Content From Repo", priority = 21)]
    public static void RestoreMenu()
    {
        if (Restore(true, includeContentState: true))
            Debug.Log($"[AddressablesContent] Restored {PlatformName} content from {StagedRootName}/.");
    }

    [MenuItem(MenuRoot + "Show Content Status", priority = 40)]
    public static void ShowStatus()
    {
        Debug.Log(BuildStatusReport());
    }

    [MenuItem(MenuRoot + "Copy Remote Upload Command", priority = 41)]
    public static void CopyRemoteUploadCommand()
    {
        string command = RemoteUploadCommand();
        EditorGUIUtility.systemCopyBuffer = command;
        Debug.Log($"[AddressablesContent] Copied to clipboard:\n{command}");
    }

    // ---------------- Auto-stage on every content build ----------------

    [InitializeOnLoadMethod]
    private static void HookContentBuild()
    {
        BuildScript.buildCompleted -= OnContentBuildCompleted;
        BuildScript.buildCompleted += OnContentBuildCompleted;
    }

    private static void OnContentBuildCompleted(AddressableAssetBuildResult result)
    {
        // Fires for play-mode builds too (AddressablesPlayModeBuildResult) — those produce nothing
        // shareable. Also skip a content build happening inside a player build: the settings say
        // "Do Not Build With Player", so that only happens if someone overrides it deliberately.
        if (!(result is AddressablesPlayerBuildResult) || BuildPipeline.isBuildingPlayer)
            return;
        if (!string.IsNullOrEmpty(result.Error))
            return;

        Stage(false);
    }

    // ---------------- Stage / restore ----------------

    /// <summary>Copies the freshly built content out of Library and into the tracked repo folder.</summary>
    public static bool Stage(bool interactive)
    {
        string source = LibraryContentPath;
        if (!HasContent(source))
        {
            Report(interactive, "Nothing to stage",
                $"No built Addressables content at {Relative(source)}.\n\n" +
                $"Run {MenuRoot}Build Content first.");
            return false;
        }

        // Addressables' own catalog hash already says whether this build's output actually
        // changed. Skipping a no-op restage when it hasn't avoids rewriting ~7 MB of LFS content
        // and bumping the manifest's GUID (and therefore every field a diff would show) for
        // bytes that are already staged — that was a constant source of LFS churn/conflicts on a
        // build that ran again without touching any addressable asset.
        string localCatalogHash = ReadCatalogHash(source);
        var existingStaged = ReadManifest(StagedManifestPath);
        if (existingStaged != null && !string.IsNullOrEmpty(localCatalogHash) &&
            localCatalogHash == existingStaged.catalogHash && HasContent(StagedPayloadPath))
        {
            Debug.Log($"[AddressablesContent] {PlatformName} content unchanged (catalog " +
                      $"{Short(localCatalogHash)}) — already staged, nothing to do.");
            return true;
        }

        try
        {
            Directory.CreateDirectory(StagedPlatformPath);
            ReplaceDirectory(source, StagedPayloadPath);

            // Travels with the payload so "Update a Previous Build" works on any machine, not just
            // the one that made the previous build (it's gitignored in its Assets/ home).
            string contentState = ContentStatePath();
            if (!string.IsNullOrEmpty(contentState) && File.Exists(contentState))
                File.Copy(contentState, Path.Combine(StagedPlatformPath, ContentStateFileName), true);

            var manifest = CreateManifest();
            WriteManifest(StagedManifestPath, manifest);
            WriteManifest(MarkerPath, manifest);
            return true;
        }
        catch (Exception e)
        {
            Debug.LogError($"[AddressablesContent] Staging failed: {e}");
            Report(interactive, "Staging failed", e.Message);
            return false;
        }
    }

    /// <summary>Copies the repo's content back into Library so a player build can pack it.</summary>
    public static bool Restore(bool interactive, bool includeContentState)
    {
        var manifest = ReadManifest(StagedManifestPath);
        if (manifest == null || !HasContent(StagedPayloadPath))
        {
            Report(interactive, "Nothing to restore",
                $"No staged content at {Relative(StagedPayloadPath)}.\n\n" +
                $"Someone has to run {MenuRoot}Build Content for {PlatformName} and commit " +
                $"{StagedRootName}/{PlatformName}/.");
            return false;
        }

        string problem = DescribeStagedContentProblem();
        if (problem != null)
        {
            Report(interactive, "Staged content unusable", problem);
            return false;
        }

        try
        {
            ReplaceDirectory(StagedPayloadPath, LibraryContentPath);

            string stagedState = Path.Combine(StagedPlatformPath, ContentStateFileName);
            string contentState = ContentStatePath();
            if (includeContentState && File.Exists(stagedState) && !string.IsNullOrEmpty(contentState))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(contentState));
                File.Copy(stagedState, contentState, true);
                string assetPath = ToAssetPath(contentState);
                if (assetPath != null)
                    AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
            }

            WriteManifest(MarkerPath, manifest);
            return true;
        }
        catch (Exception e)
        {
            Debug.LogError($"[AddressablesContent] Restore failed: {e}");
            Report(interactive, "Restore failed", e.Message);
            return false;
        }
    }

    /// <summary>
    /// Run before every player build (see <see cref="AddressablesContentRestoreProcessor"/>). Puts the
    /// repo's content in place when this machine has none or has older content, and refuses the build
    /// outright when there is no content anywhere — that combination silently produces a player that
    /// can't load its own login scene.
    /// </summary>
    internal static void EnsureContentForPlayerBuild()
    {
        var settings = AddressableAssetSettingsDefaultObject.Settings;
        if (settings == null)
            return;

        // If this build is going to rebuild content itself, it owns the folder; staying out of the
        // way keeps the override meaningful.
        if (settings.BuildAddressablesWithPlayerBuild != AddressableAssetSettings.PlayerBuildOption.DoNotBuildWithPlayer)
            return;

        bool hasLocal = HasContent(LibraryContentPath);
        var staged = ReadManifest(StagedManifestPath);
        bool hasStaged = staged != null && HasContent(StagedPayloadPath);

        if (!hasLocal && !hasStaged)
        {
            throw new BuildFailedException(
                $"No Addressables content for {PlatformName}. The player would ship without its local " +
                $"bundles and fail at boot.\n" +
                $"Either pull a commit that has {StagedRootName}/{PlatformName}/, or build it here with " +
                $"{MenuRoot}Build Content (and upload the remote half to {RemoteContentUrl()}).");
        }

        if (!hasStaged)
        {
            Debug.LogWarning(
                $"[AddressablesContent] Building with local content only — {StagedRootName}/{PlatformName}/ " +
                $"is missing, so no other machine can reproduce this build. Run {MenuRoot}Stage Built " +
                $"Content Into Repo and commit it.");
            return;
        }

        if (!hasLocal)
        {
            RestoreForPlayerBuildOrFail(staged, "Restored");
            return;
        }

        var marker = ReadManifest(MarkerPath);
        if (marker != null && marker.id == staged.id)
            return; // already the staged build

        // No marker, or a different one: byte-identical local/staged content (no addressable asset
        // actually changed since this was staged) needs neither a warning nor a restore.
        var localCatalogHash = ReadCatalogHash(LibraryContentPath);
        if (!string.IsNullOrEmpty(localCatalogHash) && localCatalogHash == staged.catalogHash)
            return; // same content, just never got a matching marker — nothing to restore

        // They genuinely differ: prefer whichever content is newer. Local-newer means a content
        // build that was never staged, and silently overwriting it would throw away work.
        // "Newer" has to be decided from two mtimes captured by the *same* clock, though — the
        // manifest's own stagedAtUtc was written by whichever machine last staged (its clock, its
        // notion of "now"), so comparing this machine's local build time against that value pits
        // one machine's clock against another's, and a git checkout doesn't even preserve mtimes
        // to make that comparison meaningful. Comparing this machine's local build time against
        // this machine's own on-disk copy of the staged manifest instead keeps both sides of the
        // comparison on one clock: a `git pull` that lands new staged content re-touches that
        // file's mtime to "now" on this machine, so it reads newer than an earlier local build,
        // and a local build made after that pull reads newer than the manifest it followed.
        var localBuiltUtc = File.GetLastWriteTimeUtc(Path.Combine(LibraryContentPath, ContentSentinelFileName));
        var stagedFileUtc = File.GetLastWriteTimeUtc(StagedManifestPath);
        if (localBuiltUtc > stagedFileUtc)
        {
            Debug.LogWarning(
                $"[AddressablesContent] Local {PlatformName} content is newer than the staged copy and is " +
                $"being used for this build. If it's meant to ship, run {MenuRoot}Stage Built Content Into " +
                $"Repo, commit it, and upload {Relative(RemoteBuildPath())}.");
            return;
        }

        RestoreForPlayerBuildOrFail(staged, "Refreshed");
    }

    // A failed restore must stop the build: Addressables' own processor (callbackOrder 1) packs
    // whatever is in Library/ next, and a half-copied folder builds a player that cannot boot.
    private static void RestoreForPlayerBuildOrFail(ContentManifest staged, string verb)
    {
        // The actionable reason goes into the exception itself: batch-mode logs are often
        // filtered to errors, and Report() only warns.
        string problem = DescribeStagedContentProblem();
        if (problem != null)
            throw new BuildFailedException($"Cannot restore {PlatformName} Addressables content: {problem}");

        if (!Restore(false, includeContentState: false))
        {
            throw new BuildFailedException(
                $"Could not restore {PlatformName} Addressables content from {StagedRootName}/{PlatformName}/ " +
                "— see the [AddressablesContent] error above. Fix it (or rebuild content here) and build again.");
        }

        Debug.Log($"[AddressablesContent] {verb} {PlatformName} content from {StagedRootName}/ " +
                  $"(built {staged.stagedAtUtc} from {Short(staged.gitCommit)}).");
    }

    /// <summary>
    /// Why the staged payload cannot be shipped, or null when it can. The one real-world case is a
    /// clone without <c>git lfs pull</c>: every .bundle is then a 130-byte LFS pointer, which copies
    /// and packs without complaint and only fails when the player tries to load it.
    /// </summary>
    private static string DescribeStagedContentProblem()
    {
        var pointers = Directory.EnumerateFiles(StagedPayloadPath, "*.bundle", SearchOption.AllDirectories)
            .Where(IsLfsPointer)
            .Select(Relative)
            .ToList();
        if (pointers.Count == 0)
            return null;

        return $"{pointers.Count} staged bundle(s) are Git LFS pointers, not content (e.g. {pointers[0]}). " +
               "Run `git lfs pull` in this repo and build again.";
    }

    private static bool IsLfsPointer(string path)
    {
        const string signature = "version https://git-lfs.github.com/spec/";
        try
        {
            var info = new FileInfo(path);
            if (info.Length > 512) return false;
            using var stream = info.OpenRead();
            var head = new byte[signature.Length];
            int read = 0;
            while (read < head.Length)
            {
                int chunk = stream.Read(head, read, head.Length - read);
                if (chunk <= 0) break;
                read += chunk;
            }
            return read == head.Length && Encoding.ASCII.GetString(head) == signature;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ---------------- Reporting ----------------

    private static string BuildStatusReport()
    {
        var staged = ReadManifest(StagedManifestPath);
        var marker = ReadManifest(MarkerPath);
        bool hasLocal = HasContent(LibraryContentPath);

        string state;
        if (!hasLocal && staged == null) state = "MISSING — player builds will be refused";
        else if (staged == null) state = "local only — not shared, commit it by staging";
        else if (!hasLocal) state = "staged only — will be restored on the next player build";
        else if (marker != null && marker.id == staged.id) state = "in sync";
        else state = "local and staged differ — newest wins on the next player build";

        string stagedSummary = staged == null
            ? "(none)"
            : $"(built {staged.stagedAtUtc}, {Short(staged.gitCommit)}, v{staged.bundleVersion}, " +
              $"catalog {Short(staged.catalogHash)})";

        return $"[AddressablesContent] {PlatformName}: {state}\n" +
               $"  local   : {Relative(LibraryContentPath)} {(hasLocal ? "(present)" : "(none)")}\n" +
               $"  staged  : {Relative(StagedPayloadPath)} {stagedSummary}\n" +
               $"  remote  : {Relative(RemoteBuildPath())}  ->  {RemoteContentUrl()}\n" +
               $"  upload  : {RemoteUploadCommand()}";
    }

    private static string RemoteUploadCommand()
    {
        string source = RemoteBuildPath();
        string url = RemoteContentUrl();
        string s3Uri = ToS3Uri(url);
        return s3Uri != null
            ? $"aws s3 sync {Relative(source)}/ {s3Uri}/ --delete"
            : $"upload the contents of {Relative(source)}/ to {url}/";
    }

    /// <summary>https://bucket.s3.region.amazonaws.com/prefix -> s3://bucket/prefix (null if it isn't one).</summary>
    private static string ToS3Uri(string url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;
        if (!uri.Host.EndsWith(".amazonaws.com", StringComparison.OrdinalIgnoreCase))
            return null;

        int s3 = uri.Host.IndexOf(".s3", StringComparison.OrdinalIgnoreCase);
        if (s3 <= 0)
            return null;

        string bucket = uri.Host.Substring(0, s3);
        string prefix = uri.AbsolutePath.Trim('/');
        return string.IsNullOrEmpty(prefix) ? $"s3://{bucket}" : $"s3://{bucket}/{prefix}";
    }

    // ---------------- Paths / config ----------------

    /// <summary>Where the content build writes remote bundles + the remote catalog, e.g. ServerData/Android.</summary>
    private static string RemoteBuildPath()
    {
        var settings = AddressableAssetSettingsDefaultObject.Settings;
        if (settings == null)
            return "ServerData";

        var profiles = settings.profileSettings;
        string raw = profiles.GetValueByName(settings.activeProfileId, "Remote.BuildPath");
        return string.IsNullOrEmpty(raw) ? "ServerData" : profiles.EvaluateString(settings.activeProfileId, raw);
    }

    /// <summary>
    /// The CDN location the built player will actually read, i.e. AddressableConfig's URL for its
    /// current environment (AddressableManager rewrites the profile's deliberately-unresolvable host
    /// onto this at runtime) plus the build target folder the profile appends.
    /// </summary>
    private static string RemoteContentUrl()
    {
#if AGAME_ADDRESSABLES
        var config = AssetDatabase.LoadAssetAtPath<AGame.ContentPipeline.AddressableConfig>(
            "Assets/Configs/AddressableConfig.asset");
        string baseUrl = config != null ? config.AddressablesRemoteUrl : null;
        if (!string.IsNullOrEmpty(baseUrl))
            return $"{baseUrl.TrimEnd('/')}/{EditorUserBuildSettings.activeBuildTarget}";
#endif
        return $"<AddressableConfig remote URL>/{EditorUserBuildSettings.activeBuildTarget}";
    }

    private static string ContentStatePath()
    {
        try
        {
            string path = ContentUpdateScript.GetContentStateDataPath(false);
            return string.IsNullOrEmpty(path) ? null : Path.GetFullPath(Path.Combine(ProjectRoot, path));
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AddressablesContent] Could not resolve the content state path: {e.Message}");
            return null;
        }
    }

    // ---------------- Helpers ----------------

    // settings.json alone is not proof: CopyDirectory writes it before the bundle folder, so a copy
    // that died midway leaves the sentinel behind with nothing to load.
    private static bool HasContent(string directory)
    {
        if (!File.Exists(Path.Combine(directory, ContentSentinelFileName))) return false;
        string bundleDir = Path.Combine(directory, PlatformName);
        return Directory.Exists(bundleDir) && Directory.EnumerateFiles(bundleDir, "*.bundle").Any();
    }

    private static ContentManifest CreateManifest()
    {
        var now = DateTime.UtcNow;
        return new ContentManifest
        {
            id = Guid.NewGuid().ToString("N"),
            platform = PlatformName,
            stagedAtUtc = now.ToString("yyyy-MM-dd HH:mm:ss'Z'"),
            stagedAtUtcTicks = now.Ticks,
            unityVersion = Application.unityVersion,
            bundleVersion = PlayerSettings.bundleVersion,
            gitCommit = ReadGitCommit(),
            catalogHash = ReadCatalogHash(LibraryContentPath),
            remoteContentUrl = RemoteContentUrl()
        };
    }

    /// <summary>Addressables' own build-output hash for the content at directory — "" if it was never built there. The one signal that's identical on every machine regardless of clock/mtime, so it's what staging/restoring compare on instead of file times.</summary>
    private static string ReadCatalogHash(string directory)
    {
        string path = Path.Combine(directory, "catalog.hash");
        return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
    }

    private static void WriteManifest(string path, ContentManifest manifest)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, JsonUtility.ToJson(manifest, true));
    }

    private static ContentManifest ReadManifest(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var manifest = JsonUtility.FromJson<ContentManifest>(File.ReadAllText(path));
            return string.IsNullOrEmpty(manifest?.id) ? null : manifest;
        }
        catch
        {
            return null;
        }
    }

    // Copy beside the destination, verify, then swap — a failed copy leaves the old content in
    // place, and a failed swap leaves the verified copy on disk instead of deleting the last good one.
    private static void ReplaceDirectory(string source, string destination)
    {
        string temp = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        var (sourceFiles, sourceBytes) = Measure(source);
        bool swapStarted = false;
        try
        {
            CopyDirectory(source, temp);

            var (copiedFiles, copiedBytes) = Measure(temp);
            if (sourceFiles != copiedFiles || sourceBytes != copiedBytes)
                throw new IOException(
                    $"Copy of {Relative(source)} is incomplete: {copiedFiles}/{sourceFiles} files, " +
                    $"{copiedBytes}/{sourceBytes} bytes.");

            swapStarted = true;
            if (Directory.Exists(destination))
                Directory.Delete(destination, true);
            Directory.Move(temp, destination);
        }
        catch (Exception e) when (swapStarted && Directory.Exists(temp))
        {
            throw new IOException(
                $"Swap into {Relative(destination)} failed after the copy was verified; the verified copy " +
                $"is kept at {Relative(temp)}. Move it into place by hand or build again.", e);
        }
        finally
        {
            if (!swapStarted && Directory.Exists(temp))
                Directory.Delete(temp, true);
        }
    }

    private static (int files, long bytes) Measure(string directory)
    {
        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(path => new FileInfo(path).Length)
            .ToList();
        return (files.Count, files.Sum());
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
        foreach (string directory in Directory.GetDirectories(source))
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
    }

    /// <summary>Reads HEAD without shelling out to git, so it also works where git isn't on PATH.</summary>
    private static string ReadGitCommit()
    {
        try
        {
            string gitDir = Path.Combine(ProjectRoot, ".git");
            string headPath = Path.Combine(gitDir, "HEAD");
            if (!File.Exists(headPath))
                return "";

            string head = File.ReadAllText(headPath).Trim();
            if (!head.StartsWith("ref:"))
                return head;

            string reference = head.Substring(4).Trim();
            string refPath = Path.Combine(gitDir, reference.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(refPath))
                return File.ReadAllText(refPath).Trim();

            string packedRefs = Path.Combine(gitDir, "packed-refs");
            if (File.Exists(packedRefs))
            {
                foreach (string line in File.ReadAllLines(packedRefs))
                {
                    if (line.EndsWith(" " + reference, StringComparison.Ordinal))
                        return line.Substring(0, line.IndexOf(' ')).Trim();
                }
            }

            return "";
        }
        catch
        {
            return "";
        }
    }

    private static string Relative(string path)
    {
        string root = ProjectRoot + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(path);
        return full.StartsWith(root, StringComparison.Ordinal)
            ? full.Substring(root.Length).Replace(Path.DirectorySeparatorChar, '/')
            : path.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static string ToAssetPath(string fullPath)
    {
        string assets = Path.GetFullPath(Application.dataPath) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(fullPath);
        return full.StartsWith(assets, StringComparison.Ordinal)
            ? "Assets/" + full.Substring(assets.Length).Replace(Path.DirectorySeparatorChar, '/')
            : null;
    }

    private static string Short(string value) =>
        string.IsNullOrEmpty(value) ? "unknown" : value.Length <= 12 ? value : value.Substring(0, 12);

    private static void Report(bool interactive, string title, string message)
    {
        if (interactive && !Application.isBatchMode)
            EditorUtility.DisplayDialog(title, message, "OK");
        else
            Debug.LogWarning($"[AddressablesContent] {title}: {message}");
    }
}

/// <summary>
/// Puts the repo's Addressables content into <c>Library/com.unity.addressables/aa/</c> before
/// Addressables' own player-build processor (callbackOrder 1) copies that folder into StreamingAssets.
/// See <see cref="AddressablesContentSharing"/>.
/// </summary>
public class AddressablesContentRestoreProcessor : BuildPlayerProcessor
{
    public override int callbackOrder => 0;

    public override void PrepareForBuild(BuildPlayerContext buildPlayerContext)
    {
        AddressablesContentSharing.EnsureContentForPlayerBuild();
    }
}
