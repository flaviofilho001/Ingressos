# Build stage (.NET 10 SDK)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY services/Shared/Ingressos.Contracts/Ingressos.Contracts.csproj services/Shared/Ingressos.Contracts/
COPY services/OrderSagaService/Ingressos.OrderSagaService.Api/Ingressos.OrderSagaService.Api.csproj services/OrderSagaService/Ingressos.OrderSagaService.Api/

RUN dotnet restore services/OrderSagaService/Ingressos.OrderSagaService.Api/Ingressos.OrderSagaService.Api.csproj

COPY services/Shared/Ingressos.Contracts/ services/Shared/Ingressos.Contracts/
COPY services/OrderSagaService/Ingressos.OrderSagaService.Api/ services/OrderSagaService/Ingressos.OrderSagaService.Api/

RUN dotnet publish services/OrderSagaService/Ingressos.OrderSagaService.Api/Ingressos.OrderSagaService.Api.csproj \
    -c Release -o /app/publish --no-restore

# Runtime stage (.NET 10 ASP.NET Core)
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Ingressos.OrderSagaService.Api.dll"]
