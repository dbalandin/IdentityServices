# portal — .NET 10: портал администратора Keycloak (src/portal)
#
# Сборка — из корня репозитория IdentityPortal (BuildKit). Аутентификация — библиотека
# IdentityService и общие библиотеки OTech.Shared (ProjectReference на каталоги вне репозитория),
# поэтому кроме контекста src/portal нужны именованные контексты с их исходниками:
#
#   docker build --build-context identityservice=../IdentityService/IdentityService \
#                --build-context otech=../../OTech.Shared \
#     --provenance=false --sbom=false \
#     -t cr.yandex/crp9et2dv05vocv8pagt/identityservice-idm:latest src/portal
#
# Порядок сборки и деплоя — deploy/identityservice-idm/README.md.
FROM mcr.microsoft.com/dotnet/sdk:10.0.403 AS build
ARG BUILD_CONFIGURATION=Release

# Структура каталогов повторяет относительные ProjectReference из Portal.csproj:
#   ..\..\..\IdentityService\IdentityService и ..\..\..\..\OTech.Shared\{IngressGate,NlogExtensions,
#   WebAppServicesExtensions}; транзитивно OTech.Shared: TraceService, UtilityPackage, RandomDataService.
WORKDIR /src/IdentityPortal/src/portal

# restore по csproj (библиотеки — по их csproj): слой кэшируется при правках кода
COPY Portal.csproj .
COPY --from=identityservice IdentityService.csproj /src/IdentityService/IdentityService/
COPY --from=otech IngressGate/IngressGate.csproj /OTech.Shared/IngressGate/
COPY --from=otech NlogExtensions/NlogExtensions.csproj /OTech.Shared/NlogExtensions/
COPY --from=otech WebAppServicesExtensions/WebAppServicesExtensions.csproj /OTech.Shared/WebAppServicesExtensions/
COPY --from=otech TraceService/TraceService.csproj /OTech.Shared/TraceService/
COPY --from=otech UtilityPackage/UtilityPackage.csproj /OTech.Shared/UtilityPackage/
COPY --from=otech RandomDataService/RandomDataService.csproj /OTech.Shared/RandomDataService/
RUN dotnet restore

# исходники: портал (контекст src/portal — без bin/obj/tests, см. .dockerignore); IdentityService — плоский
# набор *.cs; проекты OTech.Shared — каталогами целиком: их .dockerignore в корне OTech.Shared действует
# и для именованного контекста (bin/obj/.idea не попадают в контейнер — там host-пути restore)
COPY . .
COPY --from=identityservice *.cs /src/IdentityService/IdentityService/
COPY --from=otech IngressGate/ /OTech.Shared/IngressGate/
COPY --from=otech NlogExtensions/ /OTech.Shared/NlogExtensions/
COPY --from=otech WebAppServicesExtensions/ /OTech.Shared/WebAppServicesExtensions/
COPY --from=otech TraceService/ /OTech.Shared/TraceService/
COPY --from=otech UtilityPackage/ /OTech.Shared/UtilityPackage/
COPY --from=otech RandomDataService/ /OTech.Shared/RandomDataService/
RUN dotnet publish -c $BUILD_CONFIGURATION -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15 AS final
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
# не-root пользователь app (APP_UID=1654) — от него работает контейнер на стенде (user в compose
# тот же uid): владелец /opt/services/identityservice-idm и каталогов volume (ключи DataProtection, логи)
USER $APP_UID
# контейнер слушает 8080 (ASPNETCORE_HTTP_PORTS в образе); порт хоста — в docker-compose (127.0.0.1:10014:8080)
ENTRYPOINT ["dotnet", "Portal.dll"]
