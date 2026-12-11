using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using AGame.Core;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;
using UnityEngine.Networking;

namespace AGame.ContentPipeline
{
    /// <summary>
    /// Lets the user pick a backing package for the content pipeline (e.g. Addressables, Firebase)
    /// and install/remove it, instead of editing manifest.json or hunting for .unitypackage
    /// downloads by hand. Add new entries to <see cref="ImportablePackages"/> as later providers ship.
    ///
    /// Two install mechanisms are needed:
    /// - UpmRegistry: resolved from Unity's default package registry via the Package Manager
    ///   (e.g. Addressables) or from a git URL. Supports install/update/remove/status through
    ///   UnityEditor.PackageManager.Client.
    /// - LocalTarball: Firebase's Unity SDK isn't served through an auto-resolving UPM scoped
    ///   registry, but Google does host each product as an individual UPM tarball (.tgz) on its
    ///   games registry CDN. We download the selected product plus its dependency closure
    ///   (com.google.firebase.app and com.google.external-dependency-manager) into a project-local
    ///   folder and install them together via Client.AddAndRemove as "file:" references. Because
    ///   these become real Package Manager packages, status/update/remove work the same as for
    ///   UpmRegistry entries - no manual asset cleanup like the old .unitypackage flow required.
    /// </summary>
    public class PackageImporterWindow : EditorWindow
    {
        private enum ImportKind
        {
            UpmRegistry,
            LocalTarball
        }

        private struct ImportablePackage
        {
            public string DisplayName;
            public ImportKind Kind;
            public string PackageId; // UPM package name: checks install status, Update, Remove
            public string GitUrl; // UpmRegistry, git-hosted: URL passed to Client.Add instead of PackageId

            public static ImportablePackage Upm(string displayName, string packageId) => new ImportablePackage
            {
                DisplayName = displayName,
                Kind = ImportKind.UpmRegistry,
                PackageId = packageId
            };

            // Client.Add resolves the package name (PackageId) from the git repo's package.json;
            // List/Remove only work by that resolved name, not the URL, so both are needed.
            public static ImportablePackage Git(string displayName, string packageId, string gitUrl) => new ImportablePackage
            {
                DisplayName = displayName,
                Kind = ImportKind.UpmRegistry,
                PackageId = packageId,
                GitUrl = gitUrl
            };

            // Firebase products are installed from downloaded .tgz tarballs (see class summary),
            // but end up tracked by the Package Manager under this PackageId like any other package.
            public static ImportablePackage Firebase(string displayName, string packageId) => new ImportablePackage
            {
                DisplayName = displayName,
                Kind = ImportKind.LocalTarball,
                PackageId = packageId
            };
        }

        [System.Serializable]
        private class GitHubReleaseInfo
        {
            public string tag_name;
        }

        // Google's games registry hosts each Firebase/EDM package as an individual UPM tarball at
        // {base}/{id}/{id}-{version}.tgz (e.g. .../com.google.firebase.app/com.google.firebase.app-13.14.0.tgz).
        private const string GamesRegistryBaseUrl = "https://dl.google.com/games/registry/unity/";
        private const string FirebaseLatestReleaseApiUrl = "https://api.github.com/repos/firebase/firebase-unity-sdk/releases/latest";

        // Last-known-good version, used only if the GitHub lookup above fails (offline, rate-limited, etc).
        // Update occasionally so the fallback doesn't drift too far behind: https://developers.google.com/unity/packages
        private const string FirebaseFallbackSdkVersion = "13.14.0";

        // Project-local folder (a sibling of Packages/) that holds the downloaded .tgz files the
        // manifest's "file:" references point at. The tarballs must stay here for the Package Manager
        // to keep resolving them, so it is intentionally persistent, not a temp cache.
        private const string LocalPackagesFolderName = "LocalPackages";

        private static readonly ImportablePackage[] ImportablePackages = BuildSortedPackages();

        // Sorted alphabetically by DisplayName so the dropdown stays ordered as entries are added,
        // without needing to hand-sort this list every time.
        private static ImportablePackage[] BuildSortedPackages()
        {
            var packages = new[]
            {
                ImportablePackage.Upm("Addressables", "com.unity.addressables"),
                ImportablePackage.Git("HybridCLR", "com.code-philosophy.hybridclr",
                    "https://github.com/focus-creative-games/hybridclr_unity.git"),
                ImportablePackage.Git("Unity MCP", "com.coplaydev.unity-mcp",
                    "https://github.com/CoplayDev/unity-mcp.git?path=/MCPForUnity#main"),
                ImportablePackage.Git("Solana SDK", "com.solana.unity_sdk",
                    "https://github.com/magicblock-labs/Solana.Unity-SDK.git"),
                ImportablePackage.Git("UniTask", "com.cysharp.unitask",
                    "https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask"),
                ImportablePackage.Firebase("Firebase Analytics", "com.google.firebase.analytics"),
                ImportablePackage.Firebase("Firebase App Check", "com.google.firebase.app-check"),
                ImportablePackage.Firebase("Firebase Authentication", "com.google.firebase.auth"),
                ImportablePackage.Firebase("Firebase Crashlytics", "com.google.firebase.crashlytics"),
                ImportablePackage.Firebase("Firebase Realtime Database", "com.google.firebase.database"),
                ImportablePackage.Firebase("Firebase Cloud Firestore", "com.google.firebase.firestore"),
                ImportablePackage.Firebase("Firebase Cloud Functions", "com.google.firebase.functions"),
                ImportablePackage.Firebase("Firebase Installations", "com.google.firebase.installations"),
                ImportablePackage.Firebase("Firebase Cloud Messaging", "com.google.firebase.messaging"),
                ImportablePackage.Firebase("Firebase Remote Config", "com.google.firebase.remote-config"),
                ImportablePackage.Firebase("Firebase Cloud Storage", "com.google.firebase.storage"),
                ImportablePackage.Firebase("Firebase AI Logic", "com.google.firebase.firebaseai")
                // Dynamic Links intentionally omitted: the service was shut down 2025-08-25.
            };
            Array.Sort(packages, (a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return packages;
        }

        private static AddRequest _addRequest;
        private static RemoveRequest _removeRequest;
        private static ListRequest _listRequest;
        private static AddAndRemoveRequest _addAndRemoveRequest;
        private static UnityWebRequest _downloadRequest;
        private static UnityWebRequestAsyncOperation _downloadOperation;
        private static string _downloadTargetPath;
        private static UnityWebRequest _versionRequest;
        private static UnityWebRequestAsyncOperation _versionOperation;
        private static string _firebaseSdkVersion;
        private static bool _firebaseSdkVersionIsFallback;
        private static ImportablePackage? _pendingTarballImport;
        private static bool _pendingTarballIsUpdate;
        private static string _installedVersion;
        private static bool _addRequestIsUpdate;
        private static string _statusMessage = "";
        private static MessageType _statusType = MessageType.None;

        // Tarball dependency-closure resolution state (see StartTarballImport).
        private static bool _tarballBusy;
        private static bool _tarballIsUpdate;
        private static string _tarballDisplayName;
        private static string _tarballLocalDir;
        private static Queue<KeyValuePair<string, string>> _closureQueue;
        private static HashSet<string> _closureSeen;
        private static List<string> _closureFileRefs;
        private static string _closureCurrentFileRef;

        private int _selectedIndex;

        [MenuItem("AGameTools/Content Pipeline/Package Importer", false, 102)]
        private static void Init()
        {
            var window = GetWindow<PackageImporterWindow>("Package Importer");
            window.minSize = new Vector2(380, 150);
            window.Show();
        }

        private void OnEnable()
        {
            RefreshInstalledStatus();
        }

        // Without this, closing the window mid-operation leaves EditorApplication.update
        // holding a delegate bound to this (now-destroyed) instance; the next progress tick
        // would call Repaint()/RefreshInstalledStatus() on it and throw MissingReferenceException
        // every frame until domain reload.
        private void OnDisable()
        {
            EditorApplication.update -= TrackListProgress;
            EditorApplication.update -= TrackImportProgress;
            EditorApplication.update -= TrackRemoveProgress;
            EditorApplication.update -= TrackClosureDownload;
            EditorApplication.update -= TrackAddAndRemove;
            EditorApplication.update -= TrackVersionFetch;
        }

        private void OnGUI()
        {
            GUILayout.Label("Manage a package for the content pipeline", EditorStyles.boldLabel);
            GUILayout.Space(5);

            var displayNames = new string[ImportablePackages.Length];
            for (var i = 0; i < ImportablePackages.Length; i++)
                displayNames[i] = ImportablePackages[i].DisplayName;

            var previousIndex = _selectedIndex;
            _selectedIndex = EditorGUILayout.Popup("Package", _selectedIndex, displayNames);
            var selected = ImportablePackages[_selectedIndex];
            if (_selectedIndex != previousIndex) RefreshInstalledStatus();

            var isBusy = (_addRequest != null && !_addRequest.IsCompleted)
                         || (_removeRequest != null && !_removeRequest.IsCompleted)
                         || (_listRequest != null && !_listRequest.IsCompleted)
                         || (_addAndRemoveRequest != null && !_addAndRemoveRequest.IsCompleted)
                         || (_downloadOperation != null && !_downloadOperation.isDone)
                         || (_versionOperation != null && !_versionOperation.isDone)
                         || _tarballBusy;
            var isInstalled = _installedVersion != null;

            EditorGUILayout.LabelField("Status", isInstalled ? $"Installed ({_installedVersion})" : "Not installed");

            if (selected.Kind == ImportKind.LocalTarball)
                EditorGUILayout.HelpBox(
                    "Installed from Google's UPM tarballs: Import downloads this product and its " +
                    "dependencies (Firebase Core + External Dependency Manager)" +
                    (string.IsNullOrEmpty(_firebaseSdkVersion) ? "" : $" at SDK {_firebaseSdkVersion}") +
                    $" into the project's {LocalPackagesFolderName}/ folder and registers them with the " +
                    "Package Manager. Update/Remove work like any other package; keep the " +
                    $"{LocalPackagesFolderName}/ folder in version control so teammates resolve the same files.",
                    MessageType.Info);

            GUILayout.Space(10);
            GUILayout.BeginHorizontal();

            EditorGUI.BeginDisabledGroup(isBusy || isInstalled);
            if (GUILayout.Button(isBusy ? "Working..." : "Import"))
                StartImport(selected, isUpdate: false);
            EditorGUI.EndDisabledGroup();

            EditorGUI.BeginDisabledGroup(isBusy || !isInstalled);
            var updating = (_addRequest != null && !_addRequest.IsCompleted && _addRequestIsUpdate) || _tarballIsUpdate;
            if (GUILayout.Button(updating ? "Updating..." : "Update"))
                StartImport(selected, isUpdate: true);
            EditorGUI.EndDisabledGroup();

            EditorGUI.BeginDisabledGroup(isBusy || !isInstalled);
            if (GUILayout.Button(_removeRequest != null && !_removeRequest.IsCompleted ? "Removing..." : "Remove"))
                StartRemove(selected);
            EditorGUI.EndDisabledGroup();

            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(_statusMessage))
            {
                GUILayout.Space(10);
                EditorGUILayout.HelpBox(_statusMessage, _statusType);
            }
        }

        private void StartImport(ImportablePackage package, bool isUpdate)
        {
            if (package.Kind == ImportKind.UpmRegistry)
            {
                if (isUpdate) StartUpdate(package);
                else StartUpmImport(package);
            }
            else
            {
                StartTarballImport(package, isUpdate);
            }
        }

        private void RefreshInstalledStatus()
        {
            _installedVersion = null;
            _listRequest = Client.List(true);
            EditorApplication.update += TrackListProgress;
        }

        private void TrackListProgress()
        {
            if (_listRequest == null || !_listRequest.IsCompleted) return;

            if (_listRequest.Status == StatusCode.Success)
            {
                var packageId = ImportablePackages[_selectedIndex].PackageId;
                foreach (var package in _listRequest.Result)
                    if (package.name == packageId)
                    {
                        _installedVersion = package.version;
                        break;
                    }
            }

            EditorApplication.update -= TrackListProgress;
            _listRequest = null;
            Repaint();
        }

        private void StartUpmImport(ImportablePackage package)
        {
            var addTarget = string.IsNullOrEmpty(package.GitUrl) ? package.PackageId : package.GitUrl;
            _addRequestIsUpdate = false;
            _statusMessage = $"Importing {package.DisplayName} ({addTarget})...";
            _statusType = MessageType.Info;
            _addRequest = Client.Add(addTarget);
            EditorApplication.update += TrackImportProgress;
        }

        private void StartUpdate(ImportablePackage package)
        {
            // Client.Add with a bare package name (no @version), or the git URL for git-hosted
            // packages, resolves and installs the latest, updating an existing install in place.
            var addTarget = string.IsNullOrEmpty(package.GitUrl) ? package.PackageId : package.GitUrl;
            _addRequestIsUpdate = true;
            _statusMessage = $"Updating {package.DisplayName} ({addTarget}) from {_installedVersion}...";
            _statusType = MessageType.Info;
            _addRequest = Client.Add(addTarget);
            EditorApplication.update += TrackImportProgress;
        }

        private void TrackImportProgress()
        {
            if (_addRequest == null || !_addRequest.IsCompleted) return;

            if (_addRequest.Status == StatusCode.Success)
            {
                var verb = _addRequestIsUpdate ? "Updated" : "Installed";
                _statusMessage = $"{verb} {_addRequest.Result.displayName} {_addRequest.Result.version}.";
                _statusType = MessageType.Info;
            }
            else
            {
                _statusMessage = $"Failed to {(_addRequestIsUpdate ? "update" : "import")} package: {_addRequest.Error.message}";
                _statusType = MessageType.Error;
            }

            EditorApplication.update -= TrackImportProgress;
            _addRequest = null;
            RefreshInstalledStatus();
        }

        private void StartRemove(ImportablePackage package)
        {
            _statusMessage = $"Removing {package.DisplayName} ({package.PackageId})...";
            _statusType = MessageType.Info;
            _removeRequest = Client.Remove(package.PackageId);
            EditorApplication.update += TrackRemoveProgress;
        }

        private void TrackRemoveProgress()
        {
            if (_removeRequest == null || !_removeRequest.IsCompleted) return;

            if (_removeRequest.Status == StatusCode.Success)
            {
                _statusMessage = $"Removed {_removeRequest.PackageIdOrName}." +
                                 (ImportablePackages[_selectedIndex].Kind == ImportKind.LocalTarball
                                     ? $" Firebase Core and External Dependency Manager remain in {LocalPackagesFolderName}/;" +
                                       " remove them separately if no other Firebase package needs them."
                                     : "");
                _statusType = MessageType.Info;
            }
            else
            {
                _statusMessage = $"Failed to remove package: {_removeRequest.Error.message}";
                _statusType = MessageType.Error;
            }

            EditorApplication.update -= TrackRemoveProgress;
            _removeRequest = null;
            RefreshInstalledStatus();
        }

        private void StartTarballImport(ImportablePackage package, bool isUpdate)
        {
            // Update should always pull the newest SDK, so drop any version cached from an earlier
            // Import this session and re-query GitHub for the latest release.
            if (isUpdate) _firebaseSdkVersion = null;

            if (string.IsNullOrEmpty(_firebaseSdkVersion))
            {
                _pendingTarballImport = package;
                _pendingTarballIsUpdate = isUpdate;
                FetchLatestFirebaseVersion();
                return;
            }

            BeginClosureResolve(package, isUpdate);
        }

        // Downloads the selected product and its transitive com.google.* dependencies one tarball at
        // a time, reading each package.json to discover the next ones, then installs the whole set.
        private void BeginClosureResolve(ImportablePackage package, bool isUpdate)
        {
            _tarballBusy = true;
            _tarballIsUpdate = isUpdate;
            _tarballDisplayName = package.DisplayName;
            _tarballLocalDir = GetLocalPackagesDir();
            _closureQueue = new Queue<KeyValuePair<string, string>>();
            _closureSeen = new HashSet<string>();
            _closureFileRefs = new List<string>();

            EnqueueClosurePackage(package.PackageId, _firebaseSdkVersion);
            _statusMessage = (_firebaseSdkVersionIsFallback
                                 ? $"(GitHub lookup failed, using fallback SDK {_firebaseSdkVersion}) "
                                 : "") +
                             $"Resolving {package.DisplayName} {_firebaseSdkVersion} and dependencies...";
            _statusType = _firebaseSdkVersionIsFallback ? MessageType.Warning : MessageType.Info;
            DownloadNextInClosure();
        }

        private void EnqueueClosurePackage(string id, string version)
        {
            if (_closureSeen.Add(id))
                _closureQueue.Enqueue(new KeyValuePair<string, string>(id, version));
        }

        private void DownloadNextInClosure()
        {
            if (_closureQueue.Count == 0)
            {
                FinalizeClosureInstall();
                return;
            }

            var next = _closureQueue.Dequeue();
            var fileName = $"{next.Key}-{next.Value}.tgz";
            _downloadTargetPath = Path.Combine(_tarballLocalDir, fileName);
            _closureCurrentFileRef = $"file:../{LocalPackagesFolderName}/{fileName}";
            var url = $"{GamesRegistryBaseUrl}{next.Key}/{fileName}";

            _statusMessage = $"Downloading {next.Key} {next.Value}...";
            _statusType = MessageType.Info;
            _downloadRequest = new UnityWebRequest(url, UnityWebRequest.kHttpVerbGET)
            {
                downloadHandler = new DownloadHandlerFile(_downloadTargetPath)
            };
            _downloadOperation = _downloadRequest.SendWebRequest();
            EditorApplication.update += TrackClosureDownload;
        }

        private void TrackClosureDownload()
        {
            if (_downloadOperation == null || !_downloadOperation.isDone) return;

            EditorApplication.update -= TrackClosureDownload;

            if (_downloadRequest.result == UnityWebRequest.Result.Success)
            {
                _closureFileRefs.Add(_closureCurrentFileRef);
                var packageJson = TryReadPackageJsonFromTgz(_downloadTargetPath);
                if (packageJson != null)
                    foreach (var dep in ParseGoogleDependencies(packageJson))
                        EnqueueClosurePackage(dep.Key, dep.Value);

                _downloadRequest.Dispose();
                _downloadRequest = null;
                _downloadOperation = null;
                DownloadNextInClosure();
            }
            else
            {
                _statusMessage = $"Failed to download {Path.GetFileName(_downloadTargetPath)}: {_downloadRequest.error}";
                _statusType = MessageType.Error;
                _downloadRequest.Dispose();
                _downloadRequest = null;
                _downloadOperation = null;
                ResetTarballState();
                Repaint();
            }
        }

        private void FinalizeClosureInstall()
        {
            _statusMessage = $"{(_tarballIsUpdate ? "Updating" : "Installing")} {_tarballDisplayName} " +
                             $"({_closureFileRefs.Count} packages) via Package Manager...";
            _statusType = MessageType.Info;
            _addAndRemoveRequest = Client.AddAndRemove(_closureFileRefs.ToArray());
            EditorApplication.update += TrackAddAndRemove;
        }

        private void TrackAddAndRemove()
        {
            if (_addAndRemoveRequest == null || !_addAndRemoveRequest.IsCompleted) return;

            if (_addAndRemoveRequest.Status == StatusCode.Success)
            {
                _statusMessage = $"{(_tarballIsUpdate ? "Updated" : "Installed")} {_tarballDisplayName}.";
                _statusType = MessageType.Info;
            }
            else
            {
                _statusMessage = $"Failed to {(_tarballIsUpdate ? "update" : "install")} package: {_addAndRemoveRequest.Error.message}";
                _statusType = MessageType.Error;
            }

            EditorApplication.update -= TrackAddAndRemove;
            _addAndRemoveRequest = null;
            ResetTarballState();
            RefreshInstalledStatus();
        }

        private static void ResetTarballState()
        {
            _tarballBusy = false;
            _tarballIsUpdate = false;
            _closureQueue = null;
            _closureSeen = null;
            _closureFileRefs = null;
        }

        private static string GetLocalPackagesDir()
        {
            // Application.dataPath is <project>/Assets; its parent is the project root that holds Packages/.
            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var dir = Path.Combine(projectRoot, LocalPackagesFolderName);
            Directory.CreateDirectory(dir);
            return dir;
        }

        // Reads package/package.json out of a gzip'd UPM tarball without a full extraction, so we can
        // discover its dependencies. Returns null if the file is unreadable or lacks the entry.
        private static string TryReadPackageJsonFromTgz(string tgzPath)
        {
            try
            {
                using var file = File.OpenRead(tgzPath);
                using var gzip = new GZipStream(file, CompressionMode.Decompress);
                var header = new byte[512];
                while (ReadExact(gzip, header, 512))
                {
                    var name = Encoding.ASCII.GetString(header, 0, 100).Trim('\0', ' ');
                    if (name.Length == 0) break; // two zero blocks mark end of archive

                    var sizeField = Encoding.ASCII.GetString(header, 124, 12).Trim('\0', ' ');
                    long size = sizeField.Length == 0 ? 0 : Convert.ToInt64(sizeField, 8);
                    long padded = (size + 511) / 512 * 512;

                    if (name == "package/package.json")
                    {
                        var content = new byte[size];
                        return ReadExact(gzip, content, (int)size) ? Encoding.UTF8.GetString(content) : null;
                    }

                    if (!SkipExact(gzip, padded)) break;
                }
            }
            catch (Exception e)
            {
                GameLog.LogWarning($"[PackageImporterWindow] Could not read {Path.GetFileName(tgzPath)}: {e.Message}");
            }

            return null;
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int count)
        {
            var read = 0;
            while (read < count)
            {
                var n = stream.Read(buffer, read, count - read);
                if (n <= 0) return false;
                read += n;
            }
            return true;
        }

        private static bool SkipExact(Stream stream, long count)
        {
            var buffer = new byte[4096];
            while (count > 0)
            {
                var n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
                if (n <= 0) return false;
                count -= n;
            }
            return true;
        }

        // Pulls the com.google.* entries out of a package.json "dependencies" object. Unity packages
        // (com.unity.*) are left out on purpose: they resolve from the default registry automatically.
        private static Dictionary<string, string> ParseGoogleDependencies(string packageJson)
        {
            var result = new Dictionary<string, string>();
            var depsKey = packageJson.IndexOf("\"dependencies\"", StringComparison.Ordinal);
            if (depsKey < 0) return result;

            var open = packageJson.IndexOf('{', depsKey);
            if (open < 0) return result;

            var depth = 0;
            var end = -1;
            for (var i = open; i < packageJson.Length; i++)
            {
                if (packageJson[i] == '{') depth++;
                else if (packageJson[i] == '}' && --depth == 0) { end = i; break; }
            }
            if (end < 0) return result;

            var body = packageJson.Substring(open + 1, end - open - 1);
            foreach (Match match in Regex.Matches(body, "\"([^\"]+)\"\\s*:\\s*\"([^\"]+)\""))
            {
                var id = match.Groups[1].Value;
                if (id.StartsWith("com.google.", StringComparison.Ordinal))
                    result[id] = match.Groups[2].Value;
            }
            return result;
        }

        private void FetchLatestFirebaseVersion()
        {
            _statusMessage = "Fetching latest Firebase SDK version from GitHub...";
            _statusType = MessageType.Info;

            _versionRequest = UnityWebRequest.Get(FirebaseLatestReleaseApiUrl);
            _versionRequest.SetRequestHeader("User-Agent", "AGame-ContentPipeline-PackageImporter");
            _versionOperation = _versionRequest.SendWebRequest();
            EditorApplication.update += TrackVersionFetch;
        }

        private void TrackVersionFetch()
        {
            if (_versionOperation == null || !_versionOperation.isDone) return;

            EditorApplication.update -= TrackVersionFetch;

            if (_versionRequest.result == UnityWebRequest.Result.Success)
            {
                try
                {
                    var info = JsonUtility.FromJson<GitHubReleaseInfo>(_versionRequest.downloadHandler.text);
                    _firebaseSdkVersion = !string.IsNullOrEmpty(info?.tag_name) ? info.tag_name.TrimStart('v') : null;
                }
                catch (Exception e)
                {
                    // Malformed response (rate-limit/proxy error page instead of the expected JSON) —
                    // fall through to the fallback version below instead of leaking _versionRequest.
                    GameLog.LogWarning($"[PackageImporterWindow] Failed to parse GitHub release info: {e.Message}");
                    _firebaseSdkVersion = null;
                }
            }

            _firebaseSdkVersionIsFallback = _firebaseSdkVersion == null;
            if (_firebaseSdkVersionIsFallback) _firebaseSdkVersion = FirebaseFallbackSdkVersion;

            _versionRequest.Dispose();
            _versionRequest = null;
            _versionOperation = null;

            var pending = _pendingTarballImport;
            _pendingTarballImport = null;
            if (pending.HasValue)
                BeginClosureResolve(pending.Value, _pendingTarballIsUpdate);
            else
                Repaint();
        }
    }
}
