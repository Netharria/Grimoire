FROM mcr.microsoft.com/dotnet/runtime:11.0 AS base
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY ["global.json", "Directory.Build.props", "Directory.Packages.props", "./"]
COPY ["Grimoire/Grimoire.csproj", "Grimoire/"]
COPY ["Grimoire.Domain/Grimoire.Domain.csproj", "Grimoire.Domain/"]
COPY ["Grimoire.Settings/Grimoire.Settings.csproj", "Grimoire.Settings/"]
COPY ["Grimoire.Data/Grimoire.Data.csproj", "Grimoire.Data/"]
COPY ["Grimoire.Migrations/Grimoire.Migrations.csproj", "Grimoire.Migrations/"]
RUN dotnet restore "Grimoire/Grimoire.csproj" -r linux-x64
COPY . .
RUN dotnet publish "Grimoire/Grimoire.csproj" -c Release -r linux-x64 --self-contained false --no-restore -p:UseAppHost=false \
    -o /app/publish

FROM base AS final
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Grimoire.dll"]
