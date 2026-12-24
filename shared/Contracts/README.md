# shared/Contracts (`com.game.contracts`)

DTOs, string constants and enums shared by the **ASP.NET Core API** and **Unity** (client and dedicated server).
No logic, no package dependencies, no Unity or ASP.NET types.

| Consumer | How it references this folder |
|---|---|
| API (`backend/`) | `<ProjectReference Include="../../shared/Contracts/Contracts.csproj" />` (adjust the relative path to the referencing project) |
| Unity (`client/`) | `"com.game.contracts": "file:../../shared/Contracts"` in `client/Packages/manifest.json`; Unity compiles the sources through `Game.Contracts.asmdef` |

## Layout

```
Contracts.csproj        netstandard2.1, C# 9, assembly Game.Contracts (used by dotnet only)
Directory.Build.props   sends dotnet build output to bin~/ and obj~/
package.json            UPM manifest (Unity only)
Game.Contracts.asmdef   Unity assembly: noEngineReferences, autoReferenced
Api/ApiRoutes.cs        route constants (ApiRoutes.Health = "/api/health", ApiRoutes.HealthLive = "/api/health/live", content routes)
Common/                 wire-format conventions (ContractFormats); ApiErrorResponse + ApiErrorCodes, the error body of the ADR 010 routes
Accounts/, Characters/, Stash/
                        register, log in, characters, join ticket, stash (ADR 010)
Items/                  items as the game server and the API exchange them: ItemStateDto, ItemDto, owners, reasons
GameServer/             runs, redeeming a join ticket, the journal (ADR 010 P4-P6); standing (role, party, mute, ban) and
                        moderation (ADR 019 API half S7-S9; ADR 014 C3 for the standing poll); trade as a journal reason (ADR 021);
                        what an admin in the game may do through the API: publish weapons, list bans (ADR 045)
Social/                 friends, party and lobby: SocialResponse is the answer of every player route (ApiRoutes.Social.cs)
Health/                 HealthResponse, HealthStatus
Content/                weapon content (ADR 005, schema ContentSchema.Version = 1, not frozen until the first publish):
                        WeaponDefinitionDto, AmmoDefinitionDto, CombatRulesDto, FalloffKeyDto, RecoilKickDto, PelletOffsetDto,
                        ContentVersionDto, PublishContentRequest (weapons, ammo, rules, baseVersionId, publishedBy)/Response,
                        ContentVersionListResponse, ContentSnapshotResponse (weapons, ammo, rules), ContentErrorResponse (error
                        body: problems, latestVersionId); string constants
                        WeaponClasses, WeaponSlots, FireModes, AttachmentSlots, RespawnRules, KillFeedModes, SpreadSeedModes.
                        Routes ApiRoutes.ContentVersions*, AdminContentWeapons (API side: backend/Api/Content)
<Area>/                 one folder per area
```

Namespaces follow folders: `Game.Contracts.Health`, `Game.Contracts.Api`, and so on.
Naming: `*Dto` for shared data shapes, `*Request` / `*Response` for API messages, `*Definition` for content data.

## Serialization scheme: public camelCase fields

Every DTO is a `[Serializable] public class` with **public fields named in camelCase**, with no properties.

Why fields:
- Unity `JsonUtility` serialises **only public fields** (or `[SerializeField]`) of `[Serializable]` types. It ignores properties.
- Newtonsoft (Unity package `com.unity.nuget.newtonsoft-json`) handles public fields out of the box.
- System.Text.Json ignores fields by default. **The API must set `IncludeFields = true`**:
  ```csharp
  builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.IncludeFields = true);      // minimal APIs
  builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.IncludeFields = true); // controllers
  ```
  Without it, the API responds with `{}` and no error. The API sets it in `backend/Api/Program.cs` (minimal APIs),
  and `backend/Api.Tests/HealthEndpointTests.cs` checks the exact field names on the wire. Add a similar check for each new response DTO.

Why camelCase field names:
- `JsonUtility` matches JSON keys to field names **exactly, case-sensitive**, with no naming policy and no attributes.
  So the C# name has to *be* the JSON name.
- ASP.NET Core's web defaults (camelCase naming policy, case-insensitive reads) leave camelCase names unchanged,
  so the API emits the same keys that Unity reads.
- Result, byte-for-byte identical in all three serializers:
  `{"status":"ok","service":"api","version":"0.1.0","database":true,"serverTimeUtc":"2026-12-13T10:15:30.1234567Z"}`

## Rules for new DTOs (the JsonUtility subset)

`JsonUtility` is the lowest common denominator, so contracts only use types that it supports:

| Use | Don't use | Instead |
|---|---|---|
| `string`, `int`, `long`, `float`, `double`, `bool` | `DateTime`, `DateTimeOffset`, `TimeSpan` | ISO-8601 UTC `string` (`ContractFormats.DateTimeUtc` = `"o"`), or `long` Unix ms |
| `T[]`, `List<T>` of the above or of `[Serializable]` DTOs | `Guid` | `string` (item instance UUIDs are strings on the wire) |
| nested `[Serializable]` DTO classes | `Dictionary<,>`, `HashSet<>` | array of `{key, value}` DTOs |
| public fields | properties, `readonly` fields, `init`, records, constructors with parameters | public mutable fields + implicit parameterless constructor |
| string constants (`HealthStatus.Ok`) | `int?` and other nullable value types | a separate `bool hasX` field, or a sentinel value |
| enums (only if both sides send them as numbers) | `JsonStringEnumConverter` on the API | string constants when readability matters |
| | top-level JSON arrays (JsonUtility can't read them) | wrap the array in a `*Response` object |

Also: `JsonUtility` turns a missing or null nested object into a default instance, and a missing string into `null`/empty.
Clients must not tell "absent" apart from "default".

Every public type, field and constant needs a `/// <summary>` XML comment. `Contracts.csproj` sets `GenerateDocumentationFile`
and `TreatWarningsAsErrors`, so a missing comment (CS1591) fails `dotnet build` and the backend CI job, even though Unity
compiles it fine. Run the `dotnet build` command below before pushing.

`ApiRoutes` holds paths only. The host comes from configuration: on the client from `EnvironmentConfig` (planned as the
git-ignored `client/Assets/Game/Config/EnvironmentConfig.asset`, roadmap section 5; not in the repo yet), on servers from their own configuration.

## Build output and Unity

Unity imports everything in a package folder except folders whose names end in `~`. `Directory.Build.props` therefore
sets `BaseIntermediateOutputPath=obj~/` and `BaseOutputPath=bin~/`, so `dotnet build` never creates `bin/` or `obj/`.
That keeps generated `AssemblyInfo.cs` files and compiled DLLs away from Unity (they would cause duplicate-type errors).
Both folders are git-ignored. The `.meta` files are created by Unity and committed, so GUIDs stay stable.

```
dotnet build shared/Contracts/Contracts.csproj -c Release
```

## Changing a contract

- Adding a field is backwards compatible: older readers ignore it.
- Renaming or removing a field, or changing its type, is **breaking**. Do it on the same branch as the API change,
  and list the Unity follow-up in the PR under "Other side". Bump `version` in `package.json` (and `<Version>` in `Contracts.csproj`).
- `ApiRoutes.HealthLive` is repeated as a literal path in the `api` healthcheck in `infra/docker-compose.yml`. Change both together,
  or the API never turns healthy and the proxy (which waits for it) does not start.
