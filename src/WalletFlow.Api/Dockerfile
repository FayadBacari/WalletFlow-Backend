# L'API tourne sans les droits de l'administrateur du conteneur, et ne sert que HTTP : le HTTPS est assuré par le proxy inverse
# placé devant elle (SS §6 et §7). Le port 8080 sert l'API, que le proxy publie. Le port 8081 ne sert que les points de santé
# (réglage « HealthPort », SS §11) : il reste dans le réseau de l'hébergeur, et le proxy ne le publie jamais.
# Les images de base sont désignées par leur empreinte, et non par leur seule étiquette : une étiquette peut changer d'image sans
# prévenir. Dependabot propose chaque semaine la nouvelle empreinte de l'étiquette 10.0 (voir .github/dependabot.yml).
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:12b1135f5f8b3c0a214f2a680ff2033dff4f684f445d6c697d9524ceeb303586 AS base
USER $APP_UID
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS="8080;8081" HealthPort=8081
EXPOSE 8080

# Docker sonde l'API toutes les 30 secondes, par le point de santé « live » du port 8081 (voir HealthProbe) : l'image n'a ni curl
# ni wget, la sonde est l'API elle-même, lancée avec --sonde-sante. Trois échecs de suite marquent le conteneur malade.
HEALTHCHECK --interval=30s --timeout=10s --start-period=30s --retries=3 CMD ["dotnet", "WalletFlow.Api.dll", "--sonde-sante"]

FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:bef136a371963aaa46ec97882845ef6f54dec15728bb4b128b1c2a400ffbc9b4 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["Directory.Build.props", "./"]
# Chaque projet arrive avec son fichier de verrouillage : la restauration refuse toute autre version des paquets (SS §10).
COPY ["src/WalletFlow.Api/WalletFlow.Api.csproj", "src/WalletFlow.Api/packages.lock.json", "src/WalletFlow.Api/"]
COPY ["src/WalletFlow.Application/WalletFlow.Application.csproj", "src/WalletFlow.Application/packages.lock.json", "src/WalletFlow.Application/"]
COPY ["src/WalletFlow.Domain/WalletFlow.Domain.csproj", "src/WalletFlow.Domain/packages.lock.json", "src/WalletFlow.Domain/"]
COPY ["src/WalletFlow.Infrastructure/WalletFlow.Infrastructure.csproj", "src/WalletFlow.Infrastructure/packages.lock.json", "src/WalletFlow.Infrastructure/"]
RUN dotnet restore "src/WalletFlow.Api/WalletFlow.Api.csproj" --locked-mode
COPY . .
WORKDIR "/src/src/WalletFlow.Api"
RUN dotnet build "./WalletFlow.Api.csproj" -c $BUILD_CONFIGURATION -o /app/build --no-restore

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./WalletFlow.Api.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false --no-restore

# L'API compte les jours à l'heure de Paris : l'image finale doit contenir les fuseaux horaires (tzdata), sinon elle refuse
# de démarrer. La CI le vérifie à chaque envoi, puis démarre l'image et sonde ses points de santé (travail « Image Docker »).
FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "WalletFlow.Api.dll"]
