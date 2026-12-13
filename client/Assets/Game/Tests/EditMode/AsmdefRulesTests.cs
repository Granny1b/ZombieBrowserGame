using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// Assembly rules from ADR 001 section 10: only <c>Game.Net.FishNet*</c> assemblies may reference the netcode
    /// library (FishNet, its GameKit dependency, Bayou, SimpleWebTransport). Gameplay, UI and tools use the
    /// <c>Game.Net</c> interfaces, so the library can be swapped without touching them.
    /// </summary>
    public sealed class AsmdefRulesTests
    {
        private const string AllowedPrefix = "Game.Net.FishNet";
        private const string OurAsmdefRoot = "Assets/Game";

        /// <summary>
        /// Netcode assemblies by name, with the GUID of their .asmdef. An asmdef may reference another one either as
        /// "Name" or as "GUID:guid", so the rule checks both.
        /// </summary>
        private static readonly Dictionary<string, string> NetcodeAssemblies = new()
        {
            ["FishNet.Runtime"] = "7c88a4a7926ee5145ad2dfa06f454c67",
            ["GameKit.Dependencies"] = "1d82bdf40e2465b44b34adf79595e74c",
            ["Bayou"] = "7bf834368d865d943b0569a8ab0aa1f7",
            ["SimpleWebTransport"] = "3b5390adca4e2bb4791cb930316d6f3e",
        };

        [Serializable]
        private sealed class AsmdefFile
        {
            public string name;
            public string[] references;
            public string[] defineConstraints;
        }

        private static bool IsAllowed(string assemblyName) =>
            assemblyName.StartsWith(AllowedPrefix, StringComparison.Ordinal);

        private static bool IsNetcodeReference(string reference)
        {
            if (reference.StartsWith("GUID:", StringComparison.OrdinalIgnoreCase))
            {
                var guid = reference.Substring("GUID:".Length);
                return NetcodeAssemblies.Values.Any(g => string.Equals(g, guid, StringComparison.OrdinalIgnoreCase));
            }

            return NetcodeAssemblies.ContainsKey(reference);
        }

        private static IEnumerable<(string path, AsmdefFile asmdef)> OurAsmdefs()
        {
            var root = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".",OurAsmdefRoot);
            foreach (var path in Directory.GetFiles(root, "*.asmdef", SearchOption.AllDirectories))
            {
                yield return (path, JsonUtility.FromJson<AsmdefFile>(File.ReadAllText(path)));
            }
        }

        [Test]
        public void NetcodeAsmdefGuids_MatchInstalledPackages()
        {
            // If a package update changed a GUID, the GUID half of the rule would silently stop working.
            foreach (var (name, expectedGuid) in NetcodeAssemblies)
            {
                var path = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(name);
                Assert.That(path, Is.Not.Null.And.Not.Empty, $"Assembly '{name}' is not installed.");
                Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(expectedGuid), $"GUID of {path}");
            }
        }

        [Test]
        public void OnlyNetFishNetAsmdefs_ReferenceNetcodeLibrary()
        {
            var violations = OurAsmdefs()
                .Where(a => !IsAllowed(a.asmdef.name))
                .SelectMany(a => (a.asmdef.references ?? Array.Empty<string>())
                    .Where(IsNetcodeReference)
                    .Select(r => $"{a.asmdef.name} references {r}"))
                .ToList();

            Assert.That(violations, Is.Empty, string.Join("\n", violations));
        }

        [Test]
        public void OnlyNetFishNetAssemblies_CompileAgainstNetcodeLibrary()
        {
            // Second line of defence: the references Unity actually compiles with (asmdef and precompiled DLLs).
            var assemblies = CompilationPipeline.GetAssemblies(AssembliesType.Editor);
            var violations = new List<string>();
            foreach (var assembly in assemblies.Where(a => a.name.StartsWith("Game.", StringComparison.Ordinal)))
            {
                if (IsAllowed(assembly.name))
                {
                    continue;
                }

                var references = assembly.assemblyReferences.Select(r => r.name)
                    .Concat(assembly.compiledAssemblyReferences.Select(Path.GetFileNameWithoutExtension));
                violations.AddRange(references.Where(NetcodeAssemblies.ContainsKey)
                    .Select(r => $"{assembly.name} compiles against {r}"));
            }

            Assert.That(violations, Is.Empty, string.Join("\n", violations));

            // The adapter assembly exists and is wired to the library (guards against the rule passing vacuously).
            var adapter = assemblies.SingleOrDefault(a => a.name == AllowedPrefix);
            Assert.That(adapter, Is.Not.Null, $"{AllowedPrefix} is not compiled.");
            Assert.That(adapter.assemblyReferences.Select(r => r.name), Is.SupersetOf(new[] { "FishNet.Runtime", "Bayou" }));
        }

        [Test]
        public void ServerAssembly_IsCompiledOnlyForServerAndEditor()
        {
            // Authority code must never ship in client builds (client/CLAUDE.md). The editor is allowed for tests.
            var server = OurAsmdefs().Single(a => a.asmdef.name == "Game.Net.Server").asmdef;
            Assert.That(server.defineConstraints, Is.EqualTo(new[] { "UNITY_SERVER || UNITY_EDITOR" }));
            Assert.That(server.references, Is.EquivalentTo(new[] { "Game.Core", "Game.Net" }));
        }
    }
}
