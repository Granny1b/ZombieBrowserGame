using Game.Api.Accounts;
using Game.Api.Auth;
using Game.Api.Characters;
using Game.Api.Content;
using Game.Api.Data;
using Game.Api.GameServers;
using Game.Api.Health;
using Game.Api.Http;
using Game.Api.Moderation;
using Game.Api.Social;
using Game.Api.Stash;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;

var builder = WebApplication.CreateBuilder(args);

// The contracts in shared/Contracts are [Serializable] classes with public camelCase FIELDS (so Unity's
// JsonUtility can read them). System.Text.Json ignores fields unless IncludeFields is set; without it every
// DTO would serialize as {} without any error.
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.IncludeFields = true);

builder.Services.AddDatabase(builder.Configuration);
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection(AuthOptions.SectionName));
builder.Services.AddScoped<ContentService>();

// Accounts, characters, stash and game servers (ADR 010).
builder.Services.Configure<PersistenceOptions>(builder.Configuration.GetSection(PersistenceOptions.SectionName));
builder.Services.Configure<RateLimitOptions>(builder.Configuration.GetSection(RateLimitOptions.SectionName));
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<DatabaseWatch>();
builder.Services.AddSingleton<RateLimits>();
builder.Services.AddSingleton<PasswordHasher>();
builder.Services.AddSingleton<PlayerTokens>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<CharacterService>();
builder.Services.AddScoped<StashService>();
builder.Services.AddScoped<RunService>();
builder.Services.AddScoped<JoinService>();
builder.Services.AddScoped<JournalService>();
builder.Services.AddSocial(); // friends, party, roles and moderation (ADR 019)

var app = builder.Build();

// "dotnet Api.dll role <account> admin|player" changes a role and ends: no web server, no migration.
if (args is [RoleCommand.Word, .. var rest])
{
    return await RoleCommand.RunAsync(app.Services, rest, Console.Out);
}

// Every route lives under /api: the reverse proxy forwards /api/* to this service unchanged.
var api = app.MapGroup(Game.Contracts.Api.ApiRoutes.Prefix);
api.MapHealthEndpoints();
api.MapContentEndpoints();

// Every player route goes on one of these two groups and every game-server route on the third, so none can be mapped
// without its checks.
var open = api.MapGroup("").AddEndpointFilter<RouteGroupBuilder, PlayersEnabledFilter>()
    .WithMetadata(new RequestSizeLimitAttribute(JsonBody.SmallBytes));
var player = open.MapGroup("").AddEndpointFilter<RouteGroupBuilder, PlayerFilter>();
open.MapAccountEndpoints(player);
player.MapCharacterEndpoints();
player.MapStashEndpoints();
player.MapSocialEndpoints();
var servers = api.MapGroup("").AddEndpointFilter<RouteGroupBuilder, GameServerTokenFilter>();
servers.MapGameServerEndpoints();
servers.MapModerationEndpoints();
app.Services.GetRequiredService<DatabaseWatch>(); // starts its clock now, not at the first question

await app.MigrateDatabaseIfEnabledAsync();

await app.RunAsync();
return 0;

/// <summary>Entry point. Public so the integration tests can use WebApplicationFactory&lt;Program&gt;.</summary>
public partial class Program;
