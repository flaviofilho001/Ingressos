# Build stage (.NET 10 SDK)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY services/PaymentService/Ingressos.PaymentService.Api/Ingressos.PaymentService.Api.csproj services/PaymentService/Ingressos.PaymentService.Api/
RUN dotnet restore services/PaymentService/Ingressos.PaymentService.Api/Ingressos.PaymentService.Api.csproj

COPY services/PaymentService/Ingressos.PaymentService.Api/ services/PaymentService/Ingressos.PaymentService.Api/
RUN dotnet publish services/PaymentService/Ingressos.PaymentService.Api/Ingressos.PaymentService.Api.csproj \
    -c Release -o /app/publish --no-restore

# Runtime stage (.NET 10 ASP.NET Core)
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Ingressos.PaymentService.Api.dll"]
