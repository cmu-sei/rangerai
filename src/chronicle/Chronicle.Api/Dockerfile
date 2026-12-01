# Chronicle API. Build from the repository root:
#   docker build -f src/chronicle/Chronicle.Api/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY src/chronicle/Chronicle/ src/chronicle/Chronicle/
COPY src/chronicle/Chronicle.Api/ src/chronicle/Chronicle.Api/
RUN dotnet publish src/chronicle/Chronicle.Api/Chronicle.Api.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS prod
WORKDIR /app
COPY --from=build /app .
# The store and the session keys live on one volume, so records and sign-ins survive a restart.
RUN mkdir -p /data/keys && chown -R app:app /data
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_FORWARDEDHEADERS_ENABLED=true \
    ConnectionStrings__Chronicle="Data Source=/data/chronicle.db" \
    DataProtection__KeysPath=/data/keys
VOLUME /data
EXPOSE 8080
ENTRYPOINT ["dotnet", "Chronicle.Api.dll"]
