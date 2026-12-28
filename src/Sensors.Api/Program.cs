var builder = WebApplication.CreateBuilder(args);

builder.AddApiDefaults();
builder.AddObservability();
builder.AddDatabase();
builder.AddEmail();
builder.AddCaching();
builder.AddJobs();
builder.AddIdentityAuth();
builder.Services.AddApiKeys();
builder.Services.AddScoped<AppEvents>();
builder.AddRealtime();
builder.Services.AddNotes();
builder.Services.AddNoteApi();
builder.AddReadings();

var app = builder.Build();

app.UseApiDefaults();
app.UseRealtime();
app.MapHealthEndpoints();

var api = app.NewVersionedApi();
// Notes is the first feature with a second version.
api.MapVersionedGroup(ApiVersions.V1, ApiVersions.V2).MapNoteEndpoints();

var v1 = api.MapVersionedGroup(ApiVersions.V1);
v1.MapRealtimeEndpoints();
v1.MapReadingEndpoints();
v1.MapAuthEndpoints();
v1.MapApiKeyEndpoints();
v1.MapProfileEndpoints();

var admin = v1.MapGroup("/admin").WithTags("Admin");
admin.MapNoteAdminEndpoints();
admin.MapAuditAdminEndpoints();
admin.MapJobAdminEndpoints();
admin.MapUserAdminEndpoints();

app.MapRealtimeHub();

app.MapJobsDashboard();

await app.PrepareDatabaseAsync();
await app.RunAsync();
