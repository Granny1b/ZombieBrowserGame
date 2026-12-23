using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.ModelManager
{
    /// <summary>
    /// What the owner chose in the Model Manager (ADR 030 M2): per id the prefab by its name and the name of its pack, how it
    /// is placed, and the favourites. Kept as text in <see cref="Path"/>, inside the git-ignored local folder, so it travels
    /// with the other local art and never enters git. This object is only what Undo works on; the file is the truth.
    /// </summary>
    public sealed class ModelChoices : ScriptableObject
    {
        public const string Path = LocalAssetRegistrySetup.LocalFolder + "/Editor/ModelChoices.json";

        /// <summary>A model of a pack, by names: a pack that is imported again gets other GUIDs, but keeps its names.</summary>
        [Serializable]
        public struct Source : IEquatable<Source>
        {
            public string Name;
            public string Pack;

            public Source(string name, string pack) => (Name, Pack) = (name ?? string.Empty, pack ?? string.Empty);

            public bool Equals(Source other) => Name == other.Name && Pack == other.Pack;

            public override bool Equals(object obj) => obj is Source other && Equals(other);

            public override int GetHashCode() => (Name, Pack).GetHashCode();
        }

        /// <summary>How a model stands in the game: metres, degrees and times its own size.</summary>
        [Serializable]
        public struct Placement : IEquatable<Placement>
        {
            public Vector3 Offset;
            public Vector3 Rotation;
            public float Scale;

            public static readonly Placement None = new Placement { Scale = 1f };

            public bool Equals(Placement other) =>
                Offset == other.Offset && Rotation == other.Rotation && Mathf.Approximately(Scale, other.Scale);

            public override bool Equals(object obj) => obj is Placement other && Equals(other);

            public override int GetHashCode() => (Offset, Rotation, Scale).GetHashCode();
        }

        /// <summary>What the local setups had put there, to go back to.</summary>
        [Serializable]
        public struct OwnLook
        {
            /// <summary>False: the id was not in the local registry at all.</summary>
            public bool Listed;

            public string PrefabPath;
            public string AvatarPath;

            /// <summary>Only a zombie's: its lighter meshes.</summary>
            public string DataPath;
            public Placement Place;
        }

        [Serializable]
        public sealed class Choice
        {
            public string Id;
            public Source Model;
            public Placement Place = Placement.None;
            public OwnLook Own;
        }

        [Serializable]
        public sealed class Favourite
        {
            public string Id;
            public Source Model;
            public Placement Place = Placement.None;

            /// <summary>A weapon's: how it is held, as text. Empty = guess it again.</summary>
            public string Hold = string.Empty;

            /// <summary>The owner put it on the list; false = only remembered, so that its numbers are not lost.</summary>
            public bool Marked;
        }

        [Serializable]
        private sealed class Stored
        {
            public List<Choice> Choices = new List<Choice>();
            public List<Favourite> Favourites = new List<Favourite>();
        }

        [SerializeField] private Stored _data = new Stored();
        [SerializeField] private long _fileTime;

        private static ModelChoices _shared;

        public List<Choice> Choices => _data.Choices;

        public List<Favourite> Favourites => _data.Favourites;

        /// <summary>The choices of this PC. Reads the file again when somebody else changed it.</summary>
        public static ModelChoices Shared
        {
            get
            {
                if (_shared == null)
                {
                    // One from before the scripts were compiled still has its Undo steps.
                    _shared = Resources.FindObjectsOfTypeAll<ModelChoices>().FirstOrDefault(c => c.hideFlags == HideFlags.HideAndDontSave);
                }

                if (_shared == null)
                {
                    _shared = CreateInstance<ModelChoices>();
                    _shared.hideFlags = HideFlags.HideAndDontSave;
                }

                var time = File.Exists(Path) ? File.GetLastWriteTimeUtc(Path).Ticks : 0L;
                if (time != _shared._fileTime)
                {
                    _shared.Read(time == 0L ? string.Empty : File.ReadAllText(Path));
                    _shared._fileTime = time;
                }

                return _shared;
            }
        }

        public Choice Find(string id) => Choices.Find(c => c.Id == id);

        public Favourite FindFavourite(string id, Source model) => Favourites.Find(f => f.Id == id && f.Model.Equals(model));

        public IEnumerable<Favourite> FavouritesOf(string id) => Favourites.Where(f => f.Id == id && f.Marked);

        /// <summary>Remembers a model with its numbers. One that is on the owner's list stays there.</summary>
        public Favourite Remember(string id, Source model, Placement place, string hold)
        {
            var found = FindFavourite(id, model);
            if (found == null)
            {
                found = new Favourite { Id = id, Model = model };
                Favourites.Add(found);
            }

            (found.Place, found.Hold) = (place, hold ?? string.Empty);
            return found;
        }

        public string Write() => JsonUtility.ToJson(_data, true);

        /// <summary>A file that cannot be read counts as empty, but is kept beside the new one.</summary>
        public void Read(string text)
        {
            Stored stored = null;
            try
            {
                stored = JsonUtility.FromJson<Stored>(text);
            }
            catch (ArgumentException e)
            {
                if (_shared == this)
                {
                    Debug.LogWarning($"[Model Manager] {Path} cannot be read ({e.Message}). It is kept as {Path}.bad.");
                    File.Copy(Path, Path + ".bad", true);
                }
            }

            _data = stored ?? new Stored();
            _data.Choices.RemoveAll(c => c == null || string.IsNullOrEmpty(c.Id) || string.IsNullOrEmpty(c.Model.Name));
            _data.Favourites.RemoveAll(f => f == null || string.IsNullOrEmpty(f.Id) || string.IsNullOrEmpty(f.Model.Name));
        }

        /// <summary>Writes the file at once and without the asset database: this also runs while Unity saves assets.</summary>
        public void Save()
        {
            if (_shared != this)
            {
                return; // one of a test
            }

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path) ?? ".");
            File.WriteAllText(Path, Write());
            _fileTime = File.GetLastWriteTimeUtc(Path).Ticks;
        }
    }
}
