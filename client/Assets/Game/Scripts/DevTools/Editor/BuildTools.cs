using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core;
using Game.Weapons;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// The three player builds of the project: Linux dedicated server, WebGL client and Windows client.
    /// Output goes to <c>client/Builds/&lt;Target&gt;/</c> (git-ignored); each build wipes its own folder first.
    /// Scenes are the enabled entries of File → Build Profiles → Scene List (EditorBuildSettings).
    ///
    /// Command line (exit code 0 = success, 1 = failure):
    /// <code>
    /// Unity.exe -batchmode -nographics -quit -projectPath client -logFile build.log
    ///           -executeMethod Game.DevTools.Editor.BuildTools.BuildLinuxServer   [-devBuild]
    /// </code>
    /// Other methods: <see cref="BuildWebGL"/>, <see cref="BuildWindows"/>.
    /// <c>-devBuild</c> makes a Development build (BuildOptions.Development: dev player, profiler connection, full stack traces).
    /// WebGL builds have "Target WebAssembly 2023" on (ADR 027); <c>-oldWasm</c> builds without it, into
    /// <c>Builds/WebGL-oldWasm/</c>. The project setting itself is restored afterwards. <c>-bench</c> and <c>-code</c>
    /// (WebGL only): see <see cref="BenchFlag"/> and <see cref="CodeFlag"/>.
    /// Every build gets a <c>licenses/</c> folder with the notices of the redistributed netcode packages
    /// (<see cref="LicenseFiles"/>); a missing file fails the build.
    /// A browser build gets smaller pictures and lighter shapes (<see cref="WebTextures"/>, <see cref="WebSceneProcessor"/>),
    /// and a warning when a large picture or a readable mesh that nobody needs comes back.
    /// Paid art: the git-ignored local asset registry override (<see cref="LocalAssetRegistrySetup"/>) is packed into
    /// client builds made on this PC and kept out of the Linux server build (<see cref="LocalAssetBuildRules"/>: its
    /// Resources folder is moved aside during the build, and the build report is checked; any packed asset from
    /// the paid roots (<see cref="LocalAssetBuildRules.PaidAssetRoots"/>) or the local folder fails the server build).
    /// A build that fails after Unity wrote its player (build error, a packed paid asset, a missing licence file)
    /// leaves no output folder: it is deleted (renamed to <c>&lt;folder&gt;.REJECTED</c> if it cannot be), so
    /// <c>infra/scripts/deploy-gameserver.ps1</c>, which only checks that the folder holds a player, can never upload it.
    /// </summary>
    public static class BuildTools
    {
        /// <summary>Root of all build output, relative to the Unity project folder (client/).</summary>
        public const string BuildsFolder = "Builds";

        public const string LinuxServerFolder = BuildsFolder + "/LinuxServer";
        public const string WebGLFolder = BuildsFolder + "/WebGL";
        public const string WindowsFolder = BuildsFolder + "/Windows";

        /// <summary>The output of a WebGL build. Only the plain one is meant for the server.</summary>
        public static string WebGLOutput(bool bench, bool oldWasm) => WebGLFolder + (bench ? "-bench" : "") + (oldWasm ? "-oldWasm" : "");

        /// <summary>
        /// Fixed name of the server executable inside <see cref="LinuxServerFolder"/>.
        /// infra (deploy script, game-server container) starts this file, so do not derive it from the product name.
        /// </summary>
        public const string LinuxServerExecutable = "GameServer.x86_64";

        /// <summary>Executable name of the Windows desktop client inside <see cref="WindowsFolder"/>.</summary>
        public const string WindowsExecutable = "ZombieGrandZ.exe";

        /// <summary>Command-line flag that turns any of the builds into a Development build.</summary>
        public const string DevBuildFlag = "-devBuild";

        /// <summary>
        /// WebGL only: build without PlayerSettings.WebGL.wasm2023 ("Target WebAssembly 2023"), for browsers older than ADR 027
        /// allows; 8 to 20 % slower. Unity's WebAssembly 2023 feature set includes WebAssembly.Table and BigInt, whatever
        /// their own settings say.
        /// </summary>
        public const string OldWasmFlag = "-oldWasm";

        /// <summary>
        /// WebGL only: a release build that also has the frame log and the benchmark (ADR 027), into <c>Builds/WebGL-bench/</c>.
        /// Never deploy it. A Development build has them too, but its engine code is slower than what players get.
        /// </summary>
        public const string BenchFlag = "-bench";

        /// <summary>Added to the build's defines by <see cref="BenchFlag"/>.</summary>
        public const string BenchDefine = "GAME_BENCH";

        /// <summary>
        /// WebGL only: <c>-code BuildTimes</c> (or RuntimeSpeed, RuntimeSpeedLTO, DiskSize, DiskSizeLTO) sets Unity's "Code
        /// Optimization" for this build. Without it: <see cref="DefaultCode"/>.
        /// </summary>
        public const string CodeFlag = "-code";

        /// <summary>
        /// RuntimeSpeed was measured on Alder Vale (ADR 027): not faster, a longer build and 0.5 MB more to download.
        /// Unity keeps this setting in Library, so the build must set it itself.
        /// </summary>
        public const string DefaultCode = "BuildTimes";
        private const string CodeSetting = "CodeOptimization";
        private static readonly string[] CodeChoices = { DefaultCode, "RuntimeSpeed", "RuntimeSpeedLTO", "DiskSize", "DiskSizeLTO" };

        /// <summary>
        /// <c>-map aldervale</c>: builds that generated local map (<see cref="LocalMapGenerator"/>, ADR 008) instead of the
        /// build scene list. Server and client must be built with the same map.
        /// </summary>
        public const string MapFlag = "-map";

        /// <summary>A browser download above this is a mistake in the map's size pass, not a choice, bytes.</summary>
        private const long MaxWebMapBytes = 150L * 1024 * 1024;

        /// <summary>
        /// The id of every weapon that was ever in a server build, one per line. Committed, and it only grows: a player may have
        /// saved one of them, so the Weapon Creator never deletes them (ADR 012 E5).
        /// </summary>
        public const string BuiltWeaponsPath = "Assets/Game/Content/Weapons/BuiltWeapons.txt";

        private const string MenuRoot = "Tools/Build/";

        /// <summary>Folder inside every build output that holds third-party licence notices.</summary>
        public const string LicensesFolder = "licenses";

        /// <summary>
        /// Licence files copied into <see cref="LicensesFolder"/>: (package name, file in the package, target subfolder).
        /// The copy keeps only the file name. FishNet is Apache-2.0 and its NOTICE must ship with any redistribution
        /// (section 4(d)); Bayou is MIT, and so is the SimpleWebTransport inside it (Mirror Networking and James
        /// Frowen copyright lines, which Bayou's own notice does not fully repeat).
        /// </summary>
        public static readonly (string Package, string File, string Folder)[] LicenseFiles =
        {
            ("com.firstgeargames.fishnet", "NOTICE.txt", "FishNet"),
            ("com.firstgeargames.fishnet", "LICENSE.txt", "FishNet"),
            ("com.firstgeargames.fishnet", "THIRD PARTY NOTICE.md", "FishNet"),
            ("com.firstgeargames.fishnet.bayou", "LICENSE.txt", "Bayou"),
            ("com.firstgeargames.fishnet.bayou", "THIRD PARTY NOTICE.txt", "Bayou"),
            ("com.firstgeargames.fishnet.bayou", "SimpleWebTransport/LICENSE.txt", "Bayou/SimpleWebTransport"),
        };

        [MenuItem(MenuRoot + "Linux Server", priority = 1)]
        public static void BuildLinuxServer() =>
            EditorTaskRunner.Run("Build Linux Server", () => Build(new BuildJob
            {
                Label = "Linux Server",
                Target = BuildTarget.StandaloneLinux64,
                Group = BuildTargetGroup.Standalone,
                Subtarget = (int)StandaloneBuildSubtarget.Server,
                OutputFolder = LinuxServerFolder,
                ExecutableName = LinuxServerExecutable,
                Server = true,
                Configure = () => LogScriptingBackend(NamedBuildTarget.Server),
            }));

        [MenuItem(MenuRoot + "WebGL", priority = 2)]
        public static void BuildWebGL()
        {
            var oldWasm = EditorTaskRunner.HasCommandLineFlag(OldWasmFlag);
            var bench = EditorTaskRunner.HasCommandLineFlag(BenchFlag);
            EditorTaskRunner.Run("Build WebGL", () =>
            {
                var code = CodeFor(EditorTaskRunner.CommandLineValue(CodeFlag));
                // Changed for this build only: restored even when the build fails, so ProjectSettings.asset keeps
                // the project default (off) on disk.
                var previousWasm2023 = PlayerSettings.WebGL.wasm2023;
                var previousCode = EditorUserBuildSettings.GetPlatformSettings(nameof(BuildTarget.WebGL), CodeSetting);
                try
                {
                    Build(new BuildJob
                    {
                        Label = "WebGL" + (bench ? " bench" : "") + (oldWasm ? " oldWasm" : ""),
                        Target = BuildTarget.WebGL,
                        Group = BuildTargetGroup.WebGL,
                        Subtarget = 0,
                        OutputFolder = WebGLOutput(bench, oldWasm),
                        Defines = bench ? new[] { BenchDefine } : null,
                        ExecutableName = null, // WebGL builds into a folder (index.html + Build/ + TemplateData/)
                        Configure = () => ConfigureWebGL(!oldWasm, code),
                    });
                }
                finally
                {
                    EditorUserBuildSettings.SetPlatformSettings(nameof(BuildTarget.WebGL), CodeSetting, previousCode);
                    if (PlayerSettings.WebGL.wasm2023 != previousWasm2023)
                    {
                        PlayerSettings.WebGL.wasm2023 = previousWasm2023;
                        Debug.Log($"[Build WebGL] restored wasm2023={previousWasm2023}");
                    }
                }
            });
        }

        [MenuItem(MenuRoot + "Windows", priority = 3)]
        public static void BuildWindows() =>
            EditorTaskRunner.Run("Build Windows", () => Build(new BuildJob
            {
                Label = "Windows",
                Target = BuildTarget.StandaloneWindows64,
                Group = BuildTargetGroup.Standalone,
                Subtarget = (int)StandaloneBuildSubtarget.Player,
                OutputFolder = WindowsFolder,
                ExecutableName = WindowsExecutable,
                Configure = () => LogScriptingBackend(NamedBuildTarget.Standalone),
            }));

        [MenuItem(MenuRoot + "Open Builds Folder", priority = 100)]
        private static void OpenBuildsFolder()
        {
            var path = Path.Combine(ProjectRoot, BuildsFolder);
            Directory.CreateDirectory(path);
            EditorUtility.RevealInFinder(path);
        }

        /// <summary>
        /// WebGL is served by the reverse proxy as pre-compressed Brotli files. The proxy must send
        /// <c>Content-Encoding: br</c> for <c>*.br</c> (browsers only accept br over HTTPS or localhost).
        /// No decompression fallback: it adds a JS decompressor and slower startup; the proxy config is the fix instead.
        /// </summary>
        private static void ConfigureWebGL(bool wasm2023, string code)
        {
            EditorUserBuildSettings.SetPlatformSettings(nameof(BuildTarget.WebGL), CodeSetting, code);
            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Brotli;
            PlayerSettings.WebGL.decompressionFallback = false;
            PlayerSettings.WebGL.wasm2023 = wasm2023;
            Debug.Log($"[Build WebGL] compression={PlayerSettings.WebGL.compressionFormat}, " +
                      $"decompressionFallback={PlayerSettings.WebGL.decompressionFallback}, " +
                      $"code={EditorUserBuildSettings.GetPlatformSettings(nameof(BuildTarget.WebGL), CodeSetting)}, " +
                      $"wasm2023={PlayerSettings.WebGL.wasm2023} (webAssemblyTable={PlayerSettings.WebGL.webAssemblyTable}, " +
                      $"webAssemblyBigInt={PlayerSettings.WebGL.webAssemblyBigInt}, " +
                      $"exceptionSupport={PlayerSettings.WebGL.exceptionSupport})");
        }

        /// <summary>Unity's name of the code setting for a build. Throws on a name it does not know: it would build with another one.</summary>
        public static string CodeFor(string asked)
        {
            if (string.IsNullOrEmpty(asked))
            {
                return DefaultCode;
            }

            return CodeChoices.Contains(asked)
                ? asked
                : throw new ArgumentException($"{CodeFlag} {asked}: use one of {string.Join(", ", CodeChoices)}");
        }

        private static void LogScriptingBackend(NamedBuildTarget target)
        {
            Debug.Log($"[Build] Scripting backend for {target.TargetName}: {PlayerSettings.GetScriptingBackend(target)}");
        }

        private sealed class BuildJob
        {
            public string Label;
            public BuildTarget Target;
            public BuildTargetGroup Group;
            public int Subtarget;
            public string OutputFolder;
            public string ExecutableName;
            public bool Server; // dedicated server: no local-only (paid) assets
            public Action Configure;
            public string[] Defines; // only for this build
        }

        private static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);

        /// <summary>Enabled scenes from the build scene list, in order. Throws when there are none or one is missing.</summary>
        public static string[] GetBuildScenes()
        {
            var scenes = new List<string>();
            foreach (var scene in EditorBuildSettings.scenes)
            {
                if (!scene.enabled || string.IsNullOrEmpty(scene.path))
                {
                    continue;
                }

                if (!File.Exists(Path.Combine(ProjectRoot, scene.path)))
                {
                    throw new InvalidOperationException(
                        $"Scene '{scene.path}' is enabled in the build scene list but the file does not exist. " +
                        "Fix the list in File → Build Profiles → Scene List.");
                }

                scenes.Add(scene.path);
            }

            if (scenes.Count == 0)
            {
                throw new InvalidOperationException(
                    "No enabled scenes in the build scene list (EditorBuildSettings). " +
                    "Run Tools → Setup → Create Grey-Box Scene or add scenes in File → Build Profiles → Scene List.");
            }

            return scenes.ToArray();
        }

        private static void Build(BuildJob job)
        {
            var tag = $"[Build {job.Label}]";
            var map = EditorTaskRunner.CommandLineValue(MapFlag);
            var scenes = map != null ? new[] { LocalMapGenerator.ScenePath(map) } : GetBuildScenes();
            if (!File.Exists(Path.Combine(ProjectRoot, scenes[0])))
            {
                throw new InvalidOperationException($"{scenes[0]} does not exist. Run Tools > Setup > Create Alder Vale Map (owner's PC only).");
            }

            if (!BuildPipeline.IsBuildTargetSupported(job.Group, job.Target))
            {
                throw new InvalidOperationException(
                    $"Build target {job.Target} is not installed in this Unity editor. " +
                    "Add the module in Unity Hub (Installs → ⚙ → Add modules).");
            }

            job.Configure?.Invoke();

            var outputDir = PrepareOutputDirectory(job.OutputFolder);
            var location = job.ExecutableName == null ? outputDir : Path.Combine(outputDir, job.ExecutableName);
            var development = EditorTaskRunner.HasCommandLineFlag(DevBuildFlag);

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = location,
                target = job.Target,
                targetGroup = job.Group,
                subtarget = job.Subtarget,
                options = development ? BuildOptions.Development : BuildOptions.None,
                extraScriptingDefines = job.Defines,
            };

            if (job.Server)
            {
                // With its cache Unity skips the scene steps when no scene changed, and the loot check is one of them (ADR 012 E4).
                options.options |= BuildOptions.CleanBuildCache;
            }

            Debug.Log($"{tag} {GameInfo.ProductId} {PlayerSettings.bundleVersion}, " +
                      $"{(development ? "development" : "release")}, scenes: {string.Join(", ", scenes)} → {location}");

            BuildReport report;
            var sizePass = false;
            void Listen(string text, string stack, LogType type) => sizePass |= text.StartsWith("[Alder Vale] Stripped", StringComparison.Ordinal);
            Application.logMessageReceived += Listen;
            LocalAssetBuildRules.RestoreAfterServerBuild();
            using (job.Server ? LocalAssetBuildRules.ExcludeForServerBuild() : job.Target == BuildTarget.WebGL ? WebTextures.Prepare(scenes) : null)
            {
                report = BuildPipeline.BuildPlayer(options);
            }

            Application.logMessageReceived -= Listen;

            var summary = report.summary;
            try
            {
                if (summary.result != BuildResult.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"{job.Label} build {summary.result} with {summary.totalErrors} error(s) after {summary.totalTime:g}. " +
                        "See the errors above in the log.");
                }

                LocalAssetBuildRules.CheckReport(report, job.Server, tag, map != null ? scenes[0] : null);
                if (map != null && job.Target == BuildTarget.WebGL && !development &&
                    (!sizePass || DirectorySize(outputDir) > MaxWebMapBytes))
                {
                    throw new InvalidOperationException($"The browser build of the map is not usable: its size pass " +
                                                        $"{(sizePass ? "ran" : "did not run")}, {FormatBytes(DirectorySize(outputDir))}. " +
                                                        "See ADR 008 (the map's own ValeWeb.cs must know the generated scene).");
                }

                if (job.Target == BuildTarget.WebGL)
                {
                    WebTextures.Check(report, tag);
                    WebMeshes.Check(report, tag);
                }

                CopyLicenses(outputDir, tag);
            }
            catch
            {
                DiscardOutput(outputDir, tag);
                throw;
            }

            if (job.Server)
            {
                var catalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(StarterWeaponsGenerator.CatalogPath);
                if (catalog != null)
                {
                    RememberBuilt(BuiltWeaponsPath, catalog.Weapons.Where(w => w != null).Select(w => w.Id));
                }
            }

            var sizeOnDisk = DirectorySize(outputDir);
            Debug.Log($"{tag} SUCCEEDED in {summary.totalTime:g}: {outputDir} " +
                      $"({FormatBytes(sizeOnDisk)} on disk, report size {FormatBytes((long)summary.totalSize)}, " +
                      $"{summary.totalWarnings} warning(s))");
        }

        /// <summary>Adds ids to the list at <paramref name="path"/> (<see cref="BuiltWeaponsPath"/>); none ever leaves it.</summary>
        public static void RememberBuilt(string path, IEnumerable<string> ids)
        {
            var before = BuiltIds(path);
            var all = before.Union(ids).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            if (all.Length > before.Length)
            {
                File.WriteAllLines(path, all);
            }
        }

        /// <summary>The ids in the list at <paramref name="path"/>, empty when there is no list yet.</summary>
        public static string[] BuiltIds(string path) => File.Exists(path) ? File.ReadAllLines(path) : Array.Empty<string>();

        /// <summary>Copies <see cref="LicenseFiles"/> from the installed packages into <c>&lt;output&gt;/licenses/</c>.</summary>
        private static void CopyLicenses(string outputDir, string tag)
        {
            foreach (var (package, file, folder) in LicenseFiles)
            {
                // Resolves embedded packages (Packages/...) and git packages (Library/PackageCache/...).
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath($"Packages/{package}/package.json");
                var source = info != null ? Path.Combine(info.resolvedPath, file) : null;
                if (source == null || !File.Exists(source))
                {
                    throw new InvalidOperationException(
                        $"Licence file '{file}' of package {package} not found ({source ?? "package not installed"}).");
                }

                var targetDir = Path.Combine(outputDir, LicensesFolder, folder);
                Directory.CreateDirectory(targetDir);
                File.Copy(source, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
            }

            Debug.Log($"{tag} copied {LicenseFiles.Length} licence file(s) to {Path.Combine(outputDir, LicensesFolder)}");
        }

        /// <summary>Deletes the previous output of this build target and returns the absolute, empty folder.</summary>
        private static string PrepareOutputDirectory(string relativeFolder)
        {
            var buildsRoot = Path.GetFullPath(Path.Combine(ProjectRoot, BuildsFolder));
            var outputDir = Path.GetFullPath(Path.Combine(ProjectRoot, relativeFolder));

            // Safety net: never delete anything outside client/Builds/.
            if (!outputDir.StartsWith(buildsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Refusing to clean '{outputDir}': it is not inside '{buildsRoot}'.");
            }

            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, recursive: true);
            }

            Directory.CreateDirectory(outputDir);
            return outputDir;
        }

        /// <summary>
        /// Removes the output of a failed build (it may hold paid art or lack the licence notices). Falls back to
        /// renaming it to <c>&lt;folder&gt;.REJECTED</c> when a file is locked; logs an error when both fail.
        /// </summary>
        private static void DiscardOutput(string outputDir, string tag)
        {
            if (!Directory.Exists(outputDir))
            {
                return;
            }

            try
            {
                Directory.Delete(outputDir, recursive: true);
                Debug.LogError($"{tag} build rejected: deleted its output {outputDir}");
                return;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"{tag} could not delete {outputDir} ({e.Message}); renaming it");
            }

            var rejected = outputDir + ".REJECTED";
            try
            {
                if (Directory.Exists(rejected))
                {
                    Directory.Delete(rejected, recursive: true);
                }

                Directory.Move(outputDir, rejected);
                Debug.LogError($"{tag} build rejected: its output was moved to {rejected}. Do not deploy it.");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogError($"{tag} build rejected, but its output {outputDir} could not be deleted or renamed " +
                               $"({e.Message}). Delete it by hand before any deploy.");
            }
        }

        private static long DirectorySize(string path) =>
            Directory.Exists(path)
                ? new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
                : 0;

        private static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB" };
            double value = bytes;
            var unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }

            return $"{value:0.##} {units[unit]}";
        }
    }
}
