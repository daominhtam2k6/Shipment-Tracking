# Giai đoạn 1: biên dịch bằng SDK
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Chép file dự án trước để tận dụng cache của bước restore
COPY src/Tracking.Contracts/*.csproj src/Tracking.Contracts/
COPY src/Tracking.Api/*.csproj src/Tracking.Api/
RUN dotnet restore src/Tracking.Api/Tracking.Api.csproj
COPY src/Tracking.Contracts/ src/Tracking.Contracts/
COPY src/Tracking.Api/ src/Tracking.Api/
RUN dotnet publish src/Tracking.Api/Tracking.Api.csproj -c Release -o /app --no-restore /p:UseAppHost=false

# Giai đoạn 2: chỉ có runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
ENTRYPOINT ["dotnet", "Tracking.Api.dll"]