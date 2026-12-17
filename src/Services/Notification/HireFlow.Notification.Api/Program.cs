using BuildingBlocks.Infrastructure;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Observability;
using HireFlow.Notification.Application;
using HireFlow.Notification.Infrastructure;
using HireFlow.Notification.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

// Add cloud observability (Honeycomb OpenTelemetry)
builder.Services.AddHireFlowObservability(builder.Configuration, "HireFlow.Notification");

// Register layers
builder.Services.AddBuildingBlocksInfrastructure(builder.Configuration);
builder.Services.AddNotificationApplication();
builder.Services.AddNotificationInfrastructure(builder.Configuration);

// Add CORS
var frontendOrigin = builder.Configuration["Frontend:Origin"] 
    ?? builder.Configuration["Frontend__Origin"] 
    ?? "http://localhost:5173";

builder.Services.AddCors(options =>
{
    options.AddPolicy("HireFlowCorsPolicy", policy =>
    {
        policy.SetIsOriginAllowed(origin =>
        {
            if (string.IsNullOrWhiteSpace(origin)) return false;
            if (builder.Environment.IsDevelopment()) return true;

            try
            {
                var uri = new Uri(origin);
                return uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                    || uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                    || uri.Host.EndsWith(".vercel.app", StringComparison.OrdinalIgnoreCase)
                    || uri.Host.EndsWith(".onrender.com", StringComparison.OrdinalIgnoreCase)
                    || (Uri.TryCreate(frontendOrigin, UriKind.Absolute, out var frontendUri) && uri.Host.Equals(frontendUri.Host, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        })
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials();
    });
});

builder.Services.AddControllers();

// Configure JWT Authentication
var jwtSettings = builder.Configuration.GetSection("Jwt");
var signingKey = JwtSigningKey.Resolve(builder.Configuration, builder.Environment);
var issuer = jwtSettings["Issuer"] ?? "HireFlow.Identity";
var audience = jwtSettings["Audience"] ?? "HireFlow.Api";

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = false;
    options.SaveToken = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = issuer,
        ValidateAudience = true,
        ValidAudience = audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = signingKey,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30)
    };
});

builder.Services.AddAuthorization();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "HireFlow Notification API",
        Version = "v1",
        Description = "Microservice managing email templates, transactional emails, OTP notifications, and outbox event publishing."
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter JWT Bearer token: {your_token_here}"
    });

    options.AddSecurityRequirement(doc => new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecuritySchemeReference("Bearer", doc, null),
            new List<string>()
        }
    });
});

var app = builder.Build();

app.UseCors("HireFlowCorsPolicy");
app.UseExceptionHandler();

// Auto-seed notification templates
using (var scope = app.Services.CreateScope())
{
    var context = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        if (context.Database.IsRelational())
        {
            await context.Database.MigrateAsync();
        }
        else
        {
            await context.Database.EnsureCreatedAsync();
        }
        await NotificationDbSeeder.SeedAsync(context, logger);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "An error occurred while migrating or seeding the notification database.");
    }
}

// Swagger is public when enabled, so outside Development it must be switched on with Swagger:Enabled
if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    string SwaggerUrl(string service, string localUrl) =>
        (app.Environment.IsDevelopment() ? localUrl : app.Configuration[$"{service}:BaseUrl"]?.TrimEnd('/') ?? localUrl) + "/swagger/v1/swagger.json";

    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "HireFlow Notification API v1");
        c.SwaggerEndpoint(SwaggerUrl("Identity", "http://localhost:5218"), "HireFlow Identity API v1");
        c.SwaggerEndpoint(SwaggerUrl("Hiring", "http://localhost:5104"), "HireFlow Hiring API v1");
    });
}

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

// Standard health endpoints
app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy", service = "Notification", version = "1.0.0" }));
app.MapGet("/health/ready", async (NotificationDbContext db) =>
{
    var canConnect = await db.Database.CanConnectAsync();
    return canConnect
        ? Results.Ok(new { status = "Ready", service = "Notification", database = "Connected" })
        : Results.Problem("Database unavailable", statusCode: 503);
});
app.MapGet("/version", () => Results.Ok(new { service = "HireFlow.Notification.Api", version = "1.0.0", environment = app.Environment.EnvironmentName }));
app.MapGet("/", () => Results.Ok(new { service = "HireFlow.Notification.Api", status = "Healthy" }));

app.MapControllers();

app.Run();

public partial class Program { }

