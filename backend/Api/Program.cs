using Game.Api.Accounts;
using Game.Api.Auth;
using Game.Api.Characters;
using Game.Api.Content;
using Game.Api.Data;
using Game.Api.GameServers;
using Game.Api.Health;
using Game.Api.Http;
using Game.Api.Moderation;
using Game.Api.Ops;
using Game.Api.Reports;
using Game.Api.Social;
using Game.Api.Stash;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;

// Not for the commands below: the words of a ban's reason are no settings.
var builder = WebApplication.CreateBuilder(AccountCommands.IsCommand(args) ? [] : args);

// The contracts in shared/Contracts are [Serializable] classes with public camelCase FIELDS (so Unity's
// JsonUtility can read them). System.Text.Json ignores fields unless IncludeFields is set; without it every
// DTO would serialize as {} without any error.
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.IncludeFields = true);

builder.Services.AddDatabase(builder.Configuration);
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection(AuthOptions.SectionName));
builder.Services.AddScoped<ContentService>();

// Accounts, characters, stash and game servers (ADR 010).
builder.Services.AddOptions<PersistenceOptions>()
    .Bind(builder.Configuration.GetSection(PersistenceOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart(); // STASH_SLOTS above what the game can show stops the API at once, with the reason
builder.Services.Configure<RateLimitOptions>(builder.Configuration.GetSection(RateLimitOptions.SectionName));
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<DatabaseWatch>();
builder.Services.AddSingleton<DatabaseProbe>();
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
builder.Services.AddOps(); // the developer dashboard, read only (ADR 022)
builder.Services.AddServerStatus(); // what game servers say about themselves (ADR 036)
builder.Services.AddReports(); // bug reports (ADR 041)

var app = builder.Build();

// "dotnet Api.dll role|ban|unban ..." changes an account and ends: no web server, no migration.
if (AccountCommands.IsCommand(args))
{
    return await AccountCommands.RunAsync(app.Services, args, Console.Out);
}

app.UseRequestTimes();

// Every route lives under /api: the reverse proxy forwards /api/* to this service unchanged.
var api = app.MapGroup(Game.Contracts.Api.ApiRoutes.Prefix);
api.MapHealthEndpoints();
api.MapContentEndpoints();

// Every player route goes on one of these two groups, every game-server route on the third and every dashboard route on
// the groups of MapOpsEndpoints, so none can be mapped without its checks.
var open = api.MapGroup("").AddEndpointFilter<RouteGroupBuilder, PlayersEnabledFilter>()
    .WithMetadata(new RequestSizeLimitAttribute(JsonBody.SmallBytes));
var player = open.MapGroup("").AddEndpointFilter<RouteGroupBuilder, PlayerFilter>();
open.MapAccountEndpoints(player);
player.MapCharacterEndpoints();
player.MapStashEndpoints();
player.MapSocialEndpoints();
player.MapServerListEndpoints();
api.MapGroup("").AddEndpointFilter<RouteGroupBuilder, PlayersEnabledFilter>()
    .WithMetadata(new RequestSizeLimitAttribute(Game.Contracts.Reports.ReportRules.MaxBodyBytes)) // a picture is in it
    .MapGroup("").AddEndpointFilter<RouteGroupBuilder, PlayerFilter>()
    .MapReportEndpoints();
var servers = api.MapGroup("").AddEndpointFilter<RouteGroupBuilder, GameServerTokenFilter>();
servers.MapGameServerEndpoints();
servers.MapModerationEndpoints();
servers.MapRunContentEndpoints(); // weapons that an admin publishes in the game (ADR 045)
servers.MapServerStatusEndpoints();

// The developer dashboard (ADR 022): its page, and read-only data behind the dashboard key. Never through the public site.
api.MapOpsEndpoints();
app.Services.GetRequiredService<DatabaseWatch>(); // starts its clock now, not at the first question

await app.MigrateDatabaseIfEnabledAsync();

await app.RunAsync();
return 0;

/// <summary>Entry point. Public so the integration tests can use WebApplicationFactory&lt;Program&gt;.</summary>
public partial class Program;
