
# BUILD SDK
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY BookingApi/BookingApi.csproj BookingApi/
COPY BookingApi.Contracts/BookingApi.Contracts.csproj BookingApi.Contracts/
COPY BookingApi.Notifications.Data/BookingApi.Notifications.Data.csproj BookingApi.Notifications.Data/
RUN dotnet restore BookingApi/BookingApi.csproj
# The API does not reference the notifications data library; only the migrate stage needs it.
RUN dotnet restore BookingApi.Notifications.Data/BookingApi.Notifications.Data.csproj

COPY BookingApi/ BookingApi/
COPY BookingApi.Contracts/ BookingApi.Contracts
COPY BookingApi.Notifications.Data/ BookingApi.Notifications.Data/
RUN dotnet publish BookingApi/BookingApi.csproj -c Release -o /app/publish --no-restore

# RUN MIGRATIONS FOR DB
# ---------- Stage: migration bundle ----------
FROM build AS migrate
# Match the major version of your EF Core packages
RUN dotnet tool install --global dotnet-ef --version 10.*
ENV PATH="${PATH}:/root/.dotnet/tools"

# Compile each DbContext's migrations into its own self-contained executable (one bundle holds one context)
RUN dotnet ef migrations bundle \
      --project BookingApi/BookingApi.csproj \
      --self-contained -r linux-x64 \
      --output /app/efbundle --force

# The worker's schema ("notifications"), same database, its own migrations history table
RUN dotnet ef migrations bundle \
      --project BookingApi.Notifications.Data/BookingApi.Notifications.Data.csproj \
      --self-contained -r linux-x64 \
      --output /app/efbundle-notifications --force

# Run both in order; set -e stops at the first failure, so compose sees a non-zero exit and
# neither the api nor the worker starts against a half-migrated database.
ENTRYPOINT ["/bin/sh", "-c", "set -e; /app/efbundle; /app/efbundle-notifications"]


# BUILD RUNTIME

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

COPY --from=build /app/publish .

USER $APP_UID

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "BookingApi.dll"]