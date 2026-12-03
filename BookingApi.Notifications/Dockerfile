FROM mcr.microsoft.com/dotnet/runtime:10.0 AS base
USER $APP_UID
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["BookingApi.Notifications/BookingApi.Notifications.csproj", "BookingApi.Notifications/"]
COPY ["BookingApi.Contracts/BookingApi.Contracts.csproj", "BookingApi.Contracts/"]
COPY ["BookingApi.Notifications.Data/BookingApi.Notifications.Data.csproj", "BookingApi.Notifications.Data/"]
RUN dotnet restore "BookingApi.Notifications/BookingApi.Notifications.csproj"
COPY . .
WORKDIR "/src/BookingApi.Notifications"
RUN dotnet build "./BookingApi.Notifications.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./BookingApi.Notifications.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "BookingApi.Notifications.dll"]
