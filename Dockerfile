# =========================
# Stage 1: Build
# =========================
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copy the project file into the container
COPY BigBakeryERP/BigBakeryERP.csproj BigBakeryERP/

# 🔥 FIXED: Point dotnet restore directly to the file using the -p flag or direct path argument safely
RUN dotnet restore "BigBakeryERP/BigBakeryERP.csproj"

# Copy everything else and build
COPY . .
WORKDIR /src/BigBakeryERP
RUN dotnet publish "BigBakeryERP.csproj" -c Release -o /app/publish --no-restore
# =========================
# Stage 2: Runtime
# =========================
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

# Install tzdata to enable local timezone support
RUN apt-get update && apt-get install -y tzdata && rm -rf /var/lib/apt/lists/*
ENV TZ=Asia/Kolkata

ENV DOTNET_RUNNING_IN_CONTAINER=true

# 🔥 FIXED HERE
ENV ASPNETCORE_URLS=http://+:8080

COPY --from=build /app/publish ./

# 🔥 FIXED HERE
EXPOSE 8080

ENTRYPOINT ["dotnet", "BigBakeryERP.dll"]