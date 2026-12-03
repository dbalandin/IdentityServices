FROM mcr.microsoft.com/dotnet/sdk:10.0.403 AS build
ARG BUILD_CONFIGURATION=Release

WORKDIR /src/IdentityPortal/src/Account

COPY Account.csproj .
COPY --from=identityservice IdentityService.csproj /src/IdentityService/IdentityService/
COPY --from=otech IngressGate/IngressGate.csproj /OTech.Shared/IngressGate/
COPY --from=otech NlogExtensions/NlogExtensions.csproj /OTech.Shared/NlogExtensions/
COPY --from=otech WebAppServicesExtensions/WebAppServicesExtensions.csproj /OTech.Shared/WebAppServicesExtensions/
COPY --from=otech TraceService/TraceService.csproj /OTech.Shared/TraceService/
COPY --from=otech UtilityPackage/UtilityPackage.csproj /OTech.Shared/UtilityPackage/
COPY --from=otech RandomDataService/RandomDataService.csproj /OTech.Shared/RandomDataService/
RUN dotnet restore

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
USER $APP_UID
ENTRYPOINT ["dotnet", "Account.dll"]
