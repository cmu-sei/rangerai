# Mission Control API. Build from the repository root:
#   docker build -f src/mission-control/api/MissionControl.Api/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY src/chronicle/Chronicle/ src/chronicle/Chronicle/
COPY src/chronicle/Chronicle.Client/ src/chronicle/Chronicle.Client/
COPY src/mission-control/api/MissionControl.Api/ src/mission-control/api/MissionControl.Api/
# The commit the image is built from: GET /api/version reports it beside the release number, so the footer shows
# which build is running even while the number stays the same.
ARG COMMIT=""
RUN dotnet publish src/mission-control/api/MissionControl.Api/MissionControl.Api.csproj -c Release -o /app -p:SourceRevisionId="$COMMIT"

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS prod
WORKDIR /app
COPY --from=build /app .
# The scenario types and template libraries it seeds from at startup (the source tree's ../../ in development)
COPY src/mission-control/scenario-types/ /app/scenario-types/
COPY src/mission-control/libraries/ /app/libraries/
# The database and the session keys live on one volume, so scenarios and sign-ins survive a restart.
RUN mkdir -p /data/keys && chown -R app:app /data
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_FORWARDEDHEADERS_ENABLED=true \
    ConnectionStrings__Builder="Data Source=/data/mission-control.db" \
    DataProtection__KeysPath=/data/keys \
    ScenarioTypes__Directory=/app/scenario-types \
    Libraries__Directory=/app/libraries
VOLUME /data
EXPOSE 8080
ENTRYPOINT ["dotnet", "MissionControl.Api.dll"]
