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
builder.AddReadings();
builder.Services.AddDevices();
builder.AddDemo();

var app = builder.Build();

app.UseDemo();
app.UseClosedRegistration();
app.UseApiDefaults();
app.UseWebApp();
app.UseRealtime();
app.MapHealthEndpoints();

var api = app.NewVersionedApi();
var v1 = api.MapVersionedGroup(ApiVersions.V1);
v1.MapIngestEndpoint();
v1.MapDeviceEndpoints();
v1.MapAlertEndpoints();
v1.MapRealtimeEndpoints();
v1.MapAuthEndpoints();
v1.MapApiKeyEndpoints();
v1.MapProfileEndpoints();
v1.MapDemoEndpoints(app.Configuration);

var admin = v1.MapGroup("/admin").WithTags("Admin");
admin.MapTeamEndpoints();
admin.MapAuditAdminEndpoints();
admin.MapJobAdminEndpoints();
admin.MapUserAdminEndpoints();

app.MapRealtimeHub();

app.MapJobsDashboard();
app.MapWebAppFallback();

await app.PrepareDatabaseAsync();
await app.RunAsync();
