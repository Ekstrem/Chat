FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS base
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# NuGet — use only nuget.org (all DigiTFactory packages published there)
RUN echo '<?xml version="1.0" encoding="utf-8"?><configuration><packageSources><clear /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>' > nuget.config

# Copy build gates and csproj files and restore
COPY Directory.Build.props .
RUN dotnet restore src/Chat.Api/Chat.Api.csproj

# Copy source and build (restore после полной копии — reference-граф новых
# проектов (e.g. Chat.Agents.Domain, Chat.AccessControl.Domain) обязан быть
# восстановлен: restore по одному csproj не генерировал их assets, и
# `publish --no-restore` падал NETSDK1004)
COPY src/ .
RUN dotnet restore src/Chat.Api/Chat.Api.csproj
RUN dotnet publish Chat.Api/Chat.Api.csproj -c Release -o /app/publish --no-restore

FROM base AS final
ARG DEPLOYMENT_PROFILE=Single
ENV ASPNETCORE_ENVIRONMENT=${DEPLOYMENT_PROFILE}
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Chat.Api.dll"]
