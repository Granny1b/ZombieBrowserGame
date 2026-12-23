using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Game.DevTools.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// Rule 4 (paid assets never enter git): no committed file may reference a paid asset (the roots in
    /// <see cref="LocalAssetBuildRules.PaidAssetRoots"/>: Assets/Synty, Assets/ThirdParty, Assets/Polygon*) or the
    /// git-ignored local asset registry folder (Assets/AssetRegistry/Local) by GUID. Checks every text file under Assets
    /// (except those git-ignored folders) and ProjectSettings against the GUIDs in the local-only folders' .meta files.
    /// On a machine without them (clean clone, CI) there is nothing to compare against, and the test is skipped. A
    /// second test keeps that list in step with the paid block of <c>.gitignore</c>.
    /// </summary>
    public sealed class AssetRulesTests
    {
        /// <summary>Text formats that can hold an asset reference.</summary>
        private static readonly HashSet<string> TextExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".meta", ".prefab", ".unity", ".asset", ".mat", ".controller", ".overrideController", ".anim", ".mask",
            ".playable", ".physicMaterial", ".lighting", ".preset", ".spriteatlas", ".shadergraph", ".shadersubgraph",
            ".inputactions", ".asmdef", ".asmref", ".json", ".cs", ".uss", ".uxml", ".tss", ".xml", ".txt", ".md",
        };

        private static readonly Regex Guid = new Regex(@"\b[0-9a-f]{32}\b", RegexOptions.Compiled);

        /// <summary>Read many at once: one by one, thousands of small files took minutes on a busy PC.</summary>
        private static readonly ParallelOptions Readers = new ParallelOptions { MaxDegreeOfParallelism = 8 };

        private static string ProjectRoot => Path.GetDirectoryName(Application.dataPath) ?? ".";

        [Test]
        public void NoCommittedFile_ReferencesALocalOnlyAsset()
        {
            var localGuids = LocalOnlyGuids();
            if (localGuids.Count == 0)
            {
                Assert.Ignore("No paid or local-only assets on this machine (clean clone or CI): nothing to check.");
            }

            var found = new List<(string File, string Target, string Guid)>();
            Parallel.ForEach(CommittedTextFiles().ToList(), Readers, file =>
            {
                string text;
                try
                {
                    text = File.ReadAllText(file);
                }
                catch (IOException)
                {
                    return;
                }

                foreach (Match m in Guid.Matches(text))
                {
                    if (localGuids.TryGetValue(m.Value, out var target))
                    {
                        lock (found)
                        {
                            found.Add((file, target, m.Value));
                        }
                    }
                }
            });

            var offenders = found.Select(f => $"{Relative(f.File)} -> {f.Target} ({f.Guid})").OrderBy(f => f, StringComparer.Ordinal).ToList();

            Assert.That(offenders, Is.Empty,
                "Committed files reference git-ignored paid or local assets (use an asset ID instead):\n" +
                string.Join("\n", offenders.Take(50)));
        }

        /// <summary>GUID -> asset path for every .meta file in the local-only folders.</summary>
        private static Dictionary<string, string> LocalOnlyGuids()
        {
            var guids = new Dictionary<string, string>();
            foreach (var folder in LocalAssetBuildRules.ExistingRootFolders(ProjectRoot, includeLocal: true))
            {
                var full = Path.Combine(ProjectRoot, folder);
                var meta = full + ".meta";
                var metas = new List<string>();
                if (File.Exists(meta))
                {
                    metas.Add(meta);
                }

                if (Directory.Exists(full))
                {
                    metas.AddRange(Directory.EnumerateFiles(full, "*.meta", SearchOption.AllDirectories));
                }

                var lines = new string[metas.Count];
                Parallel.For(0, metas.Count, Readers, i =>
                    lines[i] = File.ReadLines(metas[i]).FirstOrDefault(l => l.StartsWith("guid: ", StringComparison.Ordinal)));
                for (var i = 0; i < metas.Count; i++)
                {
                    if (lines[i] != null)
                    {
                        guids[lines[i].Substring(6).Trim()] = Relative(metas[i].Substring(0, metas[i].Length - 5));
                    }
                }
            }

            return guids;
        }

        private static IEnumerable<string> CommittedTextFiles()
        {
            foreach (var root in new[] { "Assets", "ProjectSettings" })
            {
                var full = Path.Combine(ProjectRoot, root);
                if (!Directory.Exists(full))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
                {
                    var relative = Relative(file);
                    if (IsLocalOnlyFile(relative))
                    {
                        continue;
                    }

                    if (TextExtensions.Contains(Path.GetExtension(file)))
                    {
                        yield return file;
                    }
                }
            }
        }

        /// <summary>A file in a local-only folder, or the .meta of such a top-level folder (git-ignored, not scanned).</summary>
        private static bool IsLocalOnlyFile(string relative)
        {
            if (LocalAssetBuildRules.IsLocalOnly(relative))
            {
                return true;
            }

            if (!relative.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var asset = relative.Substring(0, relative.Length - 5);
            return LocalAssetBuildRules.IsLocalOnly(asset) || LocalAssetBuildRules.IsLocalOnly(asset + "/");
        }

        [Test]
        public void PaidRoots_CoverEveryFolderPatternInTheGitignorePaidBlock()
        {
            var gitignore = Path.Combine(ProjectRoot, "..", ".gitignore");
            if (!File.Exists(gitignore))
            {
                Assert.Ignore("No .gitignore next to the Unity project (not the repository layout).");
            }

            var patterns = new List<string>();
            var inBlock = false;
            foreach (var raw in File.ReadLines(gitignore))
            {
                var line = raw.Trim();
                if (line.StartsWith("# =====", StringComparison.Ordinal))
                {
                    inBlock = line.IndexOf("Paid", StringComparison.OrdinalIgnoreCase) >= 0;
                    continue;
                }

                // Folder patterns of the block (files such as EnvironmentConfig.asset are secrets, not paid packs).
                if (inBlock && line.StartsWith("client/Assets/", StringComparison.Ordinal)
                    && (line.EndsWith("/", StringComparison.Ordinal) || line.EndsWith("*", StringComparison.Ordinal)))
                {
                    patterns.Add(line.Substring("client/".Length));
                }
            }

            Assert.That(patterns, Is.Not.Empty, "the paid block of .gitignore was not found");
            foreach (var pattern in patterns)
            {
                // "Assets/Polygon*/" -> "Assets/PolygonExample/x.fbx"; "Assets/AssetRegistry/Local*" -> ".../Local/x.asset".
                var sample = pattern.TrimEnd('/').Replace("*", pattern.EndsWith("*", StringComparison.Ordinal) ? string.Empty : "Example")
                             + "/x.fbx";
                Assert.That(LocalAssetBuildRules.IsLocalOnly(sample), Is.True,
                    $".gitignore treats {pattern} as paid, but LocalAssetBuildRules does not ({sample})");
                if (!pattern.Contains("AssetRegistry/Local"))
                {
                    Assert.That(LocalAssetBuildRules.IsPaidAsset(sample), Is.True, $"{sample} is not a paid asset");
                }
            }

            Assert.That(LocalAssetBuildRules.IsLocalOnly("Assets/Game/Content/AssetRegistry.asset"), Is.False);
            Assert.That(LocalAssetBuildRules.IsLocalOnly("Assets/AssetRegistry/README.md"), Is.False);
        }

        private static string Relative(string path) =>
            Path.GetFullPath(path).Substring(Path.GetFullPath(ProjectRoot).Length).TrimStart('\\', '/').Replace('\\', '/');
    }
}
