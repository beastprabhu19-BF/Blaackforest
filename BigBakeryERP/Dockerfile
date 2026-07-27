# Use ASP.NET Core SDK for build
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /app

# Copy csproj and restore as distinct layers
COPY BigBakeryERP/*.csproj ./BigBakeryERP/
RUN dotnet restore ./BigBakeryERP/BigBakeryERP.csproj

# Copy everything else
COPY . ./

# 🔥 FIXED: Removed --no-restore to ensure NuGet assets resolve correctly inside Linux
RUN dotnet publish ./BigBakeryERP/BigBakeryERP.csproj -c Release -o /app/out

# Build runtime image
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app

# Install tzdata to enable local timezone support
RUN apt-get update && apt-get install -y tzdata && rm -rf /var/lib/apt/lists/*
ENV TZ=Asia/Kolkata

COPY --from=build /app/out .

# Expose port (Cloud Run defaults to 8080)
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "BigBakeryERP.dll"]