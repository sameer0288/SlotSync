# Multi-stage build: the big SDK image compiles, the small runtime image runs (no compiler or source in production).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy project files first and restore: Docker caches this layer until a .csproj changes (faster rebuilds).
COPY SlotSync.slnx ./
COPY src/SlotSync.Domain/SlotSync.Domain.csproj src/SlotSync.Domain/
COPY src/SlotSync.Application/SlotSync.Application.csproj src/SlotSync.Application/
COPY src/SlotSync.Infrastructure/SlotSync.Infrastructure.csproj src/SlotSync.Infrastructure/
COPY src/SlotSync.API/SlotSync.API.csproj src/SlotSync.API/
RUN dotnet restore src/SlotSync.API/SlotSync.API.csproj

COPY src/ src/
RUN dotnet publish src/SlotSync.API/SlotSync.API.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
# The aspnet image ships a non-root "app" user; never run the API as root.
USER app
ENTRYPOINT ["dotnet", "SlotSync.API.dll"]
