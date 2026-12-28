FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/Ghost.Proxy.Core/Ghost.Proxy.Core.csproj src/Ghost.Proxy.Core/
COPY src/Ghost.Proxy.Certificates/Ghost.Proxy.Certificates.csproj src/Ghost.Proxy.Certificates/
COPY src/Ghost.Proxy.Dns/Ghost.Proxy.Dns.csproj src/Ghost.Proxy.Dns/
COPY src/Ghost.Proxy/Ghost.Proxy.csproj src/Ghost.Proxy/
RUN dotnet restore src/Ghost.Proxy/Ghost.Proxy.csproj

COPY src/ src/
RUN dotnet publish src/Ghost.Proxy/Ghost.Proxy.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

# All persistent state (PFX store, ACME account key, Data Protection key ring) lives under
# /data, owned by the non-root runtime user so named volumes work out of the box.
RUN set -eux; \
    getent group ghost || groupadd --gid 1001 ghost; \
    getent passwd ghost || useradd --uid 1001 --gid ghost --no-create-home --shell /usr/sbin/nologin ghost; \
    mkdir -p /data; \
    chown -R ghost:ghost /app /data

USER ghost

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080 5443

ENTRYPOINT ["dotnet", "Ghost.Proxy.dll"]