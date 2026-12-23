using Microsoft.EntityFrameworkCore;
using OrderService.Api.Endpoints;
using OrderSystem.Infrastructure.Data;
using OrderSystem.Infrastructure.Messaging;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' chua duoc cau hinh.");

builder.Services.AddDbContext<OrderDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<RabbitMqConnectionProvider>();

var app = builder.Build();

await MigrateDatabaseAsync(app);

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", async (OrderDbContext db, CancellationToken ct) =>
{
    var dbOk = await db.Database.CanConnectAsync(ct);
    if (!dbOk)
        return Results.Json(new { status = "Unhealthy", database = "Disconnected" }, statusCode: 503);

    return Results.Ok(new { status = "Healthy", database = "Connected" });
});

app.MapGet("/config", (IConfiguration config) => Results.Ok(new
{
    notificationHubUrl = config["NotificationHubUrl"] ?? string.Empty
}));

app.MapOrderEndpoints();

app.Run();

static async Task MigrateDatabaseAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DbMigration");

    const int maxRetries = 10;
    for (var attempt = 1; attempt <= maxRetries; attempt++)
    {
        try
        {
            await db.Database.MigrateAsync();
            logger.LogInformation("Da kiem tra va ap dung EF Core migration thanh cong.");
            return;
        }
        catch (Exception ex) when (attempt < maxRetries)
        {
            logger.LogWarning(ex, "Chua ket noi duoc PostgreSQL de migrate (lan {Attempt}/{Max}). Thu lai sau 2s...", attempt, maxRetries);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }

    await db.Database.MigrateAsync();
}
