using NotificationService.Consumers;
using NotificationService.Hubs;

var builder = WebApplication.CreateBuilder(args);

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];

builder.Services.AddCors(options =>
{
    options.AddPolicy("ClientCors", policy =>
    {
        policy.WithOrigins(allowedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

builder.Services.AddSignalR();
builder.Services.AddHostedService<OrderStatusChangedConsumer>();

var app = builder.Build();

app.UseCors("ClientCors");

app.MapGet("/", () => "NotificationService is running");
app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "NotificationService" }));
app.MapHub<OrderStatusHub>("/hubs/orders");

app.Run();
