using Clayzor.Lib.Entities.Documents.Payments;
using Clayzor.Lib.Entities.Documents.Payments.Bank;
using Kesco.App.Web.Docs.Payments.Bank;
using Clayzor.Lib.Entities.Documents.SZ;
using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.Documents;
using Clayzor.Lib.Entities.MedicalTests;
using Clayzor.Lib.Web.Controls;
using Clayzor.Lib.Web.Controls.Components.Documents;
using Clayzor.Lib.Web.Controls.Components.Presence;
using Clayzor.Lib.Web.Controls.Services;
using Clayzor.Lib.Web.Controls.Themes;
using Clayzor.Lib.Web.Settings;
using Kesco.App.Web.Docs.Payments;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor.Extensions;
using MudBlazor.Extensions.Options;
using MudBlazor.Services;

var directory = Environment.GetEnvironmentVariable("CLAYZOR_CONFIG");
ClayCorporateCulture.Apply(directory);
var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
config.AddClayDeployment(builder.Environment.ContentRootPath, directory).AddEnvironmentVariables();
DapperColumnMapper.Initialize();

var di = builder.Services;
di.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
di.AddAuthorization(policy => policy.FallbackPolicy = policy.DefaultPolicy);
di.AddHttpContextAccessor();
di.AddCascadingAuthenticationState();
di.AddRazorComponents().AddInteractiveServerComponents();
di.AddMudServices();
di.AddMudExtensions(o => o.WithDefaultDialogOptions(d => d.DragMode = MudDialogDragMode.Simple));
di.AddSingleton(config.BindClaySettings());
di.AddScoped<ClayErrorService>();
di.AddScoped<ISqlErrorHandler>(s => s.GetRequiredService<ClayErrorService>());
di.AddScoped<ClayDbReconnectService>();
di.AddScoped<ClaySelectAdvancedSearchService>();
di.AddScoped<ClayFormWindowService>();
di.AddSingleton<ClayDialogRegistry>();
di.AddClayEntityPresence();
di.AddDocumentEditors();
var drafts = config.BindClayDraftSettings();
di.AddSingleton(drafts);
di.AddScoped<ClayDraftService>();

foreach (var source in new[]{"DS_user","DS_resource","DS_doc","DS_person"})
    di.AddKeyedScoped<DbManager>(source,(s,_) => new DbManager(config.RequireConnection(source),
        s.GetRequiredService<ISqlErrorHandler>(), impersonationIdentityResolver: () => ClaySqlWindowsIdentity.ResolveAsync(s)));
di.AddScoped(s => s.GetRequiredKeyedService<DbManager>("DS_user"));
di.AddInventoryThemePreferences(async s => (await s.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync()).User,
    _ => new ClayAppSettings { ConnectionString=config.RequireConnection("DS_user") });
di.AddScoped<IDocumentActor>(s => new DocumentActor(s.GetRequiredService<DbManager>(),async () =>
{
    var user=s.GetRequiredService<IHttpContextAccessor>().HttpContext?.User ??
        (await s.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync()).User;
    return user.Identity?.IsAuthenticated==true ? user.Identity.Name : null;
}));
di.AddScoped(s => new DocumentSources(s.GetRequiredKeyedService<DbManager>("DS_doc"),s.GetRequiredService<DbManager>(),
    s.GetRequiredKeyedService<DbManager>("DS_person"),s.GetRequiredKeyedService<DbManager>("DS_resource"),
    s.GetRequiredService<IDocumentActor>()));
di.AddScoped<IDocumentMessages,SqlDocumentMessages>();

di.AddScoped<ISzDirectory,SzDirectory>();
var taxes=new TaxSettings(config);
di.AddSingleton(taxes);
di.AddScoped(s=>new MemoReader(s.GetRequiredService<DocumentSources>(),s.GetRequiredService<ISzDirectory>(),taxes.Periods,taxes.Single));
di.AddMemoryCache();
di.AddSingleton<PaymentDates>();
di.AddScoped<PaymentImport>();
di.AddScoped<PaymentBases>();
di.AddScoped<PaymentRelations>();
di.AddScoped(s=>new BankDraft(s.GetRequiredService<IBankJournal>(),s.GetRequiredService<ISzDirectory>(),
    s.GetRequiredService<DocumentSources>(),config.GetSection("Payments:FakeAccounts").Get<string[]>()
        ??config["FakeAccount"]?.Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)));
di.AddScoped<Kesco.App.Web.Docs.Payments.Bank.BankConnection>();
di.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler>(s=>
    s.GetRequiredService<Kesco.App.Web.Docs.Payments.Bank.BankConnection>());
di.AddScoped<IBankJournal>(s=>
{
    var connection=s.GetRequiredService<Kesco.App.Web.Docs.Payments.Bank.BankConnection>();
    // Совместимый POST выполняется вне Blazor circuit, в собственном HTTP scope.
    var request=s.GetRequiredService<IHttpContextAccessor>().HttpContext?.Request;
    var remote=request?.Path.StartsWithSegments("/BC/Export/Export.ashx")==true && HttpMethods.IsPost(request.Method)
        ?request.HttpContext.Connection.RemoteIpAddress:null;
    return new SqlBankJournal(s.GetRequiredService<DocumentSources>(),()=>remote?.ToString()??connection.Address);
});
di.AddSingleton(PaymentDefinitions.Register());
Register<PaymentOrder>(2066);
Register<SwiftTransfer>(2259);
Register<MemorialOrder>(2339);
void Register<T>(int code) where T:Payment
{
    di.AddScoped(s=>s.GetRequiredService<DocumentRegistry>().Get<T>(code));
    di.AddScoped<Reader<T>>();
    di.AddScoped(s=>PaymentStore.Create(s.GetRequiredService<DocumentSources>(),s.GetRequiredService<DocumentDefinition<T>>()));
}

var app=builder.Build();
PaymentPath.Use(app,config["Payments:PathBase"]);
app.UseClayStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
if (drafts.Enabled) DraftKeyEndpoint.Map(app);

app.UseDocumentPrint<PrintPayment>(["/f2066.aspx","/f2259.aspx","/f2339.aspx"],(http,entry,kind)=>
{
    Task<object> Read<T>() where T:Payment => http.RequestServices.GetRequiredService<Reader<T>>().Print(entry,http.RequestAborted);
    return http.Request.Path.Value?.ToLowerInvariant() switch
    {
        "/f2066.aspx"=>Read<PaymentOrder>(),
        "/f2259.aspx"=>Read<SwiftTransfer>(),
        "/f2339.aspx"=>Read<MemorialOrder>(),
        _=>throw new FormatException("Не выбран вид платежа.")
    };
});
BankEndpoints.Map(app);
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
