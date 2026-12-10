# Build stage (.NET 10 SDK)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY services/Shared/Ingressos.Contracts/Ingressos.Contracts.csproj services/Shared/Ingressos.Contracts/
COPY services/ReservationService/Ingressos.ReservationService.Domain/Ingressos.ReservationService.Domain.csproj services/ReservationService/Ingressos.ReservationService.Domain/
COPY services/ReservationService/Ingressos.ReservationService.Infrastructure/Ingressos.ReservationService.Infrastructure.csproj services/ReservationService/Ingressos.ReservationService.Infrastructure/
COPY services/ReservationService/Ingressos.ReservationService.Api/Ingressos.ReservationService.Api.csproj services/ReservationService/Ingressos.ReservationService.Api/

RUN dotnet restore services/ReservationService/Ingressos.ReservationService.Api/Ingressos.ReservationService.Api.csproj

COPY services/Shared/Ingressos.Contracts/ services/Shared/Ingressos.Contracts/
COPY services/ReservationService/ services/ReservationService/

RUN dotnet publish services/ReservationService/Ingressos.ReservationService.Api/Ingressos.ReservationService.Api.csproj \
    -c Release -o /app/publish --no-restore

# Runtime stage (.NET 10 ASP.NET Core)
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Ingressos.ReservationService.Api.dll"]
