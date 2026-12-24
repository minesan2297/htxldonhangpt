using AuditService.Worker.Consumers;
using Microsoft.EntityFrameworkCore;
using OrderSystem.Infrastructure.Data;
using OrderSystem.Infrastructure.Messaging;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' chua duoc cau hinh.");

builder.Services.AddDbContext<OrderDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<RabbitMqConnectionProvider>();

builder.Services.AddHostedService<OrderStatusAuditConsumer>();

var host = builder.Build();
host.Run();
