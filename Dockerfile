FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS base
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# NuGet — use only nuget.org (all DigiTFactory packages published there)
RUN echo '<?xml version="1.0" encoding="utf-8"?><configuration><packageSources><clear /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>' > nuget.config

# Copy build gates and csproj files and restore
COPY Directory.Build.props .
COPY src/Chat.Api/Chat.Api.csproj Chat.Api/
COPY src/Chat.Application/Chat.Application.csproj Chat.Application/
COPY src/Chat.Domain/Chat.Domain.csproj Chat.Domain/
COPY src/Chat.Agents.Domain/Chat.Agents.Domain.csproj Chat.Agents.Domain/
COPY src/Chat.AccessControl.Domain/Chat.AccessControl.Domain.csproj Chat.AccessControl.Domain/
COPY src/Chat.DomainServices/Chat.DomainServices.csproj Chat.DomainServices/
COPY src/Chat.InternalContracts/Chat.InternalContracts.csproj Chat.InternalContracts/
COPY src/Chat.Storage/Chat.Storage.csproj Chat.Storage/
RUN dotnet restore Chat.Api/Chat.Api.csproj

# Copy source and build
COPY src/ .
RUN dotnet publish Chat.Api/Chat.Api.csproj -c Release -o /app/publish --no-restore

FROM base AS final
ARG DEPLOYMENT_PROFILE=Single
ENV ASPNETCORE_ENVIRONMENT=${DEPLOYMENT_PROFILE}
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Chat.Api.dll"]
