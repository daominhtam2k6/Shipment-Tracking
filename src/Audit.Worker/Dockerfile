FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Tracking.Contracts/*.csproj src/Tracking.Contracts/
COPY src/Audit.Worker/*.csproj src/Audit.Worker/
RUN dotnet restore src/Audit.Worker/Audit.Worker.csproj
COPY src/Tracking.Contracts/ src/Tracking.Contracts/
COPY src/Audit.Worker/ src/Audit.Worker/
RUN dotnet publish src/Audit.Worker/Audit.Worker.csproj -c Release -o /app --no-restore /p:UseAppHost=false

# Worker không phục vụ HTTP nên chỉ cần runtime thường, không cần ASP.NET
FROM mcr.microsoft.com/dotnet/runtime:10.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "Audit.Worker.dll"]