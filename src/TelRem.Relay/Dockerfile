# Build-Kontext: Repository-Wurzel  (docker build -f src/TelRem.Relay/Dockerfile .)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props nuget.config ./
COPY src/TelRem.Shared/ src/TelRem.Shared/
COPY src/TelRem.Relay/ src/TelRem.Relay/
RUN dotnet publish src/TelRem.Relay/TelRem.Relay.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV Urls=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "TelRem.Relay.dll"]
