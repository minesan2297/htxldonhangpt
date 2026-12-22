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

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/config", (IConfiguration config) => Results.Ok(new
{
    notificationHubUrl = config["NotificationHubUrl"] ?? string.Empty
}));

app.MapOrderEndpoints();

app.Run();
