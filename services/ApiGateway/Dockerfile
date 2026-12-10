# Build stage (.NET 10 SDK)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY services/ApiGateway/Ingressos.ApiGateway/Ingressos.ApiGateway.csproj services/ApiGateway/Ingressos.ApiGateway/
RUN dotnet restore services/ApiGateway/Ingressos.ApiGateway/Ingressos.ApiGateway.csproj

COPY services/ApiGateway/Ingressos.ApiGateway/ services/ApiGateway/Ingressos.ApiGateway/
RUN dotnet publish services/ApiGateway/Ingressos.ApiGateway/Ingressos.ApiGateway.csproj \
    -c Release -o /app/publish --no-restore

# Runtime stage (.NET 10 ASP.NET Core)
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Ingressos.ApiGateway.dll"]
