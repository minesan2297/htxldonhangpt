FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/BuildingBlocks/OrderSystem.Contracts/OrderSystem.Contracts.csproj src/BuildingBlocks/OrderSystem.Contracts/
COPY src/BuildingBlocks/OrderSystem.Infrastructure/OrderSystem.Infrastructure.csproj src/BuildingBlocks/OrderSystem.Infrastructure/
COPY src/OrderService.Worker/OrderService.Worker.csproj src/OrderService.Worker/
RUN dotnet restore src/OrderService.Worker/OrderService.Worker.csproj

COPY src/BuildingBlocks/OrderSystem.Contracts/ src/BuildingBlocks/OrderSystem.Contracts/
COPY src/BuildingBlocks/OrderSystem.Infrastructure/ src/BuildingBlocks/OrderSystem.Infrastructure/
COPY src/OrderService.Worker/ src/OrderService.Worker/
RUN dotnet publish src/OrderService.Worker/OrderService.Worker.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "OrderService.Worker.dll"]
