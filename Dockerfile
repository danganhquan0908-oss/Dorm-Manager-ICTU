# Stage 1: Build & Publish ASP.NET Core 10 API + wwwroot
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy csproj files first for Docker layer caching
COPY src/DormFix.Domain/DormFix.Domain.csproj src/DormFix.Domain/
COPY src/DormFix.Application/DormFix.Application.csproj src/DormFix.Application/
COPY src/DormFix.Infrastructure/DormFix.Infrastructure.csproj src/DormFix.Infrastructure/
COPY src/DormFix.Api/DormFix.Api.csproj src/DormFix.Api/

RUN dotnet restore src/DormFix.Api/DormFix.Api.csproj

# Copy source code and publish
COPY src/ src/
RUN dotnet publish src/DormFix.Api/DormFix.Api.csproj -c Release -o /app/publish /p:UseAppHost=false

# Stage 2: Minimal ASP.NET Core 10 Runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish ./

# Render injects PORT (default 10000); bind Kestrel to 0.0.0.0:$PORT
ENV ASPNETCORE_ENVIRONMENT=Production
EXPOSE 10000

CMD ["sh", "-c", "ASPNETCORE_URLS=http://0.0.0.0:${PORT:-10000} dotnet DormFix.Api.dll"]
