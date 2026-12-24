using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Keeps local-only (paid) assets out of the dedicated server build. The local asset registry override reaches
    /// client builds only through its <c>Resources</c> folder (<see cref="LocalAssetRegistrySetup.ResourcesFolder"/>);
    /// for a server build <see cref="ExcludeForServerBuild"/> renames that folder (Unity then ignores it) and restores
    /// it when disposed, even when the build fails. A build that still finds it (a server build started from Unity's
    /// own Build window) is stopped by <see cref="Guard"/>; after every <c>BuildTools</c> server build the build report
    /// is checked: any packed asset from a paid folder or the local folder fails the build
    /// (<see cref="ForbiddenInServerBuild"/>). Scripts are not assets in that sense: a pack's C# files compile into
    /// Assembly-CSharp of every build, and their MonoScript records are packed with it; they are listed in a warning
    /// (<see cref="IsScript"/>), not failed on. A server build that fails any check leaves no output folder
    /// (<c>BuildTools</c> deletes it), so a rejected build cannot be deployed. A folder left renamed by a crash is
    /// restored on every editor load (<see cref="RestoreOnLoad"/>), by every <c>BuildTools</c> build and by the setup
    /// tool. The paid folders are defined once here (<see cref="PaidAssetRoots"/>, matching <c>.gitignore</c>), for
    /// these checks, the setup tool and <c>AssetRulesTests</c>.
    /// </summary>
    [InitializeOnLoad]
    public static class LocalAssetBuildRules
    {
        /// <summary>
        /// Top-level import roots of paid packs, as in the "Paid / third-party" block of <c>.gitignore</c>. An entry
        /// ending in '/' is one folder; one without is a name prefix: <c>Assets/Polygon</c> covers every
        /// <c>Assets/Polygon*/</c> folder, where older or Asset Store imports of POLYGON packs land instead of
        /// <c>Assets/Synty/</c>. <c>AssetRulesTests</c> checks that every folder pattern of that block is covered.
        /// </summary>
        public static readonly string[] PaidAssetRoots = { "Assets/Synty/", "Assets/ThirdParty/", "Assets/Polygon" };

        static LocalAssetBuildRules()
        {
            EditorApplication.delayCall += RestoreOnLoad;
        }

        /// <summary>Name of the local Resources folder while a server build runs (not "Resources": never loaded).</summary>
        public const string ExcludedFolder = LocalAssetRegistrySetup.LocalFolder + "/ResourcesExcludedFromServerBuild";

        /// <summary>Roots whose assets must never be packed into a dedicated server build: the paid roots and the local folder.</summary>
        public static readonly string[] ServerForbiddenFolders =
        {
            PaidAssetRoots[0], PaidAssetRoots[1], PaidAssetRoots[2], LocalAssetRegistrySetup.LocalFolder + "/",
        };

        /// <summary>True for an asset path under one of the <see cref="PaidAssetRoots"/>.</summary>
        public static bool IsPaidAsset(string assetPath) => StartsWithAny(assetPath, PaidAssetRoots);

        /// <summary>
        /// The existing top-level folders (project-relative, no trailing '/') of the paid roots, plus the local folder
        /// when <paramref name="includeLocal"/>. Reads the file system, so it works in tests and before an import.
        /// </summary>
        public static List<string> ExistingRootFolders(string projectRoot, bool includeLocal)
        {
            var folders = new List<string>();
            var roots = new List<string>(PaidAssetRoots);
            if (includeLocal)
            {
                roots.Add(LocalAssetRegistrySetup.LocalFolder + "/");
            }

            foreach (var root in roots)
            {
                if (root.EndsWith("/", StringComparison.Ordinal))
                {
                    var folder = root.TrimEnd('/');
                    if (Directory.Exists(Path.Combine(projectRoot, folder)))
                    {
                        folders.Add(folder);
                    }

                    continue;
                }

                var parent = Path.GetDirectoryName(root)?.Replace('\\', '/') ?? string.Empty;
                var parentFull = Path.Combine(projectRoot, parent);
                if (!Directory.Exists(parentFull))
                {
                    continue;
                }

                foreach (var dir in Directory.GetDirectories(parentFull, Path.GetFileName(root) + "*"))
                {
                    folders.Add(parent + "/" + Path.GetFileName(dir));
                }
            }

            return folders;
        }

        /// <summary>The source paths among <paramref name="packedSourcePaths"/> that a server build must not contain.</summary>
        public static List<string> ForbiddenInServerBuild(IEnumerable<string> packedSourcePaths)
        {
            var found = new List<string>();
            if (packedSourcePaths == null)
            {
                return found;
            }

            foreach (var path in packedSourcePaths)
            {
                if (IsLocalOnly(path) && !IsScript(path) && !found.Contains(path))
                {
                    found.Add(path);
                }
            }

            return found;
        }

        /// <summary>True for an asset path in a paid folder or the local registry folder.</summary>
        public static bool IsLocalOnly(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
            {
                return false;
            }

            return StartsWithAny(assetPath, ServerForbiddenFolders);
        }

        /// <summary>
        /// What a server build of a local map may contain of it (ADR 008, owner's decision): shapes to collide with and where zombies can walk. Never
        /// a texture, material, prefab or sound.
        /// </summary>
        public static bool IsMapCollision(string assetPath, Type type, string mapScene) =>
            mapScene != null && (assetPath == mapScene || type == typeof(Mesh) || type == typeof(TerrainData) || type == typeof(PhysicsMaterial) ||
                                 type == typeof(UnityEngine.AI.NavMeshData));

        private static bool StartsWithAny(string assetPath, string[] prefixes)
        {
            if (string.IsNullOrEmpty(assetPath))
            {
                return false;
            }

            var path = assetPath.Replace('\\', '/');
            foreach (var prefix in prefixes)
            {
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>A C# script or assembly (its MonoScript record is packed with the code, not as art).</summary>
        public static bool IsScript(string assetPath) =>
            !string.IsNullOrEmpty(assetPath)
            && (assetPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                || assetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));

        /// <summary>Renames the local Resources folder for a server build; dispose to rename it back.</summary>
        public static IDisposable ExcludeForServerBuild() => MoveAside("the server build");

        /// <summary>The same for any build that must not get the folder as it is (<see cref="WebTextures"/> puts a copy in its place).</summary>
        internal static IDisposable MoveAside(string build)
        {
            RestoreAfterServerBuild();
            if (!AssetDatabase.IsValidFolder(LocalAssetRegistrySetup.ResourcesFolder))
            {
                return new Restore(false);
            }

            Move(LocalAssetRegistrySetup.ResourcesFolder, ExcludedFolder);
            Debug.Log($"[Build] {LocalAssetRegistrySetup.ResourcesFolder} moved aside for {build}");
            return new Restore(true);
        }

        /// <summary>
        /// Renames a folder left by an interrupted server or browser build back to Resources, and deletes the copy a browser build
        /// used instead. Safe to call any time.
        /// </summary>
        public static void RestoreAfterServerBuild()
        {
            if (AssetDatabase.IsValidFolder(WebTextures.BuildFolder))
            {
                AssetDatabase.DeleteAsset(WebTextures.BuildFolder);
            }

            if (AssetDatabase.IsValidFolder(ExcludedFolder) && !AssetDatabase.IsValidFolder(LocalAssetRegistrySetup.ResourcesFolder))
            {
                Move(ExcludedFolder, LocalAssetRegistrySetup.ResourcesFolder);
                Debug.Log($"[Build] {LocalAssetRegistrySetup.ResourcesFolder} restored");
            }
        }

        /// <summary>
        /// Editor load: restores a folder left renamed by a server build that was killed (crash, killed batch process),
        /// so play mode and builds started from Unity's own Build window get the override again. Skipped while a build
        /// runs.
        /// </summary>
        private static void RestoreOnLoad()
        {
            if (BuildPipeline.isBuildingPlayer)
            {
                return;
            }

            try
            {
                RestoreAfterServerBuild();
            }
            catch (Exception e)
            {
                Debug.LogError($"[Build] could not restore {LocalAssetRegistrySetup.ResourcesFolder}: {e.Message}");
            }
        }

        /// <summary>Server builds: throws when the report packed anything local-only. Clients: logs what was packed.</summary>
        /// <param name="mapScene">The generated local map that was built, or null.</param>
        public static void CheckReport(BuildReport report, bool server, string tag, string mapScene = null)
        {
            var paths = new List<string>();
            ulong localBytes = 0;
            var mapShapes = 0;
            foreach (var file in report.packedAssets)
            {
                foreach (var content in file.contents)
                {
                    if (server && IsLocalOnly(content.sourceAssetPath) && IsMapCollision(content.sourceAssetPath, content.type, mapScene))
                    {
                        mapShapes++;
                        continue;
                    }

                    paths.Add(content.sourceAssetPath);
                    if (IsLocalOnly(content.sourceAssetPath))
                    {
                        localBytes += content.packedSize;
                    }
                }
            }

            var forbidden = ForbiddenInServerBuild(paths);
            var scripts = new List<string>();
            foreach (var path in paths)
            {
                if (IsLocalOnly(path) && IsScript(path) && !scripts.Contains(path))
                {
                    scripts.Add(path);
                }
            }

            if (scripts.Count > 0)
            {
                Debug.LogWarning($"{tag} {scripts.Count} script(s) from paid folders are compiled into this build " +
                                 "(Assembly-CSharp; code, not art), e.g. " +
                                 string.Join(", ", scripts.GetRange(0, Math.Min(3, scripts.Count))));
            }

            if (server)
            {
                if (forbidden.Count > 0)
                {
                    throw new InvalidOperationException(
                        $"The server build packed {forbidden.Count} local-only asset(s), e.g. {string.Join(", ", forbidden.GetRange(0, Math.Min(5, forbidden.Count)))}. " +
                        "Server builds must not contain paid assets.");
                }

                Debug.Log($"{tag} no local-only (paid) assets packed ({paths.Count} packed asset entries checked" +
                          (mapScene != null ? $"; {mapShapes} collision shapes of {mapScene}, which is allowed)" : ")"));
            }
            else
            {
                Debug.Log($"{tag} packed {forbidden.Count} local-only asset(s), {localBytes / 1024f / 1024f:0.0} MB uncompressed " +
                          "(the local asset registry override; 0 in clean clones)");
            }
        }

        private static void Move(string from, string to)
        {
            var error = AssetDatabase.MoveAsset(from, to);
            if (!string.IsNullOrEmpty(error))
            {
                throw new InvalidOperationException($"Could not move {from} to {to}: {error}");
            }
        }

        private sealed class Restore : IDisposable
        {
            private bool _pending;

            public Restore(bool pending) => _pending = pending;

            public void Dispose()
            {
                if (!_pending)
                {
                    return;
                }

                _pending = false;
                RestoreAfterServerBuild();
            }
        }

        /// <summary>Stops a dedicated server build that would include the local Resources folder.</summary>
        internal sealed class Guard : IPreprocessBuildWithReport
        {
            public int callbackOrder => 0;

            public void OnPreprocessBuild(BuildReport report)
            {
                var server = report.summary.platformGroup == BuildTargetGroup.Standalone
                             && report.summary.GetSubtarget<StandaloneBuildSubtarget>() == StandaloneBuildSubtarget.Server;
                if (server && AssetDatabase.IsValidFolder(LocalAssetRegistrySetup.ResourcesFolder))
                {
                    throw new BuildFailedException(
                        $"{LocalAssetRegistrySetup.ResourcesFolder} (paid art) would be packed into the dedicated server. " +
                        "Build the server with Tools > Build > Linux Server, which moves it aside.");
                }

                if (!server && AssetDatabase.IsValidFolder(ExcludedFolder)
                            && !AssetDatabase.IsValidFolder(LocalAssetRegistrySetup.ResourcesFolder)
                            && !AssetDatabase.IsValidFolder(WebTextures.BuildFolder))
                {
                    Debug.LogWarning($"[Build] {ExcludedFolder} is still moved aside (an interrupted server build): this " +
                                     "client build shows the placeholder capsule. Reopen the editor or run Tools > Setup > " +
                                     "Create Local Asset Registry, which restore it.");
                }
            }
        }
    }
}
