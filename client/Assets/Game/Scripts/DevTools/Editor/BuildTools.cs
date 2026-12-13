using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core;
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
    /// </summary>
    public static class BuildTools
    {
        /// <summary>Root of all build output, relative to the Unity project folder (client/).</summary>
        public const string BuildsFolder = "Builds";

        public const string LinuxServerFolder = BuildsFolder + "/LinuxServer";
        public const string WebGLFolder = BuildsFolder + "/WebGL";
        public const string WindowsFolder = BuildsFolder + "/Windows";

        /// <summary>
        /// Fixed name of the server executable inside <see cref="LinuxServerFolder"/>.
        /// infra (deploy script, game-server container) starts this file, so do not derive it from the product name.
        /// </summary>
        public const string LinuxServerExecutable = "GameServer.x86_64";

        /// <summary>Executable name of the Windows desktop client inside <see cref="WindowsFolder"/>.</summary>
        public const string WindowsExecutable = "ZombieGrandZ.exe";

        /// <summary>Command-line flag that turns any of the builds into a Development build.</summary>
        public const string DevBuildFlag = "-devBuild";

        private const string MenuRoot = "Tools/Build/";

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
                Configure = () => LogScriptingBackend(NamedBuildTarget.Server),
            }));

        [MenuItem(MenuRoot + "WebGL", priority = 2)]
        public static void BuildWebGL() =>
            EditorTaskRunner.Run("Build WebGL", () => Build(new BuildJob
            {
                Label = "WebGL",
                Target = BuildTarget.WebGL,
                Group = BuildTargetGroup.WebGL,
                Subtarget = 0,
                OutputFolder = WebGLFolder,
                ExecutableName = null, // WebGL builds into a folder (index.html + Build/ + TemplateData/)
                Configure = ConfigureWebGL,
            }));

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
        private static void ConfigureWebGL()
        {
            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Brotli;
            PlayerSettings.WebGL.decompressionFallback = false;
            Debug.Log($"[Build WebGL] compression={PlayerSettings.WebGL.compressionFormat}, " +
                      $"decompressionFallback={PlayerSettings.WebGL.decompressionFallback}");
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
            public Action Configure;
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
            var scenes = GetBuildScenes();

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
            };

            Debug.Log($"{tag} {GameInfo.ProductId} {PlayerSettings.bundleVersion}, " +
                      $"{(development ? "development" : "release")}, scenes: {string.Join(", ", scenes)} → {location}");

            var report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;

            if (summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"{job.Label} build {summary.result} with {summary.totalErrors} error(s) after {summary.totalTime:g}. " +
                    "See the errors above in the log.");
            }

            var sizeOnDisk = DirectorySize(outputDir);
            Debug.Log($"{tag} SUCCEEDED in {summary.totalTime:g}: {outputDir} " +
                      $"({FormatBytes(sizeOnDisk)} on disk, report size {FormatBytes((long)summary.totalSize)}, " +
                      $"{summary.totalWarnings} warning(s))");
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
