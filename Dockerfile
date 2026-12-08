FROM mcr.microsoft.com/dotnet/sdk:8.0 AS backend-builder
WORKDIR /src

COPY src/backend/DodoReportDelivery.Domain/*.csproj ./DodoReportDelivery.Domain/
COPY src/backend/DodoReportDelivery.Application/*.csproj ./DodoReportDelivery.Application/
COPY src/backend/DodoReportDelivery.Mocks/*.csproj ./DodoReportDelivery.Mocks/
COPY src/backend/DodoReportDelivery.Infrastructure/*.csproj ./DodoReportDelivery.Infrastructure/
COPY src/backend/DodoReportDelivery.Api/*.csproj ./DodoReportDelivery.Api/
RUN dotnet restore ./DodoReportDelivery.Api/DodoReportDelivery.Api.csproj

COPY src/backend/ ./
RUN dotnet publish ./DodoReportDelivery.Api/DodoReportDelivery.Api.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final
WORKDIR /app

RUN apk add --no-cache tzdata icu-libs

ENV ASPNETCORE_URLS=http://+:8000 \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

EXPOSE 8000

COPY --from=backend-builder /app/publish .

ENTRYPOINT ["dotnet", "DodoReportDelivery.Api.dll"]
