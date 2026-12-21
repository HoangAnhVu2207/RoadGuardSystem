FROM python:3.12-alpine AS init
COPY deploy/mobile-signed/init.py /init.py
COPY sandbox/seeds/v1/accounts.json /catalog/accounts.json
ENTRYPOINT ["python", "/init.py"]

FROM mcr.microsoft.com/mssql/server:2019-CU18-ubuntu-20.04 AS sql
COPY deploy/fe-handoff/sql-start.sh /sql-start.sh
ENTRYPOINT ["bash", "/sql-start.sh"]

FROM mcr.microsoft.com/dotnet/sdk:10.0.401 AS build
WORKDIR /src
COPY . .
RUN dotnet publish RoadGuardSystem.API/RoadGuardSystem.eAPI.csproj -c Release -o /api --nologo
RUN dotnet publish tools/RoadGuardSystem.MobileFixture/RoadGuardSystem.MobileFixture.csproj -c Release -o /fixture --nologo

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS api
WORKDIR /app
COPY --from=build /api .
COPY sandbox/seeds/v1 /catalog
RUN mkdir /keys /files && chown $APP_UID:$APP_UID /keys /files
ARG GIT_SHA
ARG SOURCE_TREE
LABEL org.opencontainers.image.revision=$GIT_SHA roadguard.mobile-signed.source-tree=$SOURCE_TREE
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
ENTRYPOINT ["dotnet", "RoadGuardSystem.eAPI.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS fixture
WORKDIR /app
COPY --from=build /fixture .
ARG GIT_SHA
ARG SOURCE_TREE
LABEL org.opencontainers.image.revision=$GIT_SHA roadguard.mobile-signed.source-tree=$SOURCE_TREE
ENTRYPOINT ["dotnet", "RoadGuardSystem.MobileFixture.dll"]
