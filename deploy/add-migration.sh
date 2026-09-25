#!/usr/bin/env bash
# ایجاد مایگریشن جدید برای هر سه پایگاه داده (SQLite، SQL Server، PostgreSQL)
# استفاده: ./deploy/add-migration.sh AddSomething
set -euo pipefail
cd "$(dirname "$0")/.."
NAME=${1:?نام مایگریشن را وارد کنید}
command -v dotnet-ef >/dev/null || dotnet tool install --global dotnet-ef --version "10.*"
for p in Sqlite SqlServer PostgreSql; do
  echo "==> $p"
  dotnet ef migrations add "$NAME" -o Migrations \
    --project "src/Infrastructure/NovinERP.Migrations.$p" --startup-project "src/Infrastructure/NovinERP.Migrations.$p"
done
