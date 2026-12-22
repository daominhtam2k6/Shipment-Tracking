FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Tracking.Contracts/*.csproj src/Tracking.Contracts/
COPY src/Notification.Api/*.csproj src/Notification.Api/
RUN dotnet restore src/Notification.Api/Notification.Api.csproj
COPY src/Tracking.Contracts/ src/Tracking.Contracts/
COPY src/Notification.Api/ src/Notification.Api/
RUN dotnet publish src/Notification.Api/Notification.Api.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
ENTRYPOINT ["dotnet", "Notification.Api.dll"]