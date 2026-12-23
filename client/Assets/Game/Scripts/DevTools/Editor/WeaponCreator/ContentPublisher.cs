using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Game.Contracts.Api;
using Game.Contracts.Content;
using Game.Core;
using Game.Inventory;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>Where the numbers go. Kept in the editor's own settings on this computer, never in a file of the project.</summary>
    public static class PublishSettings
    {
        /// <summary>Wins over what is typed in the window.</summary>
        public const string TokenVariable = "ZGZ_CONTENT_ADMIN_TOKEN";

        private const string Prefix = "ZombieGrandZ.Publish.";

        public static string Address
        {
            get => EditorPrefs.GetString(Prefix + "Address", "http://localhost:8001");
            set => EditorPrefs.SetString(Prefix + "Address", value.Trim().TrimEnd('/'));
        }

        /// <summary>Stored with the version and in a file of the project, which is public: a name, no e-mail address.</summary>
        public static string Name
        {
            get => EditorPrefs.GetString(Prefix + "Name", "owner");
            set => EditorPrefs.SetString(Prefix + "Name", value.Trim());
        }

        /// <summary>Never log it.</summary>
        public static string Token => TokenIsFromOutside ? Environment.GetEnvironmentVariable(TokenVariable).Trim() : EditorPrefs.GetString(Prefix + "Token", string.Empty);

        public static bool TokenIsFromOutside => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(TokenVariable));

        public static void KeepToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                EditorPrefs.DeleteKey(Prefix + "Token");
            }
            else
            {
                EditorPrefs.SetString(Prefix + "Token", token.Trim());
            }
        }

        /// <summary>Why the numbers cannot go to this address, or null.</summary>
        public static string AddressProblem(string address) =>
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "http" && uri.Scheme != "https" ? "This is not an address. It starts with http:// or https://."
            : uri.Scheme == "http" && !uri.IsLoopback ? "Anybody on the way could read the password there. Use the tunnel (infra/README.md) and the address http://localhost:8001."
            : null;

        public static string NameProblem(string name) =>
            string.IsNullOrWhiteSpace(name) ? "Type a name. It is stored with the version."
            : name.Contains("@") ? "Please no e-mail address: the name is kept in a file that everybody can read."
            : name.Trim().Length > 64 || name.Any(char.IsControl) ? "This name is too long." : null;
    }

    /// <summary>What the API answered: a value, or what went wrong in plain words.</summary>
    public sealed class PublishAnswer<T>
        where T : class
    {
        public T Value;
        public string Problem;
        public int Status;

        /// <summary>The API itself says that there is no such thing; a proxy in between says 404 without a word.</summary>
        public bool IsNotThere;

        public string[] Details = Array.Empty<string>();
    }

    /// <summary>
    /// The Weapon Creator's calls to the API (ADR 005 W15, ADR 040). With .NET's own client: Unity's refuses plain http, also
    /// to this computer, because the players' setting does (ADR 005 W16).
    /// </summary>
    public sealed class ContentPublisher : IDisposable
    {
        private readonly HttpClient _http;
        private readonly string _address;

        /// <param name="handler">For tests; null = the network.</param>
        public ContentPublisher(string address, HttpMessageHandler handler = null)
        {
            _address = address.TrimEnd('/');
            _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };
        }

        public void Dispose() => _http.Dispose();

        public Task<PublishAnswer<ContentVersionListResponse>> Versions() => Call<ContentVersionListResponse>(HttpMethod.Get, ApiRoutes.ContentVersions);

        /// <summary><see cref="PublishAnswer{T}.IsNotThere"/> = nothing was published yet.</summary>
        public Task<PublishAnswer<ContentSnapshotResponse>> Latest() => Call<ContentSnapshotResponse>(HttpMethod.Get, ApiRoutes.ContentVersionsLatest);

        public Task<PublishAnswer<ContentSnapshotResponse>> Version(long id) => Call<ContentSnapshotResponse>(HttpMethod.Get, ApiRoutes.ContentVersionWeaponsFor(id));

        /// <summary>Status 201 = a new version, 200 = the latest one has exactly these numbers.</summary>
        public Task<PublishAnswer<PublishContentResponse>> Publish(PublishContentRequest request, string token) =>
            Call<PublishContentResponse>(HttpMethod.Post, ApiRoutes.AdminContentWeapons, JsonUtility.ToJson(request), token);

        private async Task<PublishAnswer<T>> Call<T>(HttpMethod method, string route, string json = null, string token = null)
            where T : class
        {
            try
            {
                using var request = new HttpRequestMessage(method, _address + route);
                if (json != null)
                {
                    request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                }

                using var response = await _http.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                var status = (int)response.StatusCode;
                if (response.IsSuccessStatusCode && ApiHttp.Read<T>(body) is { } value)
                {
                    return new PublishAnswer<T> { Value = value, Status = status };
                }

                var error = ApiHttp.Read<ContentErrorResponse>(body);
                return new PublishAnswer<T> { Status = status, IsNotThere = status == 404 && error != null, Problem = Say(status, error), Details = error?.problems ?? Array.Empty<string>() };
            }
            catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException || e is FormatException || e is InvalidOperationException || e is UriFormatException)
            {
                return new PublishAnswer<T> { Problem = "The game's computer does not answer. Is the address right, and is the tunnel open?" };
            }
        }

        private static string Say(int status, ContentErrorResponse error) => status switch
        {
            401 => "The password for publishing is not right.",
            403 => "The password for publishing is not right.",
            404 => error != null ? "There is no such version." : "Publishing does not work through the public web page. Use the tunnel (infra/README.md).",
            409 => $"Somebody published version {error?.latestVersionId} in the meantime. Compare again.",
            400 => "The game's computer does not accept these numbers.",
            503 => "Publishing is switched off there: no password is set (CONTENT_ADMIN_TOKEN in infra/.env).",
            _ => $"The game's computer answered with an error ({status}).",
        };
    }

    /// <summary>What may be published, and what a publish or a pull changes in the project.</summary>
    public static class ContentChange
    {
        /// <summary>Everything that stops a publish, in plain words. Empty = go: a game with this build would take these numbers.</summary>
        /// <param name="latest">Null = nothing is published yet.</param>
        public static List<string> WhyNotPublish(WeaponCatalog mine, ContentSnapshotResponse latest)
        {
            // The very check that server and page make, on what would be sent.
            var problems = new List<string>();
            var sent = ContentDifferences.Mine(mine);
            sent.version.id = 1;
            var copy = PublishedCatalog.TryMake(mine, sent, problems, ItemContent.ProblemsWith);
            if (copy != null)
            {
                PublishedCatalog.Drop(copy);
            }

            var why = problems.Select(p => WeaponCreation.Plain(p, mine)).Select(p => p.Weapon != null ? $"{WeaponWords.Name(p.Weapon)}: {p.Text}" : p.Text).ToList();
            why.AddRange(Order("weapon", mine.Weapons.Select(w => w != null ? w.Id : null), latest?.weapons.Select(w => w.id)));
            why.AddRange(Order("ammo", mine.Ammo.Select(a => a != null ? a.Id : null), latest?.ammo.Select(a => a.id)));
            return why;
        }

        /// <summary>The place in the list is a number the game sends, and players own these things: only new ones at the end.</summary>
        private static IEnumerable<string> Order(string kind, IEnumerable<string> mine, IEnumerable<string> published)
        {
            var (now, before) = (mine.ToList(), (published ?? Enumerable.Empty<string>()).ToList());
            foreach (var gone in before.Except(now))
            {
                yield return $"The {kind} {gone} is published but not in your list. Players may own one, so it has to stay.";
            }

            if (!before.Except(now).Any() && !now.Take(before.Count).SequenceEqual(before))
            {
                yield return $"The {kind} list has another order than the published one. New things go to the end.";
            }
        }

        /// <summary>The project remembers which version it is (committed with the weapons).</summary>
        public static void Remember(WeaponCatalog catalog, ContentVersionDto version)
        {
            var manifest = catalog.Manifest;
            if (manifest == null)
            {
                return;
            }

            manifest.VersionId = version.id;
            manifest.ContentHash = version.contentHash;
            manifest.PublishedAt = version.publishedAt ?? string.Empty;
            manifest.PublishedBy = PublishSettings.NameProblem(version.publishedBy) == null ? version.publishedBy : string.Empty;
            manifest.Notes = version.notes ?? string.Empty;
            EditorUtility.SetDirty(manifest);
        }

        /// <summary>Puts the numbers of a version into the weapons of the project, as one step of Undo. Weapons that are newer than the version stay.</summary>
        /// <returns>What was wrong with the version; nothing is changed then.</returns>
        public static List<string> Pull(WeaponCatalog catalog, ContentSnapshotResponse version)
        {
            var problems = new List<string>();
            problems.AddRange(version.weapons.Where(w => catalog.FindWeapon(w.id) == null).Select(w => $"Your list has no weapon {w.id}."));
            problems.AddRange(version.ammo.Where(a => catalog.FindAmmo(a.id) == null).Select(a => $"Your list has no ammo {a.id}."));
            if (catalog.Rules == null)
            {
                problems.Add("The rules for all weapons are missing. Use the menu Tools > Setup > Create Starter Weapons.");
            }

            if (problems.Count > 0)
            {
                return problems;
            }

            Undo.IncrementCurrentGroup();
            var changed = version.weapons.Select(w => (UnityEngine.Object)catalog.FindWeapon(w.id)).Concat(version.ammo.Select(a => catalog.FindAmmo(a.id)))
                .Append(catalog.Rules).Append(catalog.Manifest).Where(o => o != null).ToArray();
            Undo.RecordObjects(changed, $"Get Version {version.version.id}");
            foreach (var dto in version.weapons)
            {
                PublishedCatalog.ApplyNumbers(dto, catalog.FindWeapon(dto.id), problems);
            }

            foreach (var dto in version.ammo)
            {
                PublishedCatalog.ApplyNumbers(dto, catalog.FindAmmo(dto.id));
            }

            WeaponContentMapper.Apply(version.rules, catalog.Rules, problems);
            foreach (var asset in changed)
            {
                EditorUtility.SetDirty(asset);
            }

            if (Hash(catalog) == version.version.contentHash)
            {
                Remember(catalog, version.version);
            }

            Undo.IncrementCurrentGroup();
            return problems;
        }

        private static string Hash(WeaponCatalog catalog) => Net.StableHash.Format(catalog.ComputeHash());
    }
}
