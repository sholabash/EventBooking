# Bash Event API - multi-stage build: compile with the big SDK image, run on the small runtime image.

# ---- Stage 1: build ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project files first: Docker caches the restore layer until a .csproj changes.
COPY global.json Directory.Build.props ./
COPY src/EventBooking.Domain/EventBooking.Domain.csproj src/EventBooking.Domain/
COPY src/EventBooking.Application/EventBooking.Application.csproj src/EventBooking.Application/
COPY src/EventBooking.Infrastructure/EventBooking.Infrastructure.csproj src/EventBooking.Infrastructure/
COPY src/EventBooking.Api/EventBooking.Api.csproj src/EventBooking.Api/
RUN dotnet restore src/EventBooking.Api/EventBooking.Api.csproj

COPY src/ src/
RUN dotnet publish src/EventBooking.Api/EventBooking.Api.csproj -c Release -o /app --no-restore

# ---- Stage 2: run ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .

# Kerberos library: .NET's networking and the Postgres driver look for it at startup.
# Without it the logs show "libgssapi_krb5.so.2: cannot open shared object file", which hosts read as a crash.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libkrb5-3 \
    && rm -rf /var/lib/apt/lists/*

# Non-root user: if the app were ever compromised, the attacker is not root.
USER $APP_UID
ENV ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080

# Hosts like Render tell the app which port to use through $PORT; locally it's 8080.
ENTRYPOINT ["sh", "-c", "ASPNETCORE_HTTP_PORTS=${PORT:-8080} exec dotnet EventBooking.Api.dll"]
