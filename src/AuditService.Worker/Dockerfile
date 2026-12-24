FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/BuildingBlocks/OrderSystem.Contracts/OrderSystem.Contracts.csproj src/BuildingBlocks/OrderSystem.Contracts/
COPY src/BuildingBlocks/OrderSystem.Infrastructure/OrderSystem.Infrastructure.csproj src/BuildingBlocks/OrderSystem.Infrastructure/
COPY src/AuditService.Worker/AuditService.Worker.csproj src/AuditService.Worker/
RUN dotnet restore src/AuditService.Worker/AuditService.Worker.csproj

COPY src/BuildingBlocks/OrderSystem.Contracts/ src/BuildingBlocks/OrderSystem.Contracts/
COPY src/BuildingBlocks/OrderSystem.Infrastructure/ src/BuildingBlocks/OrderSystem.Infrastructure/
COPY src/AuditService.Worker/ src/AuditService.Worker/
RUN dotnet publish src/AuditService.Worker/AuditService.Worker.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "AuditService.Worker.dll"]
