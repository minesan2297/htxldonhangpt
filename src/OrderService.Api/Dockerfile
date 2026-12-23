FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/BuildingBlocks/OrderSystem.Contracts/OrderSystem.Contracts.csproj src/BuildingBlocks/OrderSystem.Contracts/
COPY src/BuildingBlocks/OrderSystem.Infrastructure/OrderSystem.Infrastructure.csproj src/BuildingBlocks/OrderSystem.Infrastructure/
COPY src/OrderService.Api/OrderService.Api.csproj src/OrderService.Api/
RUN dotnet restore src/OrderService.Api/OrderService.Api.csproj

COPY src/BuildingBlocks/OrderSystem.Contracts/ src/BuildingBlocks/OrderSystem.Contracts/
COPY src/BuildingBlocks/OrderSystem.Infrastructure/ src/BuildingBlocks/OrderSystem.Infrastructure/
COPY src/OrderService.Api/ src/OrderService.Api/
RUN dotnet publish src/OrderService.Api/OrderService.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
EXPOSE 8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "OrderService.Api.dll"]
