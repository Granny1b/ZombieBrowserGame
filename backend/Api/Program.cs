using Game.Api.Auth;
using Game.Api.Content;
using Game.Api.Data;
using Game.Api.Health;

var builder = WebApplication.CreateBuilder(args);

// The contracts in shared/Contracts are [Serializable] classes with public camelCase FIELDS (so Unity's
// JsonUtility can read them). System.Text.Json ignores fields unless IncludeFields is set; without it every
// DTO would serialize as {} without any error.
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.IncludeFields = true);

builder.Services.AddDatabase(builder.Configuration);
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection(AuthOptions.SectionName));
builder.Services.AddScoped<ContentService>();

var app = builder.Build();

// Every route lives under /api: the reverse proxy forwards /api/* to this service unchanged.
var api = app.MapGroup(Game.Contracts.Api.ApiRoutes.Prefix);
api.MapHealthEndpoints();
api.MapContentEndpoints();

await app.MigrateDatabaseIfEnabledAsync();

await app.RunAsync();

/// <summary>Entry point. Public so the integration tests can use WebApplicationFactory&lt;Program&gt;.</summary>
public partial class Program;
