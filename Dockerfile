# ---------- مرحله ساخت ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props ./
COPY src/Core/NovinERP.Domain/NovinERP.Domain.csproj src/Core/NovinERP.Domain/
COPY src/Core/NovinERP.Application/NovinERP.Application.csproj src/Core/NovinERP.Application/
COPY src/Shared/NovinERP.Contracts/NovinERP.Contracts.csproj src/Shared/NovinERP.Contracts/
COPY src/Infrastructure/NovinERP.Infrastructure/NovinERP.Infrastructure.csproj src/Infrastructure/NovinERP.Infrastructure/
COPY src/Infrastructure/NovinERP.IIoT/NovinERP.IIoT.csproj src/Infrastructure/NovinERP.IIoT/
COPY src/Infrastructure/NovinERP.Migrations.Sqlite/NovinERP.Migrations.Sqlite.csproj src/Infrastructure/NovinERP.Migrations.Sqlite/
COPY src/Infrastructure/NovinERP.Migrations.SqlServer/NovinERP.Migrations.SqlServer.csproj src/Infrastructure/NovinERP.Migrations.SqlServer/
COPY src/Infrastructure/NovinERP.Migrations.PostgreSql/NovinERP.Migrations.PostgreSql.csproj src/Infrastructure/NovinERP.Migrations.PostgreSql/
COPY src/Server/NovinERP.Server/NovinERP.Server.csproj src/Server/NovinERP.Server/
RUN dotnet restore src/Server/NovinERP.Server/NovinERP.Server.csproj
COPY src/Core src/Core
COPY src/Shared src/Shared
COPY src/Infrastructure src/Infrastructure
COPY src/Server src/Server
RUN dotnet publish src/Server/NovinERP.Server/NovinERP.Server.csproj -c Release -o /app --no-restore /p:UseAppHost=false

# ---------- مرحله اجرا ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
# fontconfig و فونت پشتیبان برای رندر PDF (QuestPDF/Skia)؛ postgresql-client برای پشتیبان‌گیری/بازیابی PostgreSQL از داخل پنل
RUN apt-get update && apt-get install -y --no-install-recommends libfontconfig1 fonts-dejavu-core postgresql-client && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
RUN mkdir -p /app/data && chown -R $APP_UID /app/data
USER $APP_UID
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=1
EXPOSE 8080
VOLUME ["/app/data"]
ENTRYPOINT ["dotnet", "NovinERP.Server.dll"]
