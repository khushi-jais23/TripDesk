using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using MongoDB.Driver;
using TripDesk.Api.Auth;
using TripDesk.Api.Common;
using TripDesk.Api.Data;
using TripDesk.Api.Domain;
using TripDesk.Api.Integrations.Payments;
using TripDesk.Api.Integrations.Supplier;
using TripDesk.Api.Logging;
using TripDesk.Api.Services;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// ---------- Database: SQLite locally, SQL Server by setting Database:Provider ----------
var dbProvider = config["Database:Provider"] ?? "Sqlite";
builder.Services.AddDbContextFactory<AppDbContext>(o =>
{
    if (dbProvider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase))
        o.UseSqlServer(config.GetConnectionString("SqlServer"));
    else
        o.UseSqlite(config.GetConnectionString("Sqlite"));
});
builder.Services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext());

// ---------- Cache: Redis when configured, in-memory otherwise ----------
var redis = config["Redis:ConnectionString"];
if (!string.IsNullOrWhiteSpace(redis))
    builder.Services.AddStackExchangeRedisCache(o => { o.Configuration = redis; o.InstanceName = "tripdesk:"; });
else
    builder.Services.AddDistributedMemoryCache();

// ---------- Supplier logs: MongoDB when configured, relational DB otherwise ----------
var mongo = config["Mongo:ConnectionString"];
if (!string.IsNullOrWhiteSpace(mongo))
{
    builder.Services.AddSingleton<IMongoClient>(_ => new MongoClient(mongo));
    builder.Services.AddSingleton<ISupplierLogStore, MongoSupplierLogStore>();
}
else
{
    builder.Services.AddSingleton<ISupplierLogStore, EfSupplierLogStore>();
}

// ---------- Auth: JWT bearer tokens with role-based policies ----------
builder.Services.Configure<JwtOptions>(config.GetSection("Jwt"));
var jwt = config.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
if (jwt.Key.Length < 32) throw new InvalidOperationException("Jwt:Key must be set and at least 32 characters (use user-secrets or an environment variable).");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true, ValidIssuer = jwt.Issuer,
        ValidateAudience = true, ValidAudience = jwt.Audience,
        ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
        ValidateLifetime = true, ClockSkew = TimeSpan.FromMinutes(1),
        NameClaimType = "name", RoleClaimType = "role",
    };
});
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.Staff, p => p.RequireRole(Roles.Agent, Roles.Admin))
    .AddPolicy(Policies.AdminOnly, p => p.RequireRole(Roles.Admin));

// ---------- External systems ----------
builder.Services.Configure<PayGateOptions>(config.GetSection("PayGate"));
var payGate = config.GetSection("PayGate").Get<PayGateOptions>() ?? new PayGateOptions();
if (string.IsNullOrWhiteSpace(payGate.WebhookSecret)) throw new InvalidOperationException("PayGate:WebhookSecret must be set.");

builder.Services.AddHttpClient<ISupplierClient, SkyLinkClient>(c =>
{
    c.BaseAddress = new Uri(config["Suppliers:SkyLink:BaseUrl"]!);
    c.Timeout = TimeSpan.FromSeconds(config.GetValue("Suppliers:SkyLink:TimeoutSeconds", 5));
});
builder.Services.AddHttpClient<IPaymentGateway, PayGateClient>(c =>
{
    c.BaseAddress = new Uri(payGate.BaseUrl);
    c.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddHttpClient("webhooks", c => c.Timeout = TimeSpan.FromSeconds(30));

// ---------- Application services ----------
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<SearchService>();
builder.Services.AddScoped<BookingService>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<CrmService>();

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo { Title = "TripDesk API", Version = "v1" });
    o.SwaggerDoc("simulators", new OpenApiInfo { Title = "Simulated supplier & gateway", Version = "v1" });
    o.DocInclusionPredicate((doc, api) => (api.GroupName ?? "v1") == doc);
    o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
        Description = "Paste the token from /api/auth/login",
    });
    o.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = []
    });
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
    await DbSeeder.SeedAsync(db, scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>());
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(o =>
    {
        o.SwaggerEndpoint("/swagger/v1/swagger.json", "TripDesk API");
        o.SwaggerEndpoint("/swagger/simulators/swagger.json", "Simulators");
    });
}

app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();

public partial class Program;
