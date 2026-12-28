using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Glitchr.Store
{
    /// <summary>
    /// Unity's Asset Store Publishing Tools (com.unity.asset-store-tools), in a project that has
    /// them. They look for a newer copy of themselves at every start of the editor - in batch
    /// mode too - and open a window of their own, "Asset Store Tools Update Check", over
    /// whatever is on the screen. That check is turned off here, and their update is one of the
    /// Installed tab's instead: the tools' row says which version is out and installs it - the
    /// Asset Store's copy, downloaded with the account signed in to the editor and imported into
    /// Packages/ as My Assets imports it. The tools are on no registry, so Unity's Package
    /// Manager cannot update them from its In Project list. A project without the tools is left
    /// as it is: nothing is written and nothing is asked.
    /// </summary>
    public static class PublishingTools
    {
        public const string Package = "com.unity.asset-store-tools";

        private const string ToolsAssembly = "asset-store-tools-editor";
        /// <summary>The tools' own preference for their check, in the project's PlayerPrefs.</summary>
        private const string UpdateCheckPref = "AST_CheckForUpdates";
        /// <summary>The address the tools themselves ask for their newest version.</summary>
        private const string LatestUrl = "https://api.assetstore.unity3d.com/package/latest-version/115";
        private const string LatestKey = "ForgeStore.PublishingToolsLatest";
        private const string StorePage = "https://assetstore.unity.com/packages/tools/utilities/asset-store-publishing-tools-115";
        private const string StoreFile = "Asset Store Publishing Tools.unitypackage";
        /// <summary>The tools' product on the Asset Store.</summary>
        private const long StoreId = 115;

        // ---- No update window ------------------------------------------------------------------

        /// <summary>
        /// Turns the tools' own check off at every load, before it runs on the editor's first
        /// update; their preferences, once read, are held in memory, so the copy held there (if
        /// any yet) is turned off too. In batch mode as well: on a Mac the tools' window comes
        /// up there too, once for every test run or build.
        /// </summary>
        [InitializeOnLoadMethod]
        private static void NoUpdateWindow()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            Assembly tools = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == ToolsAssembly);
            if (tools == null) return;
            if (PlayerPrefs.GetInt(UpdateCheckPref, 1) != 0)
            {
                PlayerPrefs.SetInt(UpdateCheckPref, 0);
                PlayerPrefs.Save();
            }
            Type preferences = tools.GetType("AssetStoreTools.Utility.ASToolsPreferences");
            object held = preferences?.GetField("s_instance", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            if (held != null) preferences.GetField("CheckForUpdates")?.SetValue(held, false);
        }

        // ---- The update, on the Installed tab ---------------------------------------------------

        /// <summary>The "version" of the Asset Store's answer about the tools' newest copy; null when it has none.</summary>
        public static string VersionIn(string answer)
        {
            try
            {
                return string.IsNullOrEmpty(answer) ? null : Json.String(Json.Get(Json.Parse(answer), "version"));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// The update the Installed tab offers on the tools' row, or null: the newest version out,
        /// when the project's is older. For the tools only, however the project has them (the
        /// Asset Store's copy in Packages/, or Unity's repository by its Git URL).
        /// </summary>
        public static PackageUpdate UpdateFor(InstalledPackage package, string latest)
        {
            if (package == null || package.Name != Package || !GitHubCatalog.Updatable(package.Version, latest)) return null;

            return new PackageUpdate { Name = Package, ToVersion = latest };
        }

        /// <summary>
        /// The newest version on the Asset Store, asked once per editor session; null when it
        /// could not be had (asked again the next time).
        /// </summary>
        public static async Task<string> Latest()
        {
            string known = SessionState.GetString(LatestKey, string.Empty);
            if (known.Length > 0) return known;
            try
            {
                HubHttp.Answer answer = await HubHttp.Get(LatestUrl);
                string version = answer.Ok ? VersionIn(answer.Text) : null;
                if (!string.IsNullOrEmpty(version)) SessionState.SetString(LatestKey, version);

                return version;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Moves the project's tools from <paramref name="installed"/> to <paramref name="latest"/>,
        /// with no window in between. The copy this machine already downloaded is installed when
        /// it is that new; otherwise the newest is downloaded first, by the Package Manager's own
        /// downloader (the account signed in to the editor; its window is not opened). Only where
        /// that downloader cannot be had is the Package Manager opened on My Assets, searched for
        /// the tools: the line returned then says so. Throws with the reason when the download or
        /// the import does not go through.
        /// </summary>
        public static async Task<string> Upgrade(string installed, string latest, Action<string> progress = null)
        {
            if (GitHubCatalog.Updatable(Downloaded, latest) || Downloaded == null)
            {
                if (!StartDownload(out string problem))
                {
                    if (problem != null) throw new Exception(problem);
                    OpenMyAssets();

                    return "Unity's Package Manager is open on My Assets: download the Asset Store Publishing Tools there, then update here again.";
                }
                await Download(installed, progress);
            }
            string file = StoreCopy();
            if (file == null || !GitHubCatalog.Updatable(installed, Downloaded)) throw new Exception("The Asset Store did not send a newer copy of the tools.");
            progress?.Invoke("Installing the Asset Store Publishing Tools " + Downloaded + "…");
            await Import(file);

            return null;
        }

        // ---- The copy downloaded on this machine ------------------------------------------------

        private static string downloadedFile;
        private static string downloadedVersion;
        private static DateTime downloadedTime;

        /// <summary>
        /// The version of the copy downloaded from the Asset Store on this machine (My Assets >
        /// Download); null when there is none. Read again only when the file changes.
        /// </summary>
        public static string Downloaded
        {
            get
            {
                string file = StoreCopy();
                if (file == null) return null;
                DateTime time = File.GetLastWriteTimeUtc(file);
                if (file != downloadedFile || time != downloadedTime)
                {
                    downloadedFile = file;
                    downloadedTime = time;
                    downloadedVersion = VersionInside(file);
                }

                return downloadedVersion;
            }
        }

        /// <summary>
        /// The Asset Store's download of the tools: (cache)/Unity Technologies/(category)/Asset
        /// Store Publishing Tools.unitypackage, the cache being Unity's default one for this system.
        /// </summary>
        private static string StoreCopy()
        {
            try
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
                string cache;
                switch (Application.platform)
                {
                    case RuntimePlatform.OSXEditor: cache = Path.Combine(home, "Library/Unity/Asset Store-5.x"); break;
                    case RuntimePlatform.WindowsEditor: cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Unity", "Asset Store-5.x"); break;
                    default: cache = Path.Combine(home, ".local/share/unity3d/Asset Store-5.x"); break;
                }
                string publisher = Path.Combine(cache, "Unity Technologies");
                if (!Directory.Exists(publisher)) return null;

                return Directory.GetFiles(publisher, StoreFile, SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The tools' version inside a .unitypackage; null when the file is not one, or has no tools in it.</summary>
        public static string VersionInside(string unitypackage)
        {
            try
            {
                using (FileStream file = File.OpenRead(unitypackage))
                using (var tar = new GZipStream(file, CompressionMode.Decompress))
                {
                    return VersionInside(tar);
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// The "version" of Packages/com.unity.asset-store-tools/package.json in a .unitypackage's
        /// tar: its entries are (guid)/pathname, the asset's path in the project, and
        /// (guid)/asset, its content.
        /// </summary>
        public static string VersionInside(Stream tar)
        {
            const int Kept = 1 << 16; // a package.json is far smaller; larger assets are passed over
            var paths = new Dictionary<string, string>();
            var assets = new Dictionary<string, byte[]>();
            var header = new byte[512];
            while (ReadFull(tar, header, 512) == 512)
            {
                string name = Encoding.ASCII.GetString(header, 0, 100).TrimEnd('\0');
                if (name.Length == 0) break;
                string octal = Encoding.ASCII.GetString(header, 124, 12).Trim('\0', ' ');
                long size = octal.Length == 0 ? 0 : Convert.ToInt64(octal, 8);
                long padded = (size + 511) / 512 * 512;
                int slash = name.LastIndexOf('/');
                string entry = slash < 0 ? name : name.Substring(slash + 1);
                if (slash < 0 || size > Kept || entry != "pathname" && entry != "asset")
                {
                    Skip(tar, padded);
                    continue;
                }
                var body = new byte[padded];
                if (ReadFull(tar, body, (int)padded) != padded) break;
                string guid = name.Substring(0, slash).TrimStart('.', '/');
                if (entry == "pathname") paths[guid] = Encoding.UTF8.GetString(body, 0, (int)size).Split('\n')[0].Trim();
                else assets[guid] = body.Take((int)size).ToArray();
            }
            foreach (KeyValuePair<string, string> path in paths)
            {
                if (path.Value != "Packages/" + Package + "/package.json" || !assets.TryGetValue(path.Key, out byte[] json)) continue;

                return VersionIn(Encoding.UTF8.GetString(json).TrimStart('\uFEFF'));
            }

            return null;
        }

        private static int ReadFull(Stream stream, byte[] buffer, int count)
        {
            int got = 0, read;
            while (got < count && (read = stream.Read(buffer, got, count - got)) > 0) got += read;

            return got;
        }

        private static void Skip(Stream stream, long count)
        {
            var scratch = new byte[81920];
            while (count > 0)
            {
                int read = stream.Read(scratch, 0, (int)Math.Min(scratch.Length, count));
                if (read <= 0) break;
                count -= read;
            }
        }

        // ---- The download and the import --------------------------------------------------------

        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy;

        /// <summary>
        /// The Package Manager's downloader of Asset Store packages (internal: ServicesContainer,
        /// IAssetStoreDownloadManager), which signs the request with the editor's account and puts
        /// the file where My Assets > Download puts it. Null where this Unity has none by that name.
        /// </summary>
        private static object Downloader(out Type contract)
        {
            contract = null;
            try
            {
                Assembly assembly = typeof(UnityEditor.PackageManager.UI.Window).Assembly;
                Type container = assembly.GetType("UnityEditor.PackageManager.UI.Internal.ServicesContainer");
                contract = assembly.GetType("UnityEditor.PackageManager.UI.Internal.IAssetStoreDownloadManager");
                if (container == null || contract == null) return null;
                object services = container.GetProperty("instance", Any)?.GetValue(null);
                MethodInfo resolve = container.GetMethod("Resolve", Any);

                return services == null || resolve == null ? null : resolve.MakeGenericMethod(contract).Invoke(services, null);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>False with no problem: the downloader is not there (another Unity), and My Assets is opened instead.</summary>
        private static bool StartDownload(out string problem)
        {
            problem = null;
            object manager = Downloader(out Type contract);
            MethodInfo download = contract?.GetMethod("Download", new[] { typeof(IEnumerable<long>) });
            if (manager == null || download == null) return false;
            if (string.IsNullOrEmpty(CloudProjectSettings.accessToken))
            {
                problem = "Sign in to Unity (the account button of the editor) to download the tools.";

                return false;
            }
            try
            {
                if (download.Invoke(manager, new object[] { new[] { StoreId } }) is bool started && !started)
                {
                    problem = "The Asset Store did not start the download.";

                    return false;
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Waits for the download just asked for: done when a copy newer than the project's is there.</summary>
        private static Task Download(string installed, Action<string> progress)
        {
            var completion = new TaskCompletionSource<bool>();
            double asked = EditorApplication.timeSinceStartup;
            int said = -1;
            EditorApplication.CallbackFunction watch = null;
            watch = () =>
            {
                object operation = Downloader(out _) is object manager ? Call(manager, "GetDownloadOperation", (long?)StoreId) : null;
                if (operation != null && Get(operation, "isInProgress") is bool running && running)
                {
                    asked = EditorApplication.timeSinceStartup;
                    int percent = Get(operation, "progressPercentage") is float done ? Mathf.RoundToInt(Mathf.Clamp01(done) * 100f) : 0;
                    if (percent != said) progress?.Invoke("Downloading the Asset Store Publishing Tools" + (percent > 0 ? ", " + percent + " %" : string.Empty) + "…");
                    said = percent;

                    return;
                }
                string error = operation != null ? Get(operation, "errorMessage") as string : null;
                bool arrived = GitHubCatalog.Updatable(installed, Downloaded);
                // Between the asking and the download's first sign there is nothing to see: waited for, not for ever.
                if (!arrived && string.IsNullOrEmpty(error) && EditorApplication.timeSinceStartup - asked < 20.0) return;
                EditorApplication.update -= watch;
                if (arrived) completion.TrySetResult(true);
                else completion.TrySetException(new Exception(string.IsNullOrEmpty(error) ? "The Asset Store did not send the tools." : error));
            };
            EditorApplication.update += watch;

            return completion.Task;
        }

        /// <summary>Imports the .unitypackage, with no window: done when Unity says so (or, should it say nothing, after a while).</summary>
        private static Task Import(string file)
        {
            var completion = new TaskCompletionSource<bool>();
            double started = EditorApplication.timeSinceStartup;
            AssetDatabase.ImportPackageCallback completed = null, cancelled = null;
            AssetDatabase.ImportPackageFailedCallback failed = null;
            EditorApplication.CallbackFunction wait = null;
            Action release = () =>
            {
                AssetDatabase.importPackageCompleted -= completed;
                AssetDatabase.importPackageCancelled -= cancelled;
                AssetDatabase.importPackageFailed -= failed;
                EditorApplication.update -= wait;
            };
            completed = _ => { release(); completion.TrySetResult(true); };
            cancelled = _ => { release(); completion.TrySetException(new Exception("The import was cancelled.")); };
            failed = (_, error) => { release(); completion.TrySetException(new Exception(string.IsNullOrEmpty(error) ? "The import failed." : error)); };
            wait = () =>
            {
                if (EditorApplication.timeSinceStartup - started < 120.0) return;
                release();
                completion.TrySetResult(true);
            };
            AssetDatabase.importPackageCompleted += completed;
            AssetDatabase.importPackageCancelled += cancelled;
            AssetDatabase.importPackageFailed += failed;
            EditorApplication.update += wait;
            AssetDatabase.ImportPackage(file, false);

            return completion.Task;
        }

        private static void OpenMyAssets()
        {
            try
            {
                Type window = typeof(UnityEditor.PackageManager.UI.Window).Assembly.GetType("UnityEditor.PackageManager.UI.PackageManagerWindow");
                MethodInfo open = window?.GetMethod("OpenAndSelectPage", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(string) }, null);
                if (open != null)
                {
                    open.Invoke(null, new object[] { "MyAssets", "Asset Store Publishing Tools" });

                    return;
                }
            }
            catch (Exception)
            {
                // No such page in this Unity: the tools' page in the browser.
            }
            Application.OpenURL(StorePage);
        }

        private static object Call(object target, string method, params object[] arguments)
        {
            try
            {
                return target.GetType().GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(target, arguments);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static object Get(object target, string property)
        {
            try
            {
                return target.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(target);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
