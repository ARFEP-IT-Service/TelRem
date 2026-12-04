# Build-Kontext: Repository-Wurzel  (docker build -f src/TelRem.Controller/Dockerfile .)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/TelRem.Shared/ src/TelRem.Shared/
COPY src/TelRem.Controller/ src/TelRem.Controller/
RUN dotnet publish src/TelRem.Controller/TelRem.Controller.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV Urls=http://+:8080 \
    DataProtection__KeysPath=/data/keys
VOLUME /data
EXPOSE 8080
ENTRYPOINT ["dotnet", "TelRem.Controller.dll"]
